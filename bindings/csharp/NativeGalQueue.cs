using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Ryujinx.Graphics.GAL.Multithreading
{
    public static unsafe class NativeGalQueue
    {
        private const string LibraryName = "ryu_gal_queue";
        internal const bool DefaultOptimal = false;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl]<nuint, IntPtr> _poolCreate;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> _poolDestroy;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, byte*, nuint, nint> _poolInsert;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, byte*> _poolGet;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, int> _poolAdvance;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int> _poolReset;

        private static readonly delegate* unmanaged[Cdecl]<nuint, nuint, IntPtr> _spscCreate;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> _spscDestroy;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nint> _spscTryReserve;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, byte*> _spscTryReservePtr;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int> _spscCommit;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint> _spscCommitEx;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nint> _spscTryConsume;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, byte*> _spscTryConsumePtr;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int> _spscRelease;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, byte*> _spscGetSlotPtr;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int> _spscPendingCount;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => RyurustRuntime.IsActive(_isAvailable);

        static NativeGalQueue()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_gal_queue_version");
                    _poolCreate = (delegate* unmanaged[Cdecl]<nuint, IntPtr>)GetExportPtr(handle, "ryu_span_pool_create");
                    _poolDestroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetExportPtr(handle, "ryu_span_pool_destroy");
                    _poolInsert = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, byte*, nuint, nint>)GetExportPtr(handle, "ryu_span_pool_insert");
                    _poolGet = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, byte*>)GetExportPtr(handle, "ryu_span_pool_get");
                    _poolAdvance = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, int>)GetExportPtr(handle, "ryu_span_pool_advance");
                    _poolReset = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int>)GetExportPtr(handle, "ryu_span_pool_reset");

                    _spscCreate = (delegate* unmanaged[Cdecl]<nuint, nuint, IntPtr>)GetExportPtr(handle, "ryu_spsc_create");
                    _spscDestroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetExportPtr(handle, "ryu_spsc_destroy");
                    _spscTryReserve = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nint>)GetExportPtr(handle, "ryu_spsc_try_reserve");
                    _spscTryReservePtr = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, byte*>)GetExportPtr(handle, "ryu_spsc_try_reserve_ptr");
                    _spscCommit = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int>)GetExportPtr(handle, "ryu_spsc_commit");
                    _spscCommitEx = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint>)GetExportPtr(handle, "ryu_spsc_commit_ex");
                    _spscTryConsume = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nint>)GetExportPtr(handle, "ryu_spsc_try_consume");
                    _spscTryConsumePtr = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, byte*>)GetExportPtr(handle, "ryu_spsc_try_consume_ptr");
                    _spscRelease = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int>)GetExportPtr(handle, "ryu_spsc_release");
                    _spscGetSlotPtr = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint, byte*>)GetExportPtr(handle, "ryu_spsc_get_slot_ptr");
                    _spscPendingCount = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int>)GetExportPtr(handle, "ryu_spsc_pending_count");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _poolCreate != null
                        && _poolDestroy != null
                        && _poolInsert != null
                        && _poolGet != null
                        && _poolAdvance != null
                        && _poolReset != null
                        && _spscCreate != null
                        && _spscDestroy != null
                        && _spscTryReserve != null
                        && _spscTryReservePtr != null
                        && _spscCommit != null
                        && _spscCommitEx != null
                        && _spscTryConsume != null
                        && _spscTryConsumePtr != null
                        && _spscRelease != null
                        && _spscGetSlotPtr != null
                        && _spscPendingCount != null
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

        public static IntPtr CreateSpanPool(nuint size) => IsAvailable ? _poolCreate(size) : IntPtr.Zero;
        public static void DestroySpanPool(IntPtr pool) { if (pool != IntPtr.Zero && _poolDestroy != null) _poolDestroy(pool); }
        public static nint SpanPoolInsert(IntPtr pool, byte* data, nuint size)
        {
            if (pool == IntPtr.Zero || !IsAvailable) return -1;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            return _poolInsert(pool, data, size);
        }
        public static byte* SpanPoolGet(IntPtr pool, nuint size) => (pool != IntPtr.Zero && IsAvailable) ? _poolGet(pool, size) : null;
        public static int SpanPoolAdvance(IntPtr pool, nuint size) => (pool != IntPtr.Zero && IsAvailable) ? _poolAdvance(pool, size) : -1;
        public static int SpanPoolReset(IntPtr pool) => (pool != IntPtr.Zero && IsAvailable) ? _poolReset(pool) : -1;

        public static IntPtr CreateSpsc(nuint capacity, nuint elementSize) => IsAvailable ? _spscCreate(capacity, elementSize) : IntPtr.Zero;
        public static void DestroySpsc(IntPtr queue) { if (queue != IntPtr.Zero && _spscDestroy != null) _spscDestroy(queue); }

        public static byte* SpscTryReservePtr(IntPtr queue)
        {
            if (queue == IntPtr.Zero || !IsAvailable) return null;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            return _spscTryReservePtr(queue);
        }

        public static nuint SpscCommitEx(IntPtr queue) => (queue != IntPtr.Zero && IsAvailable) ? _spscCommitEx(queue) : 0;

        public static byte* SpscTryConsumePtr(IntPtr queue)
        {
            if (queue == IntPtr.Zero || !IsAvailable) return null;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            return _spscTryConsumePtr(queue);
        }

        public static int SpscRelease(IntPtr queue) => (queue != IntPtr.Zero && IsAvailable) ? _spscRelease(queue) : -1;
        public static int SpscPendingCount(IntPtr queue) => (queue != IntPtr.Zero && IsAvailable) ? _spscPendingCount(queue) : 0;
    }
}
