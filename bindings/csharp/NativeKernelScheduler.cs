using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Ryujinx.HLE.HOS.Kernel.Threading
{
    public static unsafe class NativeKernelScheduler
    {
        private const string LibraryName = "ryu_kernel_scheduler";
        internal const bool DefaultOptimal = false;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr> _create;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> _destroy;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, void> _reset;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong, void> _schedule;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong, void> _schedulePrepend;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong, void> _unschedule;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong, ulong> _reschedule;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong, void> _suggest;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong, void> _unsuggest;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, int, int, ulong, void> _transferToCore;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, ulong> _firstScheduled;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, ulong> _firstSuggested;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong> _elementAtScheduled;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong> _dynamicPrioFirst;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, int> _hasScheduled;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, int> _hasSuggested;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, ulong> _getScheduledMask;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, ulong> _getSuggestedMask;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, ulong*, uint, uint> _exportScheduled;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, ulong*, uint, uint> _exportSuggested;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => RyurustRuntime.IsActive(_isAvailable);

        static NativeKernelScheduler()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_scheduler_version");
                    _create = (delegate* unmanaged[Cdecl]<IntPtr>)GetExportPtr(handle, "ryu_scheduler_create");
                    _destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetExportPtr(handle, "ryu_scheduler_destroy");
                    _reset = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, void>)GetExportPtr(handle, "ryu_scheduler_reset");
                    _schedule = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong, void>)GetExportPtr(handle, "ryu_scheduler_schedule");
                    _schedulePrepend = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong, void>)GetExportPtr(handle, "ryu_scheduler_schedule_prepend");
                    _unschedule = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong, void>)GetExportPtr(handle, "ryu_scheduler_unschedule");
                    _reschedule = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong, ulong>)GetExportPtr(handle, "ryu_scheduler_reschedule");
                    _suggest = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong, void>)GetExportPtr(handle, "ryu_scheduler_suggest");
                    _unsuggest = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong, void>)GetExportPtr(handle, "ryu_scheduler_unsuggest");
                    _transferToCore = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, int, int, ulong, void>)GetExportPtr(handle, "ryu_scheduler_transfer_to_core");
                    _firstScheduled = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, ulong>)GetExportPtr(handle, "ryu_scheduler_first_scheduled");
                    _firstSuggested = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, ulong>)GetExportPtr(handle, "ryu_scheduler_first_suggested");
                    _elementAtScheduled = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong>)GetExportPtr(handle, "ryu_scheduler_element_at_scheduled");
                    _dynamicPrioFirst = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong>)GetExportPtr(handle, "ryu_scheduler_dynamic_prio_first");
                    _hasScheduled = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, int>)GetExportPtr(handle, "ryu_scheduler_has_scheduled");
                    _hasSuggested = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, int>)GetExportPtr(handle, "ryu_scheduler_has_suggested");
                    _getScheduledMask = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, ulong>)GetExportPtr(handle, "ryu_scheduler_get_scheduled_mask");
                    _getSuggestedMask = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, ulong>)GetExportPtr(handle, "ryu_scheduler_get_suggested_mask");
                    _exportScheduled = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, ulong*, uint, uint>)GetExportPtr(handle, "ryu_scheduler_export_scheduled");
                    _exportSuggested = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, ulong*, uint, uint>)GetExportPtr(handle, "ryu_scheduler_export_suggested");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _create != null
                        && _destroy != null
                        && _reset != null
                        && _schedule != null
                        && _schedulePrepend != null
                        && _unschedule != null
                        && _reschedule != null
                        && _suggest != null
                        && _unsuggest != null
                        && _transferToCore != null
                        && _firstScheduled != null
                        && _firstSuggested != null
                        && _elementAtScheduled != null
                        && _dynamicPrioFirst != null
                        && _hasScheduled != null
                        && _hasSuggested != null
                        && _getScheduledMask != null
                        && _getSuggestedMask != null
                        && _exportScheduled != null
                        && _exportSuggested != null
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

        public static void Destroy(IntPtr state)
        {
            if (state != IntPtr.Zero && _destroy != null)
            {
                _destroy(state);
            }
        }

        public static void Reset(IntPtr state)
        {
            if (state != IntPtr.Zero && IsAvailable)
            {
                _reset(state);
            }
        }

        public static void Schedule(IntPtr state, int prio, int core, ulong threadId)
        {
            if (state == IntPtr.Zero || !IsAvailable) return;
            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            _schedule(state, (uint)prio, (uint)core, threadId);
        }

        public static void SchedulePrepend(IntPtr state, int prio, int core, ulong threadId)
        {
            if (state == IntPtr.Zero || !IsAvailable) return;
            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            _schedulePrepend(state, (uint)prio, (uint)core, threadId);
        }

        public static void Unschedule(IntPtr state, int prio, int core, ulong threadId) { if (state != IntPtr.Zero && IsAvailable) _unschedule(state, (uint)prio, (uint)core, threadId); }
        public static ulong Reschedule(IntPtr state, int prio, int core, ulong threadId) => (state != IntPtr.Zero && IsAvailable) ? _reschedule(state, (uint)prio, (uint)core, threadId) : 0;
        public static void Suggest(IntPtr state, int prio, int core, ulong threadId) { if (state != IntPtr.Zero && IsAvailable) _suggest(state, (uint)prio, (uint)core, threadId); }
        public static void Unsuggest(IntPtr state, int prio, int core, ulong threadId) { if (state != IntPtr.Zero && IsAvailable) _unsuggest(state, (uint)prio, (uint)core, threadId); }
        public static void TransferToCore(IntPtr state, int prio, int srcCore, int dstCore, ulong threadId) { if (state != IntPtr.Zero && IsAvailable) _transferToCore(state, (uint)prio, srcCore, dstCore, threadId); }
        public static ulong FirstScheduled(IntPtr state, int core) => (state != IntPtr.Zero && IsAvailable) ? _firstScheduled(state, (uint)core) : 0;
        public static ulong FirstSuggested(IntPtr state, int core) => (state != IntPtr.Zero && IsAvailable) ? _firstSuggested(state, (uint)core) : 0;
        public static ulong ElementAtScheduled(IntPtr state, int core, int index) => (state != IntPtr.Zero && IsAvailable) ? _elementAtScheduled(state, (uint)core, (uint)index) : 0;
        public static ulong DynamicPrioFirst(IntPtr state, int core, int prio) => (state != IntPtr.Zero && IsAvailable) ? _dynamicPrioFirst(state, (uint)core, (uint)prio) : 0;
        public static bool HasScheduled(IntPtr state, int core) => state != IntPtr.Zero && IsAvailable && _hasScheduled(state, (uint)core) != 0;
        public static bool HasSuggested(IntPtr state, int core) => state != IntPtr.Zero && IsAvailable && _hasSuggested(state, (uint)core) != 0;
        public static ulong GetScheduledMask(IntPtr state, int core) => (state != IntPtr.Zero && IsAvailable) ? _getScheduledMask(state, (uint)core) : 0;
        public static ulong GetSuggestedMask(IntPtr state, int core) => (state != IntPtr.Zero && IsAvailable) ? _getSuggestedMask(state, (uint)core) : 0;

        public static int ExportScheduled(IntPtr state, int core, Span<ulong> outBuf)
        {
            if (outBuf.IsEmpty || state == IntPtr.Zero || !IsAvailable)
            {
                return 0;
            }

            fixed (ulong* p = outBuf)
            {
                return (int)_exportScheduled(state, (uint)core, p, (uint)outBuf.Length);
            }
        }

        public static int ExportSuggested(IntPtr state, int core, Span<ulong> outBuf)
        {
            if (outBuf.IsEmpty || state == IntPtr.Zero || !IsAvailable)
            {
                return 0;
            }

            fixed (ulong* p = outBuf)
            {
                return (int)_exportSuggested(state, (uint)core, p, (uint)outBuf.Length);
            }
        }
    }
}
