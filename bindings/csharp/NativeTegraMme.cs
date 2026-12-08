using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Ryujinx.Graphics.Gpu.Engine.MME
{
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeMmeMethodCall
    {
        public uint MethAddr;
        public int Value;
    }

    [Flags]
    public enum NativeMmeFlags : uint
    {
        None = 0,
        Overflow = 1 << 0,
        StepLimit = 1 << 1,
        ReadRegAfterSend = 1 << 2,
        NeedsFallback = 1 << 3,
    }

    public static unsafe class NativeTegraMme
    {
        private const string LibraryName = "ryu_tegra_mme";
        internal const bool DefaultOptimal = true;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, nuint, int, int*, nuint, int*, nuint, NativeMmeMethodCall*, nuint, nuint*, int> _execute;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, nuint, int, int*, nuint, int*, nuint, NativeMmeMethodCall*, nuint, nuint*, nuint*, uint*, int> _executeV2;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, nuint, uint> _matchHle;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => RyurustRuntime.IsActive(_isAvailable);

        static NativeTegraMme()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_tegra_mme_version");
                    _execute = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, nuint, int, int*, nuint, int*, nuint, NativeMmeMethodCall*, nuint, nuint*, int>)GetExportPtr(handle, "ryu_mme_execute");
                    _executeV2 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, nuint, int, int*, nuint, int*, nuint, NativeMmeMethodCall*, nuint, nuint*, nuint*, uint*, int>)GetExportPtr(handle, "ryu_mme_execute_v2");
                    _matchHle = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, nuint, uint>)GetExportPtr(handle, "ryu_mme_match_hle");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _execute != null
                        && _executeV2 != null
                        && _matchHle != null
                        && version >= 0x00010002;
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

        public static bool TryExecuteV2(
            ReadOnlySpan<int> code,
            int arg0,
            ReadOnlySpan<int> fifo,
            ReadOnlySpan<int> registers,
            Span<NativeMmeMethodCall> outCalls,
            out int callsCount,
            out int fifoConsumed,
            out NativeMmeFlags flags)
        {
            callsCount = 0;
            fifoConsumed = 0;
            flags = NativeMmeFlags.None;
            if (!IsAvailable || code.IsEmpty || outCalls.IsEmpty) return false;

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            nuint outCnt = 0;
            nuint fifoUsed = 0;
            uint rawFlags = 0;
            fixed (int* pCode = code)
            fixed (int* pFifo = fifo)
            fixed (int* pRegs = registers)
            fixed (NativeMmeMethodCall* pOut = outCalls)
            {
                if (_executeV2(
                    pCode, (nuint)code.Length,
                    arg0,
                    pFifo, (nuint)fifo.Length,
                    pRegs, (nuint)registers.Length,
                    pOut, (nuint)outCalls.Length,
                    &outCnt, &fifoUsed, &rawFlags) == 0)
                {
                    callsCount = (int)outCnt;
                    fifoConsumed = (int)fifoUsed;
                    flags = (NativeMmeFlags)rawFlags;
                    return flags == NativeMmeFlags.None;
                }
            }
            return false;
        }

        public static uint TryMatchHle(ReadOnlySpan<int> code)
        {
            if (!IsAvailable || code.IsEmpty)
            {
                return 0;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (int* pCode = code)
            {
                return _matchHle(pCode, (nuint)code.Length);
            }
        }
    }
}
