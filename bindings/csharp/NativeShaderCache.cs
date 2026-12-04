using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Ryujinx.Graphics.Gpu.Shader.DiskCache
{
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeTocHeader
    {
        public uint Magic;
        public uint FormatVersion;
        public uint CodeGenVersion;
        public uint Padding;
        public ulong Timestamp;
        public ulong Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeOffsetAndSize
    {
        public ulong Offset;
        public uint UncompressedSize;
        public uint CompressedSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeTocGuestHeader
    {
        public uint Magic;
        public uint Version;
        public uint Padding;
        public uint ModificationsCount;
        public ulong Reserved;
        public ulong Reserved2;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeTocGuestEntry
    {
        public uint Offset;
        public uint CodeSize;
        public uint Cb1DataSize;
        public uint Hash;
    }

    public static unsafe class NativeShaderCache
    {
        private const string LibraryName = "ryu_shader_cache";
        internal const bool DefaultOptimal = true;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, uint, NativeTocHeader*, int> _validateToc;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, NativeOffsetAndSize*, nuint, int> _parseEntries;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, ulong*, nuint, int> _parseSharedToc;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, NativeTocGuestHeader*, int> _validateGuestToc;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, NativeTocGuestEntry*, nuint, int> _parseGuestToc;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint*, int> _decompressLz4;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, uint> _crc32;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => _isAvailable && !RyurustRuntime.BypassNative;

        static NativeShaderCache()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_shader_cache_version");
                    _validateToc = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, uint, NativeTocHeader*, int>)GetExportPtr(handle, "ryu_shader_cache_validate_toc");
                    _parseEntries = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, NativeOffsetAndSize*, nuint, int>)GetExportPtr(handle, "ryu_shader_cache_parse_entries");
                    _parseSharedToc = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, ulong*, nuint, int>)GetExportPtr(handle, "ryu_shader_cache_parse_shared_toc");
                    _validateGuestToc = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, NativeTocGuestHeader*, int>)GetExportPtr(handle, "ryu_shader_cache_validate_guest_toc");
                    _parseGuestToc = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, NativeTocGuestEntry*, nuint, int>)GetExportPtr(handle, "ryu_shader_cache_parse_guest_toc");
                    _decompressLz4 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint*, int>)GetExportPtr(handle, "ryu_shader_cache_decompress_lz4");
                    _crc32 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, uint>)GetExportPtr(handle, "ryu_shader_cache_crc32");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _validateToc != null
                        && _parseEntries != null
                        && _parseSharedToc != null
                        && _validateGuestToc != null
                        && _parseGuestToc != null
                        && _decompressLz4 != null
                        && _crc32 != null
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

        public static bool TryValidateToc(ReadOnlySpan<byte> data, uint expectedMagic, out NativeTocHeader header)
        {
            header = default;
            if (!IsAvailable || data.Length < 32)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pData = data)
            fixed (NativeTocHeader* pHdr = &header)
            {
                return _validateToc(pData, (nuint)data.Length, expectedMagic, pHdr) == 0;
            }
        }

        public static bool TryParseEntries(ReadOnlySpan<byte> data, Span<NativeOffsetAndSize> destination, out int count)
        {
            count = 0;
            if (!IsAvailable || data.Length < 32 || destination.IsEmpty)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pData = data)
            fixed (NativeOffsetAndSize* pDst = destination)
            {
                int res = _parseEntries(pData, (nuint)data.Length, pDst, (nuint)destination.Length);
                if (res >= 0)
                {
                    count = res;
                    return true;
                }
            }
            return false;
        }

        public static bool TryParseSharedToc(ReadOnlySpan<byte> data, Span<ulong> offsets, out int count)
        {
            count = 0;
            if (!IsAvailable || data.Length < 32 || offsets.IsEmpty)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pData = data)
            fixed (ulong* pDst = offsets)
            {
                int res = _parseSharedToc(pData, (nuint)data.Length, pDst, (nuint)offsets.Length);
                if (res >= 0)
                {
                    count = res;
                    return true;
                }
            }
            return false;
        }

        public static bool TryValidateGuestToc(ReadOnlySpan<byte> data, out NativeTocGuestHeader header)
        {
            header = default;
            if (!IsAvailable || data.Length < 32)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pData = data)
            fixed (NativeTocGuestHeader* pHdr = &header)
            {
                return _validateGuestToc(pData, (nuint)data.Length, pHdr) == 0;
            }
        }

        public static bool TryParseGuestToc(ReadOnlySpan<byte> data, Span<NativeTocGuestEntry> entries, out int count)
        {
            count = 0;
            if (!IsAvailable || data.Length < 32 || entries.IsEmpty)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pData = data)
            fixed (NativeTocGuestEntry* pDst = entries)
            {
                int res = _parseGuestToc(pData, (nuint)data.Length, pDst, (nuint)entries.Length);
                if (res >= 0)
                {
                    count = res;
                    return true;
                }
            }
            return false;
        }

        public static bool TryDecompressLz4(ReadOnlySpan<byte> src, Span<byte> dst, out int uncompressedLength)
        {
            uncompressedLength = 0;
            if (!IsAvailable || src.IsEmpty || dst.IsEmpty)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            nuint outLen = 0;
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                if (_decompressLz4(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, &outLen) == 0)
                {
                    uncompressedLength = (int)outLen;
                    return true;
                }
            }
            return false;
        }

        public static uint ComputeCrc32(ReadOnlySpan<byte> data)
        {
            if (!IsAvailable || data.IsEmpty)
            {
                return 0;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pData = data)
            {
                return _crc32(pData, (nuint)data.Length);
            }
        }
    }
}
