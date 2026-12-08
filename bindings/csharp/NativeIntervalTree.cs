using System;
using System.Collections.Generic;
using System.Reflection;

namespace Ryujinx.Common.Collections
{
    public sealed unsafe class NativeIntervalTree : IDisposable
    {
        private const string LibraryName = "ryu_interval_tree";
        internal const bool DefaultOptimal = true;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr> _create;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> _destroy;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, void> _clear;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, ulong, void> _insert;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, ulong, int> _remove;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong, ulong*, nuint, nuint> _findOverlaps;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, ulong, ulong*, nuint, nuint> _findByStart;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint> _len;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => RyurustRuntime.IsActive(_isAvailable);

        private IntPtr _handle;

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
            }

            if (_handle == IntPtr.Zero)
            {
                GC.SuppressFinalize(this);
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
                GC.KeepAlive(this);
            }
        }

        public int FindOverlaps(ulong start, ulong end, Span<ulong> destination)
        {
            if (_handle != IntPtr.Zero && IsAvailable)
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
            return 0;
        }

        public int FindByStart(ulong start, Span<ulong> destination)
        {
            if (_handle != IntPtr.Zero && IsAvailable)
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
            return 0;
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero)
            {
                _destroy(_handle);
                _handle = IntPtr.Zero;
                GC.SuppressFinalize(this);
            }
        }

        ~NativeIntervalTree()
        {
            if (_handle != IntPtr.Zero && _destroy != null)
            {
                _destroy(_handle);
                _handle = IntPtr.Zero;
            }
        }
    }
}
