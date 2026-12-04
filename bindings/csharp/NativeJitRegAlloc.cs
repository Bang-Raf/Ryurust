using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace ARMeilleure.CodeGen.RegisterAllocators
{
    public static unsafe class NativeJitRegAlloc
    {
        private const string LibraryName = "ryu_jit_regalloc";
        internal const bool DefaultOptimal = true;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr> _create;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> _destroy;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, void> _reset;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, int, int, byte, byte, short, uint> _addInterval;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, uint, nuint> _runPass;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint*, uint*, byte*, short*, int> _getFixedConflict;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, uint*, short*, int*, int> _getResult;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, nuint, int> _getHighestIndex;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong*, ulong*, nuint, uint> _bitsetOr;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong*, ulong*, nuint, uint> _bitsetAndNot;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => _isAvailable && !RyurustRuntime.BypassNative;

        static NativeJitRegAlloc()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_jit_regalloc_version");
                    _create = (delegate* unmanaged[Cdecl]<IntPtr>)GetExportPtr(handle, "ryu_regalloc_create");
                    _destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetExportPtr(handle, "ryu_regalloc_destroy");
                    _reset = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, void>)GetExportPtr(handle, "ryu_regalloc_reset");
                    _addInterval = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, int, int, byte, byte, short, uint>)GetExportPtr(handle, "ryu_regalloc_add_interval");
                    _runPass = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, uint, nuint>)GetExportPtr(handle, "ryu_regalloc_run_pass");
                    _getFixedConflict = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint*, uint*, byte*, short*, int>)GetExportPtr(handle, "ryu_regalloc_get_fixed_conflict");
                    _getResult = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, uint*, short*, int*, int>)GetExportPtr(handle, "ryu_regalloc_get_result");
                    _getHighestIndex = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, nuint, int>)GetExportPtr(handle, "ryu_regalloc_get_highest_index");
                    _bitsetOr = (delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong*, ulong*, nuint, uint>)GetExportPtr(handle, "ryu_regalloc_bitset_or");
                    _bitsetAndNot = (delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong*, ulong*, nuint, uint>)GetExportPtr(handle, "ryu_regalloc_bitset_and_not");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _create != null
                        && _destroy != null
                        && _reset != null
                        && _addInterval != null
                        && _runPass != null
                        && _getFixedConflict != null
                        && _getResult != null
                        && _getHighestIndex != null
                        && _bitsetOr != null
                        && _bitsetAndNot != null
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

        public static IntPtr Create() => IsAvailable ? _create() : IntPtr.Zero;

        public static void Destroy(IntPtr ctx)
        {
            if (ctx != IntPtr.Zero && _destroy != null)
            {
                _destroy(ctx);
            }
        }

        public static void Reset(IntPtr ctx)
        {
            if (ctx != IntPtr.Zero && IsAvailable)
            {
                _reset(ctx);
            }
        }

        public static uint AddInterval(IntPtr ctx, uint id, int start, int end, byte regType, bool isFixed, short fixedReg)
        {
            if (ctx == IntPtr.Zero || !IsAvailable)
            {
                return uint.MaxValue;
            }

            return _addInterval(ctx, id, start, end, regType, isFixed ? (byte)1 : (byte)0, fixedReg);
        }

        public static int RunPass(IntPtr ctx, uint intAvail, uint vecAvail, uint regCount)
        {
            if (ctx == IntPtr.Zero || !IsAvailable)
            {
                return -1;
            }

            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            return (int)_runPass(ctx, intAvail, vecAvail, regCount);
        }

        public static bool GetResult(IntPtr ctx, int index, out uint id, out short reg, out int spillOffset)
        {
            id = 0;
            reg = -1;
            spillOffset = -1;
            if (ctx == IntPtr.Zero || !IsAvailable || index < 0)
            {
                return false;
            }

            fixed (uint* pId = &id)
            fixed (short* pReg = &reg)
            fixed (int* pSpill = &spillOffset)
            {
                return _getResult(ctx, (nuint)index, pId, pReg, pSpill) == 1;
            }
        }

        public static bool GetFixedConflict(IntPtr ctx, out uint firstId, out uint secondId, out byte regType, out short reg)
        {
            firstId = 0;
            secondId = 0;
            regType = 0;
            reg = 0;
            if (ctx == IntPtr.Zero || !IsAvailable)
            {
                return false;
            }

            fixed (uint* pFirst = &firstId)
            fixed (uint* pSecond = &secondId)
            fixed (byte* pType = &regType)
            fixed (short* pReg = &reg)
            {
                return _getFixedConflict(ctx, pFirst, pSecond, pType, pReg) == 1;
            }
        }

        public static int GetHighestIndex(ReadOnlySpan<int> span)
        {
            if (!IsAvailable || span.IsEmpty)
            {
                return -1;
            }

            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            fixed (int* pSpan = span)
            {
                return _getHighestIndex(pSpan, (nuint)span.Length);
            }
        }

        public static bool BitsetOr(long* dst, long* src, int wordCount)
        {
            if (!IsAvailable || dst == null || src == null || wordCount <= 0)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            return _bitsetOr((ulong*)dst, (ulong*)src, (nuint)wordCount) != 0;
        }

        public static bool BitsetAndNot(long* dst, long* src, int wordCount)
        {
            if (!IsAvailable || dst == null || src == null || wordCount <= 0)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            return _bitsetAndNot((ulong*)dst, (ulong*)src, (nuint)wordCount) != 0;
        }
    }
}
