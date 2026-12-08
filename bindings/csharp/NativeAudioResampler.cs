using Ryujinx.Audio.Renderer.Dsp.State;
using Ryujinx.Audio.Renderer.Parameter;
using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Ryujinx.Audio.Renderer.Dsp
{
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    public unsafe struct RyuAdpcmVoiceJob
    {
        public uint AdpcmOffset;
        public uint AdpcmLen;
        public uint CoeffOffset;
        public uint CoeffCount;
        public uint InitialNibbles;
        public int SampleCountToDecode;
        public float SampleRateRatio;
        public float Fraction;
        public int OutDecoded;
        public ushort OutputBufferIndex;
        public byte SrcQuality;
        public byte PitchLen;
        public fixed short Pitch[8];
        public AdpcmLoopContext LoopContext;
        public ushort Pad;
    }

    public static unsafe class NativeAudioResampler
    {
        private const string LibraryName = "ryu_audio_resampler";
        internal const bool DefaultOptimal = true;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<nuint, nuint> _adpcmGetNibbles;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<nuint, nuint> _adpcmGetDataSize;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, short*, nuint, float, float*, int, byte, int> _resample;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<short*, nuint, byte*, nuint, int, int, int, int, short*, nuint, AdpcmLoopContext*, int> _adpcmDecode;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, nuint, byte*, nuint, RyuAdpcmVoiceJob*, nuint, int> _adpcmDecodeAndResampleBatch;

        private static readonly bool _loaded;
        private static readonly bool _supportsVoiceBatch;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => RyurustRuntime.IsActive(_isAvailable);
        public static bool CanBatchVoices => _supportsVoiceBatch && IsAvailable;

        static NativeAudioResampler()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_audio_resampler_version");
                    _adpcmGetNibbles = (delegate* unmanaged[Cdecl, SuppressGCTransition]<nuint, nuint>)GetExportPtr(handle, "ryu_adpcm_get_nibbles_from_sample_count");
                    _adpcmGetDataSize = (delegate* unmanaged[Cdecl, SuppressGCTransition]<nuint, nuint>)GetExportPtr(handle, "ryu_adpcm_get_data_size");
                    _resample = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, short*, nuint, float, float*, int, byte, int>)GetExportPtr(handle, "ryu_audio_resample");
                    _adpcmDecode = (delegate* unmanaged[Cdecl, SuppressGCTransition]<short*, nuint, byte*, nuint, int, int, int, int, short*, nuint, AdpcmLoopContext*, int>)GetExportPtr(handle, "ryu_adpcm_decode");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    if (version >= 0x00010001 && NativeLibrary.TryGetExport(handle, "ryu_adpcm_decode_and_resample_batch", out IntPtr batchPtr))
                    {
                        _adpcmDecodeAndResampleBatch = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, nuint, byte*, nuint, RyuAdpcmVoiceJob*, nuint, int>)batchPtr;
                    }

                    _loaded = _version != null
                        && _adpcmGetNibbles != null
                        && _adpcmGetDataSize != null
                        && _resample != null
                        && _adpcmDecode != null
                        && version >= 0x00010000;
                    _supportsVoiceBatch = _loaded && _adpcmDecodeAndResampleBatch != null && version >= 0x00010001;
                }
            }
            catch (Exception e)
            {
                _loaded = false;
                _loadFailure = e.Message;
            }

            _isAvailable = _loaded && RyurustRuntime.IsEnabled(LibraryName, DefaultOptimal);
            _runtimeId = RyurustRuntime.RegisterLibrary(LibraryName, _loaded, DefaultOptimal, _loaded ? "ok" : (_loadFailure ?? "unavailable"));
            RyurustRuntime.LogLoadResult(LibraryName, version, _loadedFrom, _loadFailure, _missingExports, _loaded, _isAvailable);
        }

        private static IntPtr GetExportPtr(IntPtr handle, string name) => RyurustRuntime.GetExportPtr(handle, name, _missingExports);

        public static bool TryResample(
            Span<float> output,
            ReadOnlySpan<short> input,
            float ratio,
            ref float fraction,
            int sampleCount,
            byte quality)
        {
            if (!IsAvailable || sampleCount <= 0 || output.Length < sampleCount || input.IsEmpty)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            float frac = fraction;
            fixed (float* pOut = output)
            fixed (short* pIn = input)
            {
                if (_resample(pOut, (nuint)output.Length, pIn, (nuint)input.Length, ratio, &frac, sampleCount, quality) >= 0)
                {
                    fraction = frac;
                    return true;
                }
            }
            return false;
        }

        public static bool TryDecodeAdpcm(
            Span<short> output,
            ReadOnlySpan<byte> input,
            int startSampleOffset,
            int endSampleOffset,
            int offset,
            int count,
            ReadOnlySpan<short> coefficients,
            ref AdpcmLoopContext loopContext,
            out int decodedSamples)
        {
            decodedSamples = 0;
            if (!IsAvailable || output.IsEmpty || input.IsEmpty || coefficients.IsEmpty)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            AdpcmLoopContext ctx = loopContext;
            fixed (short* pOut = output)
            fixed (byte* pIn = input)
            fixed (short* pCoeff = coefficients)
            {
                int res = _adpcmDecode(
                    pOut, (nuint)output.Length,
                    pIn, (nuint)input.Length,
                    startSampleOffset, endSampleOffset, offset, count,
                    pCoeff, (nuint)coefficients.Length,
                    &ctx);
                if (res >= 0)
                {
                    loopContext = ctx;
                    decodedSamples = res;
                    return true;
                }
            }
            return false;
        }

        public static bool TryDecodeAndResampleBatch(
            Span<float> mixBuffers,
            int bufferCount,
            int sampleCount,
            ReadOnlySpan<byte> stagingBytes,
            Span<RyuAdpcmVoiceJob> jobs)
        {
            if (!CanBatchVoices || mixBuffers.IsEmpty || stagingBytes.IsEmpty || jobs.IsEmpty)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (float* pMix = mixBuffers)
            fixed (byte* pStage = stagingBytes)
            fixed (RyuAdpcmVoiceJob* pJobs = jobs)
            {
                return _adpcmDecodeAndResampleBatch(
                    pMix,
                    (nuint)bufferCount,
                    (nuint)sampleCount,
                    pStage,
                    (nuint)stagingBytes.Length,
                    pJobs,
                    (nuint)jobs.Length) == 0;
            }
        }
    }
}
