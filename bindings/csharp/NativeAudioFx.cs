using Ryujinx.Audio.Renderer.Dsp.State;
using Ryujinx.Audio.Renderer.Parameter;
using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Ryujinx.Audio.Renderer.Dsp
{
    public static unsafe class NativeAudioFx
    {
        private const string LibraryName = "ryu_audio_fx";
        internal const bool DefaultOptimal = false;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<BiquadFilterParameter2*, BiquadFilterState*, float*, float*, nuint, int> _process;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<BiquadFilterParameter2*, BiquadFilterState*, float*, float*, nuint, float, int> _processAndMix;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<BiquadFilterParameter2*, BiquadFilterState*, float*, float*, nuint, float, float, float*, int> _processAndMixRamp;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<BiquadFilterParameter2*, BiquadFilterState*, nuint, float*, float*, nuint, int> _processMulti;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<BiquadFilterParameter2*, BiquadFilterParameter2*, BiquadFilterState*, BiquadFilterState*, float*, float*, nuint, float, int> _processDoubleAndMix;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<BiquadFilterParameter2*, BiquadFilterParameter2*, BiquadFilterState*, BiquadFilterState*, float*, float*, nuint, float, float, float*, int> _processDoubleAndMixRamp;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => _isAvailable && !RyurustRuntime.BypassNative;

        static NativeAudioFx()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_audio_fx_version");
                    _process = (delegate* unmanaged[Cdecl, SuppressGCTransition]<BiquadFilterParameter2*, BiquadFilterState*, float*, float*, nuint, int>)GetExportPtr(handle, "ryu_biquad_process");
                    _processAndMix = (delegate* unmanaged[Cdecl, SuppressGCTransition]<BiquadFilterParameter2*, BiquadFilterState*, float*, float*, nuint, float, int>)GetExportPtr(handle, "ryu_biquad_process_and_mix");
                    _processAndMixRamp = (delegate* unmanaged[Cdecl, SuppressGCTransition]<BiquadFilterParameter2*, BiquadFilterState*, float*, float*, nuint, float, float, float*, int>)GetExportPtr(handle, "ryu_biquad_process_and_mix_ramp");
                    _processMulti = (delegate* unmanaged[Cdecl, SuppressGCTransition]<BiquadFilterParameter2*, BiquadFilterState*, nuint, float*, float*, nuint, int>)GetExportPtr(handle, "ryu_biquad_process_multi");
                    _processDoubleAndMix = (delegate* unmanaged[Cdecl, SuppressGCTransition]<BiquadFilterParameter2*, BiquadFilterParameter2*, BiquadFilterState*, BiquadFilterState*, float*, float*, nuint, float, int>)GetExportPtr(handle, "ryu_biquad_process_double_and_mix");
                    _processDoubleAndMixRamp = (delegate* unmanaged[Cdecl, SuppressGCTransition]<BiquadFilterParameter2*, BiquadFilterParameter2*, BiquadFilterState*, BiquadFilterState*, float*, float*, nuint, float, float, float*, int>)GetExportPtr(handle, "ryu_biquad_process_double_and_mix_ramp");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _process != null
                        && _processAndMix != null
                        && _processAndMixRamp != null
                        && _processMulti != null
                        && _processDoubleAndMix != null
                        && _processDoubleAndMixRamp != null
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

        public static bool TryProcess(ref BiquadFilterParameter2 param, ref BiquadFilterState state, Span<float> output, ReadOnlySpan<float> input)
        {
            if (!IsAvailable || output.IsEmpty || input.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            int n = Math.Min(output.Length, input.Length);
            fixed (BiquadFilterParameter2* pParam = &param)
            fixed (BiquadFilterState* pState = &state)
            fixed (float* pOut = output)
            fixed (float* pIn = input)
            {
                return _process(pParam, pState, pOut, pIn, (nuint)n) == 0;
            }
        }

        public static bool TryProcessAndMix(ref BiquadFilterParameter2 param, ref BiquadFilterState state, Span<float> output, ReadOnlySpan<float> input, float volume)
        {
            if (!IsAvailable || output.IsEmpty || input.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            int n = Math.Min(output.Length, input.Length);
            fixed (BiquadFilterParameter2* pParam = &param)
            fixed (BiquadFilterState* pState = &state)
            fixed (float* pOut = output)
            fixed (float* pIn = input)
            {
                return _processAndMix(pParam, pState, pOut, pIn, (nuint)n, volume) == 0;
            }
        }

        public static bool TryProcessAndMixRamp(ref BiquadFilterParameter2 param, ref BiquadFilterState state, Span<float> output, ReadOnlySpan<float> input, float volume0, float volume1, out float lastSample)
        {
            lastSample = 0f;
            if (!IsAvailable || output.IsEmpty || input.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            int n = Math.Min(output.Length, input.Length);
            float last = 0f;
            fixed (BiquadFilterParameter2* pParam = &param)
            fixed (BiquadFilterState* pState = &state)
            fixed (float* pOut = output)
            fixed (float* pIn = input)
            {
                if (_processAndMixRamp(pParam, pState, pOut, pIn, (nuint)n, volume0, volume1, &last) == 0)
                {
                    lastSample = last;
                    return true;
                }
            }
            return false;
        }

        public static bool TryProcessMulti(ReadOnlySpan<BiquadFilterParameter2> parameters, Span<BiquadFilterState> states, Span<float> output, ReadOnlySpan<float> input)
        {
            int stages = Math.Min(parameters.Length, states.Length);
            if (!IsAvailable || stages <= 0 || output.IsEmpty || input.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            int n = Math.Min(output.Length, input.Length);
            fixed (BiquadFilterParameter2* pParam = parameters)
            fixed (BiquadFilterState* pState = states)
            fixed (float* pOut = output)
            fixed (float* pIn = input)
            {
                return _processMulti(pParam, pState, (nuint)stages, pOut, pIn, (nuint)n) == 0;
            }
        }

        public static bool TryProcessDoubleAndMix(
            ref BiquadFilterParameter2 param0,
            ref BiquadFilterParameter2 param1,
            ref BiquadFilterState state0,
            ref BiquadFilterState state1,
            Span<float> output,
            ReadOnlySpan<float> input,
            float volume)
        {
            if (!IsAvailable || output.IsEmpty || input.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            int n = Math.Min(output.Length, input.Length);
            fixed (BiquadFilterParameter2* pP0 = &param0)
            fixed (BiquadFilterParameter2* pP1 = &param1)
            fixed (BiquadFilterState* pS0 = &state0)
            fixed (BiquadFilterState* pS1 = &state1)
            fixed (float* pOut = output)
            fixed (float* pIn = input)
            {
                return _processDoubleAndMix(pP0, pP1, pS0, pS1, pOut, pIn, (nuint)n, volume) == 0;
            }
        }

        public static bool TryProcessDoubleAndMixRamp(
            ref BiquadFilterParameter2 param0,
            ref BiquadFilterParameter2 param1,
            ref BiquadFilterState state0,
            ref BiquadFilterState state1,
            Span<float> output,
            ReadOnlySpan<float> input,
            float volume0,
            float volume1,
            out float lastSample)
        {
            lastSample = 0f;
            if (!IsAvailable || output.IsEmpty || input.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            int n = Math.Min(output.Length, input.Length);
            float last = 0f;
            fixed (BiquadFilterParameter2* pP0 = &param0)
            fixed (BiquadFilterParameter2* pP1 = &param1)
            fixed (BiquadFilterState* pS0 = &state0)
            fixed (BiquadFilterState* pS1 = &state1)
            fixed (float* pOut = output)
            fixed (float* pIn = input)
            {
                if (_processDoubleAndMixRamp(pP0, pP1, pS0, pS1, pOut, pIn, (nuint)n, volume0, volume1, &last) == 0)
                {
                    lastSample = last;
                    return true;
                }
            }
            return false;
        }
    }
}
