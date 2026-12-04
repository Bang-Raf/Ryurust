using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Ryujinx.HLE.HOS.Services.SurfaceFlinger
{
    public static unsafe class NativeSurfaceFlingerQueue
    {
        private const string LibraryName = "ryu_surfaceflinger_queue";
        internal const bool DefaultOptimal = true;

        [StructLayout(LayoutKind.Sequential)]
        public struct QueueItemNative
        {
            public int Slot;
            public uint Transform;
            public uint ScalingMode;
            public uint Pad;
            public ulong FrameNumber;
            public long Timestamp;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ParcelHeaderNative
        {
            public uint PayloadSize;
            public uint PayloadOffset;
            public uint ObjectsSize;
            public uint ObjectOffset;
        }

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl]<uint, IntPtr> _create;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> _destroy;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, void> _setMaxBuffers;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, int> _findFreeSlot;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, int> _dequeueSlot;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int, ulong, long, uint, uint, int> _queueBuffer;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, QueueItemNative*, int> _acquireBuffer;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int, int> _releaseBuffer;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int, int> _cancelBuffer;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int, byte, ulong, void> _syncSlotState;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int, void> _freeSlot;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint*, uint*, uint*, uint*, void> _getCounts;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, ParcelHeaderNative*, int> _parseHeader;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, uint*, int*, int> _readI32V2;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, uint*, int, int> _writeI32V2;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, uint, uint, uint> _writeHeader;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => _isAvailable && !RyurustRuntime.BypassNative;

        static NativeSurfaceFlingerQueue()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_surfaceflinger_version");
                    _create = (delegate* unmanaged[Cdecl]<uint, IntPtr>)GetExportPtr(handle, "ryu_sf_queue_create");
                    _destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetExportPtr(handle, "ryu_sf_queue_destroy");
                    _setMaxBuffers = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, void>)GetExportPtr(handle, "ryu_sf_queue_set_max_buffers");
                    _findFreeSlot = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, int>)GetExportPtr(handle, "ryu_sf_queue_find_free_slot");
                    _dequeueSlot = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, int>)GetExportPtr(handle, "ryu_sf_queue_dequeue_slot");
                    _queueBuffer = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int, ulong, long, uint, uint, int>)GetExportPtr(handle, "ryu_sf_queue_queue_buffer");
                    _acquireBuffer = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, QueueItemNative*, int>)GetExportPtr(handle, "ryu_sf_queue_acquire_buffer");
                    _releaseBuffer = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int, int>)GetExportPtr(handle, "ryu_sf_queue_release_buffer");
                    _cancelBuffer = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int, int>)GetExportPtr(handle, "ryu_sf_queue_cancel_buffer");
                    _syncSlotState = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int, byte, ulong, void>)GetExportPtr(handle, "ryu_sf_queue_sync_slot_state");
                    _freeSlot = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, int, void>)GetExportPtr(handle, "ryu_sf_queue_free_slot");
                    _getCounts = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint*, uint*, uint*, uint*, void>)GetExportPtr(handle, "ryu_sf_queue_get_counts");
                    _parseHeader = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, ParcelHeaderNative*, int>)GetExportPtr(handle, "ryu_sf_parcel_parse_header");
                    _readI32V2 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, uint*, int*, int>)GetExportPtr(handle, "ryu_sf_parcel_read_i32_v2");
                    _writeI32V2 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, uint*, int, int>)GetExportPtr(handle, "ryu_sf_parcel_write_i32_v2");
                    _writeHeader = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, uint, uint, uint>)GetExportPtr(handle, "ryu_sf_parcel_write_header");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _create != null
                        && _destroy != null
                        && _setMaxBuffers != null
                        && _findFreeSlot != null
                        && _dequeueSlot != null
                        && _queueBuffer != null
                        && _acquireBuffer != null
                        && _releaseBuffer != null
                        && _cancelBuffer != null
                        && _syncSlotState != null
                        && _freeSlot != null
                        && _getCounts != null
                        && _parseHeader != null
                        && _readI32V2 != null
                        && _writeI32V2 != null
                        && _writeHeader != null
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

        public static IntPtr Create(uint maxBuffers = 64) => IsAvailable ? _create(maxBuffers) : IntPtr.Zero;
        public static void Destroy(IntPtr q) { if (q != IntPtr.Zero && _destroy != null) _destroy(q); }
        public static void SetMaxBuffers(IntPtr q, uint maxBuffers) { if (q != IntPtr.Zero && IsAvailable) _setMaxBuffers(q, maxBuffers); }

        public static int FindFreeSlot(IntPtr q, uint maxBuffers)
        {
            if (q == IntPtr.Zero || !IsAvailable) return -1;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            return _findFreeSlot(q, maxBuffers);
        }

        public static int DequeueSlot(IntPtr q, uint maxBuffers)
        {
            if (q == IntPtr.Zero || !IsAvailable) return -1;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            return _dequeueSlot(q, maxBuffers);
        }

        public static bool QueueBuffer(IntPtr q, int slot, ulong frameNumber, long timestamp, uint transform, uint scalingMode)
        {
            if (q == IntPtr.Zero || !IsAvailable) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            return _queueBuffer(q, slot, frameNumber, timestamp, transform, scalingMode) == 1;
        }

        public static bool AcquireBuffer(IntPtr q, out QueueItemNative item)
        {
            item = default;
            if (q == IntPtr.Zero || !IsAvailable) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (QueueItemNative* pItem = &item)
            {
                return _acquireBuffer(q, pItem) == 1;
            }
        }

        public static bool ReleaseBuffer(IntPtr q, int slot) => q != IntPtr.Zero && IsAvailable && _releaseBuffer(q, slot) == 1;
        public static bool CancelBuffer(IntPtr q, int slot) => q != IntPtr.Zero && IsAvailable && _cancelBuffer(q, slot) == 1;
        public static void SyncSlotState(IntPtr q, int slot, byte state, ulong frameNumber) { if (q != IntPtr.Zero && IsAvailable) _syncSlotState(q, slot, state, frameNumber); }
        public static void FreeSlot(IntPtr q, int slot) { if (q != IntPtr.Zero && IsAvailable) _freeSlot(q, slot); }

        public static void GetCounts(IntPtr q, out uint free, out uint dequeued, out uint queued, out uint acquired)
        {
            free = dequeued = queued = acquired = 0;
            if (q != IntPtr.Zero && IsAvailable)
            {
                fixed (uint* pF = &free)
                fixed (uint* pD = &dequeued)
                fixed (uint* pQ = &queued)
                fixed (uint* pA = &acquired)
                {
                    _getCounts(q, pF, pD, pQ, pA);
                }
            }
        }

        public static bool ParseHeader(ReadOnlySpan<byte> buf, out ParcelHeaderNative header)
        {
            header = default;
            if (!IsAvailable || buf.Length < 16) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pBuf = buf)
            fixed (ParcelHeaderNative* pHdr = &header)
            {
                return _parseHeader(pBuf, (nuint)buf.Length, pHdr) == 1;
            }
        }

        public static bool TryParcelReadInt32(ReadOnlySpan<byte> buf, ref uint payloadPos, out int value)
        {
            value = 0;
            if (!IsAvailable || buf.Length < 16) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            uint pos = payloadPos;
            int v = 0;
            fixed (byte* pBuf = buf)
            {
                if (_readI32V2(pBuf, (nuint)buf.Length, &pos, &v) == 1)
                {
                    payloadPos = pos;
                    value = v;
                    return true;
                }
            }
            return false;
        }

        public static bool TryParcelWriteInt32(Span<byte> buf, ref uint payloadPos, int value)
        {
            if (!IsAvailable || buf.Length < 16) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            uint pos = payloadPos;
            fixed (byte* pBuf = buf)
            {
                if (_writeI32V2(pBuf, (nuint)buf.Length, &pos, value) == 1)
                {
                    payloadPos = pos;
                    return true;
                }
            }
            return false;
        }

        public static uint WriteParcelHeader(Span<byte> buf, uint payloadSize, uint objectsSize)
        {
            if (!IsAvailable || buf.Length < 16) return 0;
            fixed (byte* pBuf = buf) return _writeHeader(pBuf, (nuint)buf.Length, payloadSize, objectsSize);
        }
    }
}
