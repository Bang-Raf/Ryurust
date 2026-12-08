using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ryujinx.Common.Collections
{
    public sealed unsafe class NativeIntervalTree : IDisposable
    {
        private const string LibraryName = "ryu_interval_tree";
        internal const bool DefaultOptimal = true;
        private const uint NilIndex = uint.MaxValue;
        private const int MaxAvlHeight = 48;

        [StructLayout(LayoutKind.Sequential, Size = 48)]
        private struct RyuIntervalNode
        {
            public ulong Start;
            public ulong End;
            public ulong Value;
            public ulong MaxEnd;
            public uint Left;
            public uint Right;
            public byte Height;
            private fixed byte _pad[7];
        }

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr> _create;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> _destroy;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, void> _clear;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, ulong, void> _insert;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, ulong, int> _remove;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, ulong*, nuint, nuint> _findOverlaps;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong*, nuint, nuint> _findByStart;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint> _len;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint*, uint*, RyuIntervalNode*> _arenaView;

        private static readonly bool _loaded;
        private static readonly bool _supportsArenaView;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => RyurustRuntime.IsActive(_isAvailable);

        private IntPtr _handle;
        private RyuIntervalNode* _arenaPtr;
        private uint _arenaLen;
        private uint _root = NilIndex;

        public int Count
        {
            get
            {
                if (_handle != IntPtr.Zero && IsAvailable)
                {
                    int len = (int)_len(_handle);
                    GC.KeepAlive(this);
                    return len;
                }
                return 0;
            }
        }

        static NativeIntervalTree()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_interval_tree_version");
                    _create = (delegate* unmanaged[Cdecl]<IntPtr>)GetExportPtr(handle, "ryu_interval_tree_create");
                    _destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetExportPtr(handle, "ryu_interval_tree_destroy");
                    _clear = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, void>)GetExportPtr(handle, "ryu_interval_tree_clear");
                    _insert = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, ulong, void>)GetExportPtr(handle, "ryu_interval_tree_insert");
                    _remove = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, ulong, int>)GetExportPtr(handle, "ryu_interval_tree_remove");
                    _findOverlaps = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, ulong*, nuint, nuint>)GetExportPtr(handle, "ryu_interval_tree_find_overlaps");
                    _findByStart = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong*, nuint, nuint>)GetExportPtr(handle, "ryu_interval_tree_find_by_start");
                    _len = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint>)GetExportPtr(handle, "ryu_interval_tree_len");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    if (version >= 0x00010001 && NativeLibrary.TryGetExport(handle, "ryu_interval_tree_arena_view", out IntPtr arenaPtr))
                    {
                        _arenaView = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint*, uint*, RyuIntervalNode*>)arenaPtr;
                    }

                    _loaded = _version != null
                        && _create != null
                        && _destroy != null
                        && _clear != null
                        && _insert != null
                        && _remove != null
                        && _findOverlaps != null
                        && _findByStart != null
                        && _len != null
                        && version >= 0x00010000;
                    _supportsArenaView = _loaded && _arenaView != null && version >= 0x00010001;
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

        public NativeIntervalTree()
        {
            if (IsAvailable)
            {
                _handle = _create();
                if (_handle != IntPtr.Zero)
                {
                    RefreshArenaView();
                }
            }

            if (_handle == IntPtr.Zero)
            {
                GC.SuppressFinalize(this);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void RefreshArenaView()
        {
            if (_supportsArenaView && _handle != IntPtr.Zero)
            {
                nuint len = 0;
                uint root = NilIndex;
                RyuIntervalNode* ptr = _arenaView(_handle, &len, &root);
                _arenaLen = (uint)Math.Min(len, uint.MaxValue - 1);
                _root = root;
                _arenaPtr = _arenaLen == 0 ? null : ptr;
            }
        }

        public void Insert(ulong start, ulong end, ulong value)
        {
            if (_handle != IntPtr.Zero && IsAvailable)
            {
                if (RyurustRuntime.StatsEnabled)
                {
                    RyurustRuntime.RecordCall(_runtimeId);
                }

                _insert(_handle, start, end, value);
                RefreshArenaView();
                GC.KeepAlive(this);
            }
        }

        public bool Remove(ulong start, ulong end, ulong value)
        {
            if (_handle != IntPtr.Zero && IsAvailable)
            {
                if (RyurustRuntime.StatsEnabled)
                {
                    RyurustRuntime.RecordCall(_runtimeId);
                }

                bool removed = _remove(_handle, start, end, value) == 1;
                if (removed)
                {
                    RefreshArenaView();
                }

                GC.KeepAlive(this);
                return removed;
            }
            return false;
        }

        public void Clear()
        {
            if (_handle != IntPtr.Zero && IsAvailable)
            {
                _clear(_handle);
                _arenaPtr = null;
                _arenaLen = 0;
                _root = NilIndex;
                GC.KeepAlive(this);
            }
        }

        [SkipLocalsInit]
        public int FindOverlaps(ulong start, ulong end, Span<ulong> destination)
        {
            if (_handle == IntPtr.Zero || !IsAvailable)
            {
                return 0;
            }

            if (_supportsArenaView)
            {
                uint root = _root;
                uint arenaLen = _arenaLen;
                RyuIntervalNode* nodes = _arenaPtr;

                if (start >= end || root >= arenaLen || nodes == null || nodes[root].MaxEnd <= start)
                {
                    GC.KeepAlive(this);
                    return 0;
                }

                int count = 0;
                uint* stack = stackalloc uint[MaxAvlHeight];
                int sp = 0;
                uint cur = root;
                int dstLen = destination.Length;

                while (true)
                {
                    while (cur < arenaLen)
                    {
                        RyuIntervalNode* node = nodes + cur;
                        if (node->MaxEnd <= start)
                        {
                            break;
                        }

                        if (node->Start < end)
                        {
                            if (sp >= MaxAvlHeight)
                            {
                                return FindOverlapsNative(start, end, destination);
                            }

                            stack[sp++] = cur;
                        }

                        cur = node->Left;
                    }

                    if (sp == 0)
                    {
                        break;
                    }

                    RyuIntervalNode* popped = nodes + stack[--sp];
                    if (popped->End > start)
                    {
                        if (count < dstLen)
                        {
                            destination[count] = popped->Value;
                        }
                        count++;
                    }

                    cur = popped->Right;
                }

                GC.KeepAlive(this);
                return count;
            }

            return FindOverlapsNative(start, end, destination);
        }

        private int FindOverlapsNative(ulong start, ulong end, Span<ulong> destination)
        {
            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            int found;
            if (destination.IsEmpty)
            {
                found = (int)_findOverlaps(_handle, start, end, null, 0);
            }
            else
            {
                fixed (ulong* pDst = destination)
                {
                    found = (int)_findOverlaps(_handle, start, end, pDst, (nuint)destination.Length);
                }
            }

            GC.KeepAlive(this);
            return found;
        }

        [SkipLocalsInit]
        public int FindByStart(ulong start, Span<ulong> destination)
        {
            if (_handle == IntPtr.Zero || !IsAvailable)
            {
                return 0;
            }

            if (_supportsArenaView)
            {
                uint root = _root;
                uint arenaLen = _arenaLen;
                RyuIntervalNode* nodes = _arenaPtr;

                if (root >= arenaLen || nodes == null)
                {
                    GC.KeepAlive(this);
                    return 0;
                }

                int count = 0;
                uint* stack = stackalloc uint[MaxAvlHeight];
                int sp = 0;
                uint cur = root;
                int dstLen = destination.Length;

                while (cur < arenaLen || sp > 0)
                {
                    while (cur < arenaLen)
                    {
                        RyuIntervalNode* node = nodes + cur;
                        if (node->Start < start)
                        {
                            cur = node->Right;
                        }
                        else if (node->Start > start)
                        {
                            cur = node->Left;
                        }
                        else
                        {
                            if (sp >= MaxAvlHeight)
                            {
                                return FindByStartNative(start, destination);
                            }

                            stack[sp++] = cur;
                            cur = node->Left;
                        }
                    }

                    if (sp == 0)
                    {
                        break;
                    }

                    RyuIntervalNode* matchNode = nodes + stack[--sp];
                    if (count < dstLen)
                    {
                        destination[count] = matchNode->Value;
                    }
                    count++;
                    cur = matchNode->Right;
                }

                GC.KeepAlive(this);
                return count;
            }

            return FindByStartNative(start, destination);
        }

        private int FindByStartNative(ulong start, Span<ulong> destination)
        {
            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            int found;
            if (destination.IsEmpty)
            {
                found = (int)_findByStart(_handle, start, null, 0);
            }
            else
            {
                fixed (ulong* pDst = destination)
                {
                    found = (int)_findByStart(_handle, start, pDst, (nuint)destination.Length);
                }
            }

            GC.KeepAlive(this);
            return found;
        }

        public void Dispose()
        {
            _arenaPtr = null;
            _arenaLen = 0;
            _root = NilIndex;
            if (_handle != IntPtr.Zero)
            {
                _destroy(_handle);
                _handle = IntPtr.Zero;
                GC.SuppressFinalize(this);
            }
        }

        ~NativeIntervalTree()
        {
            _arenaPtr = null;
            _arenaLen = 0;
            _root = NilIndex;
            if (_handle != IntPtr.Zero && _destroy != null)
            {
                _destroy(_handle);
                _handle = IntPtr.Zero;
            }
        }
    }
}
