using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Ryujinx.Graphics.Host1x
{
    public static unsafe class NativeHost1xSyncpoint
    {
        private const string LibraryName = "ryu_host1x_syncpoint";
        internal const bool DefaultOptimal = false;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr> _create;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> _destroy;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, uint, int> _increment;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, uint, uint, uint*, int> _incrementWhenDone;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, uint, int> _signalDone;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, uint*, nuint, int> _drainFlushed;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, uint, uint*, nuint, int> _incrementAndDrain;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, uint, uint*, nuint, int> _signalDoneAndDrain;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, int> _reset;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, int> _pendingCount;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, int> _flushedCount;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => _isAvailable && !RyurustRuntime.BypassNative;

        static NativeHost1xSyncpoint()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_host1x_syncpoint_version");
                    _create = (delegate* unmanaged[Cdecl]<IntPtr>)GetExportPtr(handle, "ryu_syncpt_create");
                    _destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetExportPtr(handle, "ryu_syncpt_destroy");
                    _increment = (delegate* unmanaged[Cdecl]<IntPtr, uint, int>)GetExportPtr(handle, "ryu_syncpt_increment");
                    _incrementWhenDone = (delegate* unmanaged[Cdecl]<IntPtr, uint, uint, uint*, int>)GetExportPtr(handle, "ryu_syncpt_increment_when_done");
                    _signalDone = (delegate* unmanaged[Cdecl]<IntPtr, uint, int>)GetExportPtr(handle, "ryu_syncpt_signal_done");
                    _drainFlushed = (delegate* unmanaged[Cdecl]<IntPtr, uint*, nuint, int>)GetExportPtr(handle, "ryu_syncpt_drain_flushed");
                    _incrementAndDrain = (delegate* unmanaged[Cdecl]<IntPtr, uint, uint*, nuint, int>)GetExportPtr(handle, "ryu_syncpt_increment_and_drain");
                    _signalDoneAndDrain = (delegate* unmanaged[Cdecl]<IntPtr, uint, uint*, nuint, int>)GetExportPtr(handle, "ryu_syncpt_signal_done_and_drain");
                    _reset = (delegate* unmanaged[Cdecl]<IntPtr, int>)GetExportPtr(handle, "ryu_syncpt_reset");
                    _pendingCount = (delegate* unmanaged[Cdecl]<IntPtr, int>)GetExportPtr(handle, "ryu_syncpt_pending_count");
                    _flushedCount = (delegate* unmanaged[Cdecl]<IntPtr, int>)GetExportPtr(handle, "ryu_syncpt_flushed_count");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _create != null
                        && _destroy != null
                        && _increment != null
                        && _incrementWhenDone != null
                        && _signalDone != null
                        && _drainFlushed != null
                        && _incrementAndDrain != null
                        && _signalDoneAndDrain != null
                        && _reset != null
                        && _pendingCount != null
                        && _flushedCount != null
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
        public static void Destroy(IntPtr handle) { if (handle != IntPtr.Zero && _destroy != null) _destroy(handle); }

        public static int IncrementAndDrain(IntPtr handle, uint syncptId, Span<uint> dst)
        {
            if (handle == IntPtr.Zero || !IsAvailable) return -1;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (uint* pDst = dst)
            {
                return _incrementAndDrain(handle, syncptId, pDst, (nuint)dst.Length);
            }
        }

        public static bool TryIncrementWhenDone(IntPtr handle, uint classId, uint syncptId, out uint incrHandle)
        {
            incrHandle = 0;
            if (handle == IntPtr.Zero || !IsAvailable) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            uint h = 0;
            if (_incrementWhenDone(handle, classId, syncptId, &h) == 0)
            {
                incrHandle = h;
                return true;
            }
            return false;
        }

        public static int SignalDoneAndDrain(IntPtr handle, uint incrHandle, Span<uint> dst)
        {
            if (handle == IntPtr.Zero || !IsAvailable) return -1;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (uint* pDst = dst)
            {
                return _signalDoneAndDrain(handle, incrHandle, pDst, (nuint)dst.Length);
            }
        }

        public static int DrainFlushed(IntPtr handle, Span<uint> dst)
        {
            if (handle == IntPtr.Zero || !IsAvailable || dst.IsEmpty) return 0;
            fixed (uint* pDst = dst)
            {
                return _drainFlushed(handle, pDst, (nuint)dst.Length);
            }
        }
    }
}
