using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Ryujinx.Graphics.Gpu.Engine.GPFifo
{
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeGpfifoState
    {
        public uint Method;
        public uint Subchannel;
        public uint MethodCount;
        [MarshalAs(UnmanagedType.U1)]
        public bool NonIncrementing;
        [MarshalAs(UnmanagedType.U1)]
        public bool IncrementOnce;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeGpfifoParsedMethod
    {
        public uint MethodAddress;
        public int Argument;
        public uint Subchannel;
        public uint IsLastCall;
    }

    public enum NativeGpfifoEntryKind : uint
    {
        Method = 0,
        FastI2m = 1,
        FastUbo = 2,
    }

    public enum NativeGpfifoRunKind : byte
    {
        ImmMethod = 0,
        IncrRun = 1,
        NonIncrRun = 2,
        FastI2m = 3,
        FastUbo = 4,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeGpfifoParsedMethodV2
    {
        public ulong GpuVa;
        public uint MethodAddress;
        public int Argument;
        public uint Subchannel;
        public uint IsLastCall;
        public NativeGpfifoEntryKind Kind;
        public uint WordOffset;
        public uint WordCount;
    }

    [StructLayout(LayoutKind.Sequential, Size = 24)]
    public struct NativeGpfifoRunEntryV3
    {
        public ulong GpuVa;
        public uint WordOffset;
        public uint WordCount;
        public int ImmOrFlags;
        public ushort MethodAddress;
        public byte Subchannel;
        public NativeGpfifoRunKind Kind;
    }

    public static unsafe class NativeGpuGpFifo
    {
        private const string LibraryName = "ryu_gpu_gpfifo";
        internal const bool DefaultOptimal = false;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, nuint, NativeGpfifoState*, NativeGpfifoParsedMethod*, nuint, nuint*, int> _parseChunk;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong, int*, nuint, NativeGpfifoState*, NativeGpfifoParsedMethodV2*, nuint, nuint*, nuint*, int> _parseChunkV2;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong, int*, nuint, NativeGpfifoState*, NativeGpfifoRunEntryV3*, nuint, nuint*, nuint*, int> _parseRunsV3;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => RyurustRuntime.IsActive(_isAvailable);

        static NativeGpuGpFifo()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_gpu_gpfifo_version");
                    _parseChunk = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, nuint, NativeGpfifoState*, NativeGpfifoParsedMethod*, nuint, nuint*, int>)GetExportPtr(handle, "ryu_gpfifo_parse_chunk");
                    _parseChunkV2 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong, int*, nuint, NativeGpfifoState*, NativeGpfifoParsedMethodV2*, nuint, nuint*, nuint*, int>)GetExportPtr(handle, "ryu_gpfifo_parse_chunk_v2");
                    _parseRunsV3 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong, int*, nuint, NativeGpfifoState*, NativeGpfifoRunEntryV3*, nuint, nuint*, nuint*, int>)GetExportPtr(handle, "ryu_gpfifo_parse_runs_v3");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _parseChunk != null
                        && _parseChunkV2 != null
                        && _parseRunsV3 != null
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

        public static bool TryParseChunkV2(
            ulong baseGpuVa,
            ReadOnlySpan<int> commands,
            ref NativeGpfifoState state,
            Span<NativeGpfifoParsedMethodV2> outMethods,
            out int methodsCount,
            out int wordsConsumed)
        {
            methodsCount = 0;
            wordsConsumed = 0;
            if (!IsAvailable || commands.IsEmpty || outMethods.IsEmpty)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            nuint outCnt = 0;
            nuint consumed = 0;
            fixed (int* pCmd = commands)
            fixed (NativeGpfifoState* pState = &state)
            fixed (NativeGpfifoParsedMethodV2* pOut = outMethods)
            {
                if (_parseChunkV2(baseGpuVa, pCmd, (nuint)commands.Length, pState, pOut, (nuint)outMethods.Length, &outCnt, &consumed) == 0)
                {
                    methodsCount = (int)outCnt;
                    wordsConsumed = (int)consumed;
                    return true;
                }
            }
            return false;
        }

        public static bool TryParseRunsV3(
            ulong baseGpuVa,
            ReadOnlySpan<int> commands,
            ref NativeGpfifoState state,
            Span<NativeGpfifoRunEntryV3> outRuns,
            out int runsCount,
            out int wordsConsumed)
        {
            runsCount = 0;
            wordsConsumed = 0;
            if (!IsAvailable || commands.IsEmpty || outRuns.IsEmpty)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            nuint outCnt = 0;
            nuint consumed = 0;
            fixed (int* pCmd = commands)
            fixed (NativeGpfifoState* pState = &state)
            fixed (NativeGpfifoRunEntryV3* pOut = outRuns)
            {
                if (_parseRunsV3(baseGpuVa, pCmd, (nuint)commands.Length, pState, pOut, (nuint)outRuns.Length, &outCnt, &consumed) == 0)
                {
                    runsCount = (int)outCnt;
                    wordsConsumed = (int)consumed;
                    return true;
                }
            }
            return false;
        }
    }
}
