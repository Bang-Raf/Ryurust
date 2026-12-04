using Ryujinx.Audio.Renderer.Dsp.State;
using Ryujinx.Audio.Renderer.Parameter;
using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Ryujinx.Audio.Renderer.Dsp
{
    public enum DspOpcode : uint
    {
        Invalid = 0,
        ClearBuffers = 1,
        ClearBuffer = 2,
        CopyBuffer = 3,
        Mix = 4,
        MixRamp = 5,
        Volume = 6,
        VolumeRamp = 7,
        BiquadFilter = 8,
        BiquadFilterAndMix = 9,
        BiquadFilterAndMixRamp = 10,
        MixCeil = 11,
        VolumeCeil = 12,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DspCommandEntryNative
    {
        public uint Opcode;
        public ushort InputBufferIndex;
        public ushort OutputBufferIndex;
        public float Volume0;
        public float Volume1;
        public BiquadFilterParameter2 FilterParam;
        public uint StateIndex;
        public uint LastSampleIndex;
    }

    public static unsafe class NativeAudioDsp
    {
        private const string LibraryName = "ryu_audio_dsp";
        internal const bool DefaultOptimal = true;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, int> _clearBuffer;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, int> _clearBuffers;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, int> _copyBuffer;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, float, int> _mix;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, float, float, float*, int> _mixRamp;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, float, int> _volume;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, float, float, int> _volumeRamp;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, BiquadFilterParameter2*, BiquadFilterState*, int> _biquadFilter;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, BiquadFilterParameter2*, BiquadFilterState*, float, int> _biquadFilterAndMix;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, BiquadFilterParameter2*, BiquadFilterState*, float, float, float*, int> _biquadFilterAndMixRamp;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, BiquadFilterParameter2*, BiquadFilterParameter2*, BiquadFilterState*, BiquadFilterState*, float, int> _doubleBiquadAndMix;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, BiquadFilterParameter2*, BiquadFilterParameter2*, BiquadFilterState*, BiquadFilterState*, float, float, float*, int> _doubleBiquadAndMixRamp;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, BiquadFilterParameter2*, BiquadFilterState*, nuint, int> _multiTapBiquad;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, nuint, DspCommandEntryNative*, nuint, BiquadFilterState*, nuint, float*, nuint, int> _processCommandBatch;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => _isAvailable && !RyurustRuntime.BypassNative;

        static NativeAudioDsp()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_audio_dsp_version");
                    _clearBuffer = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, int>)GetExportPtr(handle, "ryu_dsp_clear_buffer");
                    _clearBuffers = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, int>)GetExportPtr(handle, "ryu_dsp_clear_buffers");
                    _copyBuffer = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, int>)GetExportPtr(handle, "ryu_dsp_copy_buffer");
                    _mix = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, float, int>)GetExportPtr(handle, "ryu_dsp_mix");
                    _mixRamp = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, float, float, float*, int>)GetExportPtr(handle, "ryu_dsp_mix_ramp");
                    _volume = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, float, int>)GetExportPtr(handle, "ryu_dsp_volume");
                    _volumeRamp = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, float, float, int>)GetExportPtr(handle, "ryu_dsp_volume_ramp");
                    _biquadFilter = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, BiquadFilterParameter2*, BiquadFilterState*, int>)GetExportPtr(handle, "ryu_dsp_biquad_filter");
                    _biquadFilterAndMix = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, BiquadFilterParameter2*, BiquadFilterState*, float, int>)GetExportPtr(handle, "ryu_dsp_biquad_filter_and_mix");
                    _biquadFilterAndMixRamp = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, BiquadFilterParameter2*, BiquadFilterState*, float, float, float*, int>)GetExportPtr(handle, "ryu_dsp_biquad_filter_and_mix_ramp");
                    _doubleBiquadAndMix = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, BiquadFilterParameter2*, BiquadFilterParameter2*, BiquadFilterState*, BiquadFilterState*, float, int>)GetExportPtr(handle, "ryu_dsp_double_biquad_filter_and_mix");
                    _doubleBiquadAndMixRamp = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, BiquadFilterParameter2*, BiquadFilterParameter2*, BiquadFilterState*, BiquadFilterState*, float, float, float*, int>)GetExportPtr(handle, "ryu_dsp_double_biquad_filter_and_mix_ramp");
                    _multiTapBiquad = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, float*, nuint, BiquadFilterParameter2*, BiquadFilterState*, nuint, int>)GetExportPtr(handle, "ryu_dsp_multi_tap_biquad_filter");
                    _processCommandBatch = (delegate* unmanaged[Cdecl, SuppressGCTransition]<float*, nuint, nuint, DspCommandEntryNative*, nuint, BiquadFilterState*, nuint, float*, nuint, int>)GetExportPtr(handle, "ryu_dsp_process_command_batch");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _clearBuffer != null
                        && _clearBuffers != null
                        && _copyBuffer != null
                        && _mix != null
                        && _mixRamp != null
                        && _volume != null
                        && _volumeRamp != null
                        && _biquadFilter != null
                        && _biquadFilterAndMix != null
                        && _biquadFilterAndMixRamp != null
                        && _doubleBiquadAndMix != null
                        && _doubleBiquadAndMixRamp != null
                        && _multiTapBiquad != null
                        && _processCommandBatch != null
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

        public static bool TryClearBuffer(Span<float> buffer)
        {
            if (!IsAvailable || buffer.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (float* p = buffer) return _clearBuffer(p, (nuint)buffer.Length) == 0;
        }

        public static bool TryClearBuffers(Span<float> buffers)
        {
            if (!IsAvailable || buffers.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (float* p = buffers) return _clearBuffers(p, (nuint)buffers.Length) == 0;
        }

        public static bool TryCopyBuffer(Span<float> output, ReadOnlySpan<float> input)
        {
            if (!IsAvailable || output.IsEmpty || input.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (float* pOut = output)
            fixed (float* pIn = input)
            {
                return _copyBuffer(pOut, (nuint)output.Length, pIn, (nuint)input.Length) == 0;
            }
        }

        public static bool TryMix(Span<float> output, ReadOnlySpan<float> input, float volume)
        {
            if (!IsAvailable || output.IsEmpty || input.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (float* pOut = output)
            fixed (float* pIn = input)
            {
                return _mix(pOut, (nuint)output.Length, pIn, (nuint)input.Length, volume) == 0;
            }
        }

        public static bool TryMixRamp(Span<float> output, ReadOnlySpan<float> input, float volume0, float volume1, out float lastSample)
        {
            lastSample = 0f;
            if (!IsAvailable || output.IsEmpty || input.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            float last = 0f;
            fixed (float* pOut = output)
            fixed (float* pIn = input)
            {
                if (_mixRamp(pOut, (nuint)output.Length, pIn, (nuint)input.Length, volume0, volume1, &last) == 0)
                {
                    lastSample = last;
                    return true;
                }
            }
            return false;
        }

        public static bool TryVolume(Span<float> output, ReadOnlySpan<float> input, float volume)
        {
            if (!IsAvailable || output.IsEmpty || input.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (float* pOut = output)
            fixed (float* pIn = input)
            {
                return _volume(pOut, (nuint)output.Length, pIn, (nuint)input.Length, volume) == 0;
            }
        }

        public static bool TryVolumeRamp(Span<float> output, ReadOnlySpan<float> input, float volume0, float volume1)
        {
            if (!IsAvailable || output.IsEmpty || input.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (float* pOut = output)
            fixed (float* pIn = input)
            {
                return _volumeRamp(pOut, (nuint)output.Length, pIn, (nuint)input.Length, volume0, volume1) == 0;
            }
        }

        public static bool TryProcessCommandBatch(
            Span<float> buffers,
            int bufferCount,
            int sampleCount,
            ReadOnlySpan<DspCommandEntryNative> commands,
            Span<BiquadFilterState> states,
            Span<float> lastSamples)
        {
            if (!IsAvailable || buffers.IsEmpty || commands.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (float* pBuf = buffers)
            fixed (DspCommandEntryNative* pCmd = commands)
            fixed (BiquadFilterState* pSt = states)
            fixed (float* pLast = lastSamples)
            {
                return _processCommandBatch(
                    pBuf,
                    (nuint)bufferCount,
                    (nuint)sampleCount,
                    pCmd,
                    (nuint)commands.Length,
                    pSt,
                    (nuint)states.Length,
                    pLast,
                    (nuint)lastSamples.Length) == 0;
            }
        }
    }
}
