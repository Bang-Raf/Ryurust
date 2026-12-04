using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace Ryujinx.HLE.FileSystem
{
    public static unsafe class NativeRomFsIndexer
    {
        private const string LibraryName = "ryu_romfs_indexer";
        internal const bool DefaultOptimal = true;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, IntPtr> _create;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> _destroy;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, byte*, ulong*, ulong*, int> _findFile;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint, byte*, nuint, uint> _hash;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint> _getFileCount;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint> _getDirCount;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => _isAvailable && !RyurustRuntime.BypassNative;

        static NativeRomFsIndexer()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_romfs_indexer_version");
                    _create = (delegate* unmanaged[Cdecl]<byte*, nuint, IntPtr>)GetExportPtr(handle, "ryu_romfs_create");
                    _destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetExportPtr(handle, "ryu_romfs_destroy");
                    _findFile = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, byte*, ulong*, ulong*, int>)GetExportPtr(handle, "ryu_romfs_find_file");
                    _hash = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint, byte*, nuint, uint>)GetExportPtr(handle, "ryu_romfs_hash");
                    _getFileCount = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint>)GetExportPtr(handle, "ryu_romfs_get_file_count");
                    _getDirCount = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, nuint>)GetExportPtr(handle, "ryu_romfs_get_dir_count");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _create != null
                        && _destroy != null
                        && _findFile != null
                        && _hash != null
                        && _getFileCount != null
                        && _getDirCount != null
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

        public static IntPtr Create(ReadOnlySpan<byte> metadata)
        {
            if (!IsAvailable || metadata.Length < 0x50)
            {
                return IntPtr.Zero;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* p = metadata)
            {
                return _create(p, (nuint)metadata.Length);
            }
        }

        public static void Destroy(IntPtr handle)
        {
            if (handle != IntPtr.Zero && _destroy != null)
            {
                _destroy(handle);
            }
        }

        public static bool FindFile(IntPtr handle, string path, out ulong offset, out ulong size)
        {
            offset = 0;
            size = 0;
            if (!IsAvailable || handle == IntPtr.Zero || string.IsNullOrEmpty(path))
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);

            int maxBytes = Encoding.UTF8.GetMaxByteCount(path.Length) + 1;
            byte[] rented = null;
            Span<byte> utf8 = maxBytes <= 1024 ? stackalloc byte[1024] : (rented = new byte[maxBytes]);
            int len = Encoding.UTF8.GetBytes(path, utf8);
            utf8[len] = 0;

            fixed (byte* pPath = utf8)
            fixed (ulong* pOff = &offset)
            fixed (ulong* pSz = &size)
            {
                return _findFile(handle, pPath, pOff, pSz) == 1;
            }
        }

        public static uint Hash(uint parent, ReadOnlySpan<byte> name)
        {
            if (IsAvailable && !name.IsEmpty)
            {
                if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
                fixed (byte* p = name)
                {
                    return _hash(parent, p, (nuint)name.Length);
                }
            }

            uint h = parent ^ 12345678u;
            for (int i = 0; i < name.Length; i++)
            {
                h = ((h >> 5) | (h << 27)) ^ name[i];
            }
            return h;
        }

        public static int GetFileCount(IntPtr handle) => IsAvailable && handle != IntPtr.Zero ? (int)_getFileCount(handle) : 0;
        public static int GetDirCount(IntPtr handle) => IsAvailable && handle != IntPtr.Zero ? (int)_getDirCount(handle) : 0;
    }
}
