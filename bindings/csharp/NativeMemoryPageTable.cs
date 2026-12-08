using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace Ryujinx.Memory
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RyuContiguousRun
    {
        public ulong StartValue;
        public ulong Size;
    }

    public static unsafe class NativeMemoryPageTable
    {
        private const string LibraryName = "ryu_memory_pagetable";
        internal const bool DefaultOptimal = true;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr> _create;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> _destroy;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nint*> _l0Ptr;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong> _read;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, ulong, ulong, void> _map;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, ulong, void> _unmap;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, ulong, ulong, ulong, void> _mapRange;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, ulong, ulong, void> _unmapRange;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong*, nuint, ulong*, int> _readBatch;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, byte> _isRangeNonZero;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, byte> _isContiguous;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, RyuContiguousRun*, nuint, nuint> _coalesceRuns;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => RyurustRuntime.IsActive(_isAvailable);

        static NativeMemoryPageTable()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_memory_pagetable_version");
                    _create = (delegate* unmanaged[Cdecl]<IntPtr>)GetExportPtr(handle, "ryu_pagetable_create");
                    _destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetExportPtr(handle, "ryu_pagetable_destroy");
                    _l0Ptr = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nint*>)GetExportPtr(handle, "ryu_pagetable_l0_ptr");
                    _read = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong>)GetExportPtr(handle, "ryu_pagetable_read");
                    _map = (delegate* unmanaged[Cdecl]<IntPtr, ulong, ulong, void>)GetExportPtr(handle, "ryu_pagetable_map");
                    _unmap = (delegate* unmanaged[Cdecl]<IntPtr, ulong, void>)GetExportPtr(handle, "ryu_pagetable_unmap");
                    _mapRange = (delegate* unmanaged[Cdecl]<IntPtr, ulong, ulong, ulong, void>)GetExportPtr(handle, "ryu_pagetable_map_range");
                    _unmapRange = (delegate* unmanaged[Cdecl]<IntPtr, ulong, ulong, void>)GetExportPtr(handle, "ryu_pagetable_unmap_range");
                    _readBatch = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong*, nuint, ulong*, int>)GetExportPtr(handle, "ryu_pagetable_read_batch");
                    _isRangeNonZero = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, byte>)GetExportPtr(handle, "ryu_pagetable_is_range_nonzero");
                    _isContiguous = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, byte>)GetExportPtr(handle, "ryu_pagetable_is_contiguous");
                    _coalesceRuns = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, RyuContiguousRun*, nuint, nuint>)GetExportPtr(handle, "ryu_pagetable_coalesce_runs");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _create != null
                        && _destroy != null
                        && _l0Ptr != null
                        && _read != null
                        && _map != null
                        && _unmap != null
                        && _mapRange != null
                        && _unmapRange != null
                        && _readBatch != null
                        && _isRangeNonZero != null
                        && _isContiguous != null
                        && _coalesceRuns != null
                        && version is >= 0x00010001 and < 0x00020000;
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
        public static void Destroy(IntPtr pt) { if (pt != IntPtr.Zero && _destroy != null) _destroy(pt); }

        public static nint* GetL0Ptr(IntPtr pt) => pt != IntPtr.Zero && _l0Ptr != null ? _l0Ptr(pt) : null;

        /// <summary>
        /// Walks the 4-level radix page table inline using volatile loads.
        /// Precondition: <paramref name="l0"/> is non-null and kept alive by the owning handle for the duration of the call.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong ReadInline(nint* l0, ulong va)
        {
            int l0Idx = (int)((va >> 39) & 0x1FF);
            nint l1 = Volatile.Read(ref l0[l0Idx]);
            if (l1 == 0)
            {
                return 0;
            }

            int l1Idx = (int)((va >> 30) & 0x1FF);
            nint l2 = Volatile.Read(ref ((nint*)l1)[l1Idx]);
            if (l2 == 0)
            {
                return 0;
            }

            int l2Idx = (int)((va >> 21) & 0x1FF);
            nint l3 = Volatile.Read(ref ((nint*)l2)[l2Idx]);
            if (l3 == 0)
            {
                return 0;
            }

            int l3Idx = (int)((va >> 12) & 0x1FF);
            return Volatile.Read(ref ((ulong*)l3)[l3Idx]);
        }

        /// <summary>
        /// Checks inline via volatile loads whether every page in `[startVa, startVa + pageCount * 4096)` is non-zero.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsRangeNonZeroInline(nint* l0, ulong startVa, ulong pageCount)
        {
            if (pageCount == 0)
            {
                return true;
            }

            const ulong PageIndexLimit = 1UL << 36;
            ulong page = startVa >> 12;
            if (page >= PageIndexLimit)
            {
                return true;
            }

            ulong end = PageIndexLimit - page < pageCount ? PageIndexLimit : page + pageCount;
            while (page < end)
            {
                int l3Start = (int)(page & 0x1FFUL);
                int l2Idx = (int)((page >> 9) & 0x1FFUL);
                int l1Idx = (int)((page >> 18) & 0x1FFUL);
                int l0Idx = (int)((page >> 27) & 0x1FFUL);

                nint l1 = Volatile.Read(ref l0[l0Idx]);
                if (l1 == 0)
                {
                    return false;
                }

                nint l2 = Volatile.Read(ref ((nint*)l1)[l1Idx]);
                if (l2 == 0)
                {
                    return false;
                }

                nint l3 = Volatile.Read(ref ((nint*)l2)[l2Idx]);
                if (l3 == 0)
                {
                    return false;
                }

                int l3Count = (int)Math.Min(512UL - (ulong)l3Start, end - page);
                ulong* entries = (ulong*)l3 + l3Start;
                for (int i = 0; i < l3Count; i++)
                {
                    if (Volatile.Read(ref entries[i]) == 0)
                    {
                        return false;
                    }
                }

                page += (ulong)l3Count;
            }

            return true;
        }

        /// <summary>
        /// Checks inline via volatile loads whether `[startVa, startVa + pageCount * 4096)` maps contiguous host addresses.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsContiguousInline(nint* l0, ulong startVa, ulong pageCount)
        {
            if (pageCount <= 1)
            {
                return true;
            }

            const ulong PageIndexLimit = 1UL << 36;
            ulong page = startVa >> 12;
            if (page >= PageIndexLimit)
            {
                return true;
            }

            ulong end = PageIndexLimit - page < pageCount ? PageIndexLimit : page + pageCount;
            bool hasExpected = false;
            ulong expected = 0;

            while (page < end)
            {
                int l3Start = (int)(page & 0x1FFUL);
                int l2Idx = (int)((page >> 9) & 0x1FFUL);
                int l1Idx = (int)((page >> 18) & 0x1FFUL);
                int l0Idx = (int)((page >> 27) & 0x1FFUL);

                nint l1 = Volatile.Read(ref l0[l0Idx]);
                if (l1 == 0)
                {
                    ulong nextPage = Math.Min(((page >> 27) + 1) << 27, end);
                    if ((nextPage - page) >= 2 || (hasExpected && expected != 0))
                    {
                        return false;
                    }

                    expected = 4096UL;
                    hasExpected = true;
                    page = nextPage;
                    continue;
                }

                nint l2 = Volatile.Read(ref ((nint*)l1)[l1Idx]);
                if (l2 == 0)
                {
                    ulong nextPage = Math.Min(((page >> 18) + 1) << 18, end);
                    if ((nextPage - page) >= 2 || (hasExpected && expected != 0))
                    {
                        return false;
                    }

                    expected = 4096UL;
                    hasExpected = true;
                    page = nextPage;
                    continue;
                }

                nint l3 = Volatile.Read(ref ((nint*)l2)[l2Idx]);
                if (l3 == 0)
                {
                    ulong nextPage = Math.Min(((page >> 9) + 1) << 9, end);
                    if ((nextPage - page) >= 2 || (hasExpected && expected != 0))
                    {
                        return false;
                    }

                    expected = 4096UL;
                    hasExpected = true;
                    page = nextPage;
                    continue;
                }

                int l3Count = (int)Math.Min(512UL - (ulong)l3Start, end - page);
                ulong* entries = (ulong*)l3 + l3Start;
                for (int i = 0; i < l3Count; i++)
                {
                    ulong val = Volatile.Read(ref entries[i]);
                    if (hasExpected && val != expected)
                    {
                        return false;
                    }

                    expected = unchecked(val + 4096UL);
                    hasExpected = true;
                }

                page += (ulong)l3Count;
            }

            return true;
        }

        public static ulong Read(IntPtr pt, ulong va)
        {
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            return _read(pt, va);
        }

        public static void Map(IntPtr pt, ulong va, ulong value)
        {
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            _map(pt, va, value);
        }

        public static void Unmap(IntPtr pt, ulong va)
        {
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            _unmap(pt, va);
        }

        public static void MapRange(IntPtr pt, ulong va, ulong size, ulong hostPtrBase)
        {
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            _mapRange(pt, va, size, hostPtrBase);
        }

        public static void UnmapRange(IntPtr pt, ulong va, ulong size)
        {
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            _unmapRange(pt, va, size);
        }

        public static bool IsRangeNonZero(IntPtr pt, ulong startVa, ulong pageCount)
        {
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            return _isRangeNonZero(pt, startVa, pageCount) != 0;
        }

        public static bool IsContiguous(IntPtr pt, ulong startVa, ulong pageCount)
        {
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            return _isContiguous(pt, startVa, pageCount) != 0;
        }

        public static int CoalesceRuns(IntPtr pt, ulong startVa, ulong pageCount, Span<RyuContiguousRun> outRuns)
        {
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (RyuContiguousRun* pOut = outRuns)
            {
                return (int)_coalesceRuns(pt, startVa, pageCount, pOut, (nuint)outRuns.Length);
            }
        }

        public static bool ReadBatch(IntPtr pt, ReadOnlySpan<ulong> vas, Span<ulong> outValues)
        {
            int count = Math.Min(vas.Length, outValues.Length);
            if (pt == IntPtr.Zero || !IsAvailable || count <= 0) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (ulong* pVa = vas)
            fixed (ulong* pOut = outValues)
            {
                return _readBatch(pt, pVa, (nuint)count, pOut) == 0;
            }
        }
    }
}
