using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Ryujinx.Memory.Tracking
{
    public static unsafe class NativeMemoryTracking
    {
        private const string LibraryName = "ryu_memory_tracking";
        internal const bool DefaultOptimal = true;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl]<nuint, int, IntPtr> _create;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> _destroy;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, int> _isSet;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, nuint, int> _isSetRange;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, int, void> _set;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, nuint, int, void> _setRange;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int> _anySet;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, void> _clear;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint> _countSet;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, nuint*, int> _findNextSet;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, nuint, nuint*, nuint*, nuint, nuint> _findDirtyRanges;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => RyurustRuntime.IsActive(_isAvailable);

        static NativeMemoryTracking()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_memory_tracking_version");
                    _create = (delegate* unmanaged[Cdecl]<nuint, int, IntPtr>)GetExportPtr(handle, "ryu_bitmap_create");
                    _destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetExportPtr(handle, "ryu_bitmap_destroy");
                    _isSet = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, int>)GetExportPtr(handle, "ryu_bitmap_is_set");
                    _isSetRange = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, nuint, int>)GetExportPtr(handle, "ryu_bitmap_is_set_range");
                    _set = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, int, void>)GetExportPtr(handle, "ryu_bitmap_set");
                    _setRange = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, nuint, int, void>)GetExportPtr(handle, "ryu_bitmap_set_range");
                    _anySet = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int>)GetExportPtr(handle, "ryu_bitmap_any_set");
                    _clear = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, void>)GetExportPtr(handle, "ryu_bitmap_clear");
                    _countSet = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint>)GetExportPtr(handle, "ryu_bitmap_count_set");
                    _findNextSet = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, nuint*, int>)GetExportPtr(handle, "ryu_bitmap_find_next_set");
                    _findDirtyRanges = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, nuint, nuint*, nuint*, nuint, nuint>)GetExportPtr(handle, "ryu_bitmap_find_dirty_ranges");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _create != null
                        && _destroy != null
                        && _isSet != null
                        && _isSetRange != null
                        && _set != null
                        && _setRange != null
                        && _anySet != null
                        && _clear != null
                        && _countSet != null
                        && _findNextSet != null
                        && _findDirtyRanges != null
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

        public static IntPtr Create(nuint bitCount, bool initialSet) => IsAvailable ? _create(bitCount, initialSet ? 1 : 0) : IntPtr.Zero;
        public static void Destroy(IntPtr bm) { if (bm != IntPtr.Zero && _destroy != null) _destroy(bm); }
        public static bool IsSet(IntPtr bm, nuint bit)
        {
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            return _isSet(bm, bit) == 1;
        }
        public static bool IsSetRange(IntPtr bm, nuint start, nuint end)
        {
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            return _isSetRange(bm, start, end) == 1;
        }
        public static void Set(IntPtr bm, nuint bit, bool value)
        {
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            _set(bm, bit, value ? 1 : 0);
        }
        public static void SetRange(IntPtr bm, nuint start, nuint end, bool value)
        {
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            _setRange(bm, start, end, value ? 1 : 0);
        }
        public static bool AnySet(IntPtr bm) => bm != IntPtr.Zero && IsAvailable && _anySet(bm) == 1;
        public static void Clear(IntPtr bm) { if (bm != IntPtr.Zero && IsAvailable) _clear(bm); }
        public static nuint CountSet(IntPtr bm) => bm == IntPtr.Zero || !IsAvailable ? 0 : _countSet(bm);
        public static bool FindNextSet(IntPtr bm, nuint fromBit, out nuint bit)
        {
            if (bm == IntPtr.Zero || !IsAvailable)
            {
                bit = 0;
                return false;
            }

            nuint b = 0;
            bool ok = _findNextSet(bm, fromBit, &b) == 0;
            bit = b;
            return ok;
        }

        public static int FindDirtyRanges(IntPtr bm, nuint startBit, nuint endBit, Span<nuint> outStarts, Span<nuint> outCounts)
        {
            int cap = Math.Min(outStarts.Length, outCounts.Length);
            if (bm == IntPtr.Zero || !IsAvailable || cap <= 0) return 0;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (nuint* pStarts = outStarts)
            fixed (nuint* pCounts = outCounts)
            {
                return (int)_findDirtyRanges(bm, startBit, endBit, pStarts, pCounts, (nuint)cap);
            }
        }
    }
}
