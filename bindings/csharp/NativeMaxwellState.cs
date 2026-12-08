using System;
using System.Collections.Generic;
using System.Reflection;

namespace Ryujinx.Common
{
    public static unsafe class NativeMaxwellState
    {
        private const string LibraryName = "ryu_maxwell_state";
        internal const bool DefaultOptimal = false;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr> _create;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> _destroy;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, byte, void> _mapReg;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, byte, void> _mapRange;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, void> _setDirty;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint*, nuint, void> _setDirtyBatch;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, byte, void> _forceDirty;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, void> _setAllDirty;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong> _getDirtyMask;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, byte*, byte*, nuint, ulong> _scanChanges;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, uint*, nuint, nuint> _collectDirty;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, void> _clearDirty;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, ulong> _hash64;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, int> _hash32;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, byte*, nuint, int> _equals;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, byte*, nuint, byte*, nuint, byte*, nuint, ulong> _hash64Segments;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, byte*, nuint, byte*, nuint, byte*, nuint, int> _hash32Segments;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, byte*, nuint, byte*, nuint, byte*, nuint, byte*, byte*, byte*, byte*, byte*, int> _equalsSegments;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => RyurustRuntime.IsActive(_isAvailable);

        static NativeMaxwellState()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_maxwell_state_version");
                    _create = (delegate* unmanaged[Cdecl]<IntPtr>)GetExportPtr(handle, "ryu_maxwell_tracker_create");
                    _destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetExportPtr(handle, "ryu_maxwell_tracker_destroy");
                    _mapReg = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, byte, void>)GetExportPtr(handle, "ryu_maxwell_tracker_map_register");
                    _mapRange = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, byte, void>)GetExportPtr(handle, "ryu_maxwell_tracker_map_range");
                    _setDirty = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, void>)GetExportPtr(handle, "ryu_maxwell_tracker_set_dirty");
                    _setDirtyBatch = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint*, nuint, void>)GetExportPtr(handle, "ryu_maxwell_tracker_set_dirty_batch");
                    _forceDirty = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, byte, void>)GetExportPtr(handle, "ryu_maxwell_tracker_force_dirty");
                    _setAllDirty = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, void>)GetExportPtr(handle, "ryu_maxwell_tracker_set_all_dirty");
                    _getDirtyMask = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong>)GetExportPtr(handle, "ryu_maxwell_tracker_get_dirty_mask");
                    _scanChanges = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, byte*, byte*, nuint, ulong>)GetExportPtr(handle, "ryu_maxwell_tracker_scan_changes");
                    _collectDirty = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, uint*, nuint, nuint>)GetExportPtr(handle, "ryu_maxwell_tracker_collect_dirty");
                    _clearDirty = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, void>)GetExportPtr(handle, "ryu_maxwell_tracker_clear_dirty");
                    _hash64 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, ulong>)GetExportPtr(handle, "ryu_maxwell_pipeline_hash64");
                    _hash32 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, int>)GetExportPtr(handle, "ryu_maxwell_pipeline_hash32");
                    _equals = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, byte*, nuint, int>)GetExportPtr(handle, "ryu_maxwell_pipeline_equals");
                    _hash64Segments = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, byte*, nuint, byte*, nuint, byte*, nuint, ulong>)GetExportPtr(handle, "ryu_maxwell_pipeline_hash64_segments");
                    _hash32Segments = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, byte*, nuint, byte*, nuint, byte*, nuint, int>)GetExportPtr(handle, "ryu_maxwell_pipeline_hash32_segments");
                    _equalsSegments = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, byte*, nuint, byte*, nuint, byte*, nuint, byte*, byte*, byte*, byte*, byte*, int>)GetExportPtr(handle, "ryu_maxwell_pipeline_equals_segments");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _create != null
                        && _destroy != null
                        && _mapReg != null
                        && _mapRange != null
                        && _setDirty != null
                        && _setDirtyBatch != null
                        && _forceDirty != null
                        && _setAllDirty != null
                        && _getDirtyMask != null
                        && _scanChanges != null
                        && _collectDirty != null
                        && _clearDirty != null
                        && _hash64 != null
                        && _hash32 != null
                        && _equals != null
                        && _hash64Segments != null
                        && _hash32Segments != null
                        && _equalsSegments != null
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

        public static IntPtr CreateTracker() => IsAvailable ? _create() : IntPtr.Zero;
        public static void DestroyTracker(IntPtr handle) { if (handle != IntPtr.Zero && _destroy != null) _destroy(handle); }

        public static void MapRegister(IntPtr handle, uint regOffset, byte groupIndex)
        {
            if (handle == IntPtr.Zero || !IsAvailable) return;
            _mapReg(handle, regOffset, groupIndex);
        }

        public static void MapRange(IntPtr handle, uint startOffset, uint sizeBytes, byte groupIndex)
        {
            if (handle == IntPtr.Zero || !IsAvailable) return;
            _mapRange(handle, startOffset, sizeBytes, groupIndex);
        }

        public static void SetDirty(IntPtr handle, uint regOffset)
        {
            if (handle == IntPtr.Zero || !IsAvailable) return;
            _setDirty(handle, regOffset);
        }

        public static void SetDirtyBatch(IntPtr handle, ReadOnlySpan<uint> offsets)
        {
            if (handle == IntPtr.Zero || !IsAvailable || offsets.IsEmpty) return;
            fixed (uint* p = offsets) _setDirtyBatch(handle, p, (nuint)offsets.Length);
        }

        public static void ForceDirty(IntPtr handle, byte groupIndex)
        {
            if (handle == IntPtr.Zero || !IsAvailable) return;
            _forceDirty(handle, groupIndex);
        }

        public static void SetAllDirty(IntPtr handle)
        {
            if (handle == IntPtr.Zero || !IsAvailable) return;
            _setAllDirty(handle);
        }

        public static ulong GetDirtyMask(IntPtr handle) => (handle != IntPtr.Zero && IsAvailable) ? _getDirtyMask(handle) : 0;

        public static ulong ScanChanges(IntPtr handle, ReadOnlySpan<byte> current, ReadOnlySpan<byte> shadow)
        {
            if (handle == IntPtr.Zero || !IsAvailable) return 0;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            int len = Math.Min(current.Length, shadow.Length);
            fixed (byte* pCur = current)
            fixed (byte* pShad = shadow)
            {
                return _scanChanges(handle, pCur, pShad, (nuint)len);
            }
        }

        public static int CollectDirty(IntPtr handle, ulong checkMask, Span<uint> outGroups)
        {
            if (handle == IntPtr.Zero || !IsAvailable || outGroups.IsEmpty) return 0;
            fixed (uint* pOut = outGroups)
            {
                return (int)_collectDirty(handle, checkMask, pOut, (nuint)outGroups.Length);
            }
        }

        public static void ClearDirty(IntPtr handle, ulong mask)
        {
            if (handle == IntPtr.Zero || !IsAvailable) return;
            _clearDirty(handle, mask);
        }

        public static ulong PipelineHash64(ReadOnlySpan<byte> data)
        {
            if (!IsAvailable || data.IsEmpty) return 0;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* p = data) return _hash64(p, (nuint)data.Length);
        }

        public static int PipelineHash32(ReadOnlySpan<byte> data)
        {
            if (!IsAvailable || data.IsEmpty) return 0;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* p = data) return _hash32(p, (nuint)data.Length);
        }

        public static bool PipelineEquals(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
        {
            if (!IsAvailable || a.Length != b.Length) return false;
            if (a.IsEmpty) return true;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pA = a)
            fixed (byte* pB = b)
            {
                return _equals(pA, pB, (nuint)a.Length) == 1;
            }
        }

        public static ulong PipelineHash64Segments(ReadOnlySpan<byte> ids, ReadOnlySpan<byte> s1, ReadOnlySpan<byte> s2, ReadOnlySpan<byte> s3, ReadOnlySpan<byte> s4)
        {
            if (!IsAvailable) return 0;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pId = ids)
            fixed (byte* p1 = s1)
            fixed (byte* p2 = s2)
            fixed (byte* p3 = s3)
            fixed (byte* p4 = s4)
            {
                return _hash64Segments(pId, (nuint)ids.Length, p1, (nuint)s1.Length, p2, (nuint)s2.Length, p3, (nuint)s3.Length, p4, (nuint)s4.Length);
            }
        }

        public static int PipelineHash32Segments(ReadOnlySpan<byte> ids, ReadOnlySpan<byte> s1, ReadOnlySpan<byte> s2, ReadOnlySpan<byte> s3, ReadOnlySpan<byte> s4)
        {
            if (!IsAvailable) return 0;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pId = ids)
            fixed (byte* p1 = s1)
            fixed (byte* p2 = s2)
            fixed (byte* p3 = s3)
            fixed (byte* p4 = s4)
            {
                return _hash32Segments(pId, (nuint)ids.Length, p1, (nuint)s1.Length, p2, (nuint)s2.Length, p3, (nuint)s3.Length, p4, (nuint)s4.Length);
            }
        }

        public static bool PipelineEqualsSegments(
            ReadOnlySpan<byte> idsA, ReadOnlySpan<byte> s1A, ReadOnlySpan<byte> s2A, ReadOnlySpan<byte> s3A, ReadOnlySpan<byte> s4A,
            ReadOnlySpan<byte> idsB, ReadOnlySpan<byte> s1B, ReadOnlySpan<byte> s2B, ReadOnlySpan<byte> s3B, ReadOnlySpan<byte> s4B)
        {
            if (!IsAvailable || idsA.Length != idsB.Length || s1A.Length != s1B.Length || s2A.Length != s2B.Length || s3A.Length != s3B.Length || s4A.Length != s4B.Length)
            {
                return false;
            }
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pIdA = idsA)
            fixed (byte* p1A = s1A)
            fixed (byte* p2A = s2A)
            fixed (byte* p3A = s3A)
            fixed (byte* p4A = s4A)
            fixed (byte* pIdB = idsB)
            fixed (byte* p1B = s1B)
            fixed (byte* p2B = s2B)
            fixed (byte* p3B = s3B)
            fixed (byte* p4B = s4B)
            {
                return _equalsSegments(pIdA, (nuint)idsA.Length, p1A, (nuint)s1A.Length, p2A, (nuint)s2A.Length, p3A, (nuint)s3A.Length, p4A, (nuint)s4A.Length,
                    pIdB, p1B, p2B, p3B, p4B) == 1;
            }
        }
    }
}
