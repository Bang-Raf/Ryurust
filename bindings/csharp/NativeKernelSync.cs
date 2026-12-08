using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Ryujinx.HLE.HOS.Kernel.Threading
{
    public static unsafe class NativeKernelSync
    {
        private const string LibraryName = "ryu_kernel_sync";
        internal const bool DefaultOptimal = false;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr> _create;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> _destroy;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, ulong, ulong, int, int> _insertWaiter;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, ulong, ulong, int> _removeWaiter;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, ulong, ulong, int, int> _updatePriority;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, ulong, int, ulong*, nuint, int> _wakeWaiters;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, ulong, int> _getWaiterCount;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, ulong, int, int> _computeModifyAddend;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, int> _clear;

        private static readonly delegate* unmanaged[Cdecl]<IntPtr> _createUnsync;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> _destroyUnsync;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, int, int> _unsyncInsertWaiter;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, int> _unsyncRemoveWaiter;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, int, int> _unsyncUpdatePriority;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, int, ulong*, nuint, int> _unsyncWakeWaiters;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, int> _unsyncGetWaiterCount;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, int, int> _unsyncComputeModifyAddend;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int> _unsyncClear;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => RyurustRuntime.IsActive(_isAvailable);

        static NativeKernelSync()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_kernel_sync_version");
                    _create = (delegate* unmanaged[Cdecl]<IntPtr>)GetExportPtr(handle, "ryu_arbiter_create");
                    _destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetExportPtr(handle, "ryu_arbiter_destroy");
                    _insertWaiter = (delegate* unmanaged[Cdecl]<IntPtr, ulong, ulong, int, int>)GetExportPtr(handle, "ryu_arbiter_insert_waiter");
                    _removeWaiter = (delegate* unmanaged[Cdecl]<IntPtr, ulong, ulong, int>)GetExportPtr(handle, "ryu_arbiter_remove_waiter");
                    _updatePriority = (delegate* unmanaged[Cdecl]<IntPtr, ulong, ulong, int, int>)GetExportPtr(handle, "ryu_arbiter_update_priority");
                    _wakeWaiters = (delegate* unmanaged[Cdecl]<IntPtr, ulong, int, ulong*, nuint, int>)GetExportPtr(handle, "ryu_arbiter_wake_waiters");
                    _getWaiterCount = (delegate* unmanaged[Cdecl]<IntPtr, ulong, int>)GetExportPtr(handle, "ryu_arbiter_get_waiter_count");
                    _computeModifyAddend = (delegate* unmanaged[Cdecl]<IntPtr, ulong, int, int>)GetExportPtr(handle, "ryu_arbiter_compute_modify_addend");
                    _clear = (delegate* unmanaged[Cdecl]<IntPtr, int>)GetExportPtr(handle, "ryu_arbiter_clear");

                    _createUnsync = (delegate* unmanaged[Cdecl]<IntPtr>)GetExportPtr(handle, "ryu_arbiter_create_unsync");
                    _destroyUnsync = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetExportPtr(handle, "ryu_arbiter_destroy_unsync");
                    _unsyncInsertWaiter = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, int, int>)GetExportPtr(handle, "ryu_arbiter_unsync_insert_waiter");
                    _unsyncRemoveWaiter = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, int>)GetExportPtr(handle, "ryu_arbiter_unsync_remove_waiter");
                    _unsyncUpdatePriority = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, int, int>)GetExportPtr(handle, "ryu_arbiter_unsync_update_priority");
                    _unsyncWakeWaiters = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, int, ulong*, nuint, int>)GetExportPtr(handle, "ryu_arbiter_unsync_wake_waiters");
                    _unsyncGetWaiterCount = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, int>)GetExportPtr(handle, "ryu_arbiter_unsync_get_waiter_count");
                    _unsyncComputeModifyAddend = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, int, int>)GetExportPtr(handle, "ryu_arbiter_unsync_compute_modify_addend");
                    _unsyncClear = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int>)GetExportPtr(handle, "ryu_arbiter_unsync_clear");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _create != null
                        && _destroy != null
                        && _insertWaiter != null
                        && _removeWaiter != null
                        && _updatePriority != null
                        && _wakeWaiters != null
                        && _getWaiterCount != null
                        && _computeModifyAddend != null
                        && _clear != null
                        && _createUnsync != null
                        && _destroyUnsync != null
                        && _unsyncInsertWaiter != null
                        && _unsyncRemoveWaiter != null
                        && _unsyncUpdatePriority != null
                        && _unsyncWakeWaiters != null
                        && _unsyncGetWaiterCount != null
                        && _unsyncComputeModifyAddend != null
                        && _unsyncClear != null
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

        public static IntPtr CreateUnsync() => IsAvailable ? _createUnsync() : IntPtr.Zero;
        public static void DestroyUnsync(IntPtr reg) { if (reg != IntPtr.Zero && _destroyUnsync != null) _destroyUnsync(reg); }

        public static void UnsyncInsertWaiter(IntPtr reg, ulong address, ulong threadId, int priority)
        {
            if (reg == IntPtr.Zero || !IsAvailable) return;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            _unsyncInsertWaiter(reg, address, threadId, priority);
        }

        public static bool UnsyncRemoveWaiter(IntPtr reg, ulong address, ulong threadId) =>
            reg != IntPtr.Zero && IsAvailable && _unsyncRemoveWaiter(reg, address, threadId) == 1;

        public static bool UnsyncUpdatePriority(IntPtr reg, ulong address, ulong threadId, int newPriority) =>
            reg != IntPtr.Zero && IsAvailable && _unsyncUpdatePriority(reg, address, threadId, newPriority) == 1;

        public static int UnsyncWakeWaiters(IntPtr reg, ulong address, int count, Span<ulong> outWoken)
        {
            if (reg == IntPtr.Zero || !IsAvailable) return 0;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (ulong* pOut = outWoken)
            {
                return _unsyncWakeWaiters(reg, address, count, pOut, (nuint)outWoken.Length);
            }
        }

        public static int UnsyncGetWaiterCount(IntPtr reg, ulong address) => (reg != IntPtr.Zero && IsAvailable) ? _unsyncGetWaiterCount(reg, address) : 0;
        public static int UnsyncComputeModifyAddend(IntPtr reg, ulong address, int count) => (reg != IntPtr.Zero && IsAvailable) ? _unsyncComputeModifyAddend(reg, address, count) : 0;
        public static void UnsyncClear(IntPtr reg) { if (reg != IntPtr.Zero && IsAvailable) _unsyncClear(reg); }

        public static IntPtr Create() => IsAvailable ? _create() : IntPtr.Zero;
        public static void Destroy(IntPtr reg) { if (reg != IntPtr.Zero && _destroy != null) _destroy(reg); }
        public static void InsertWaiter(IntPtr reg, ulong address, ulong threadId, int priority) { if (reg != IntPtr.Zero && IsAvailable) _insertWaiter(reg, address, threadId, priority); }
        public static bool RemoveWaiter(IntPtr reg, ulong address, ulong threadId) => reg != IntPtr.Zero && IsAvailable && _removeWaiter(reg, address, threadId) == 1;
        public static bool UpdatePriority(IntPtr reg, ulong address, ulong threadId, int newPriority) => reg != IntPtr.Zero && IsAvailable && _updatePriority(reg, address, threadId, newPriority) == 1;
        public static int WakeWaiters(IntPtr reg, ulong address, int count, Span<ulong> outWoken) { if (reg == IntPtr.Zero || !IsAvailable) return 0; fixed (ulong* pOut = outWoken) return _wakeWaiters(reg, address, count, pOut, (nuint)outWoken.Length); }
        public static int GetWaiterCount(IntPtr reg, ulong address) => (reg != IntPtr.Zero && IsAvailable) ? _getWaiterCount(reg, address) : 0;
        public static int ComputeModifyAddend(IntPtr reg, ulong address, int count) => (reg != IntPtr.Zero && IsAvailable) ? _computeModifyAddend(reg, address, count) : 0;
        public static void Clear(IntPtr reg) { if (reg != IntPtr.Zero && IsAvailable) _clear(reg); }
    }
}
