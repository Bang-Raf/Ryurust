using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Ryujinx.Audio.Renderer.Dsp
{
    public static unsafe class NativeAudioMixer
    {
        private const string LibraryName = "ryu_audio_mixer";
        internal const bool DefaultOptimal = false;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, float*, nuint, float, int> _mix;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, float*, nuint, float, float, float*, int> _mixRamp;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, nuint, ushort*, ushort*, float*, float*, float*, nuint, int> _mixRampGrouped;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, float**, float*, nuint, nuint, int> _mixBatch;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float**, nuint, float*, float*, nuint, int> _mixMatrix;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => _isAvailable && !RyurustRuntime.BypassNative;

        static NativeAudioMixer()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_audio_mixer_version");
                    _mix = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, float*, nuint, float, int>)GetExportPtr(handle, "ryu_audio_mix");
                    _mixRamp = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, float*, nuint, float, float, float*, int>)GetExportPtr(handle, "ryu_audio_mix_ramp");
                    _mixRampGrouped = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, nuint, ushort*, ushort*, float*, float*, float*, nuint, int>)GetExportPtr(handle, "ryu_audio_mix_ramp_grouped");
                    _mixBatch = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, float**, float*, nuint, nuint, int>)GetExportPtr(handle, "ryu_audio_mix_batch");
                    _mixMatrix = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float**, nuint, float*, float*, nuint, int>)GetExportPtr(handle, "ryu_audio_mix_matrix");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _mix != null
                        && _mixRamp != null
                        && _mixRampGrouped != null
                        && _mixBatch != null
                        && _mixMatrix != null
                        && version >= 0x00010000;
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

        public static bool TryMix(Span<float> output, ReadOnlySpan<float> input, float volume)
        {
            if (!IsAvailable || output.IsEmpty || input.IsEmpty)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            int count = Math.Min(output.Length, input.Length);
            fixed (float* pOut = output)
            fixed (float* pIn = input)
            {
                return _mix(pOut, pIn, (nuint)count, volume) == 0;
            }
        }

        public static bool TryMixRamp(Span<float> output, ReadOnlySpan<float> input, float volume0, float volume1, out float lastSample)
        {
            lastSample = 0.0f;
            if (!IsAvailable || output.IsEmpty || input.IsEmpty)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            int count = Math.Min(output.Length, input.Length);
            float last = 0.0f;
            fixed (float* pOut = output)
            fixed (float* pIn = input)
            {
                if (_mixRamp(pOut, pIn, (nuint)count, volume0, volume1, &last) == 0)
                {
                    lastSample = last;
                    return true;
                }
            }

            return false;
        }

        public static bool TryMixRampGrouped(
            Span<float> buffers,
            int bufferCount,
            int sampleCount,
            ReadOnlySpan<ushort> inputIndices,
            ReadOnlySpan<ushort> outputIndices,
            ReadOnlySpan<float> volume0s,
            ReadOnlySpan<float> volume1s,
            Span<float> outLastSamples)
        {
            int channels = Math.Min(Math.Min(inputIndices.Length, outputIndices.Length), Math.Min(volume0s.Length, volume1s.Length));
            if (!IsAvailable || channels <= 0 || outLastSamples.Length < channels || sampleCount <= 0 || bufferCount <= 0)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            fixed (float* pBuf = buffers)
            fixed (ushort* pInIdx = inputIndices)
            fixed (ushort* pOutIdx = outputIndices)
            fixed (float* pV0 = volume0s)
            fixed (float* pV1 = volume1s)
            fixed (float* pLast = outLastSamples)
            {
                return _mixRampGrouped(pBuf, (nuint)bufferCount, (nuint)sampleCount, pInIdx, pOutIdx, pV0, pV1, pLast, (nuint)channels) == 0;
            }
        }

        public static bool TryMixBatch(Span<float> output, float** inputs, ReadOnlySpan<float> volumes, int voiceCount, int sampleCount)
        {
            if (!IsAvailable || output.Length < sampleCount || inputs == null || volumes.Length < voiceCount || voiceCount <= 0 || sampleCount <= 0)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            fixed (float* pOut = output)
            fixed (float* pVol = volumes)
            {
                return _mixBatch(pOut, inputs, pVol, (nuint)voiceCount, (nuint)sampleCount) == 0;
            }
        }

        public static bool TryMixMatrix(float** outputs, int outputChannels, ReadOnlySpan<float> input, ReadOnlySpan<float> gains, int sampleCount)
        {
            if (!IsAvailable || outputs == null || outputChannels <= 0 || input.Length < sampleCount || gains.Length < outputChannels || sampleCount <= 0)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            fixed (float* pIn = input)
            fixed (float* pGains = gains)
            {
                return _mixMatrix(outputs, (nuint)outputChannels, pIn, pGains, (nuint)sampleCount) == 0;
            }
        }
    }
}
