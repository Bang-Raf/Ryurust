using System;
using System.Buffers;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Ryujinx.Common
{
    public static unsafe class NativeStorageFs
    {
        private const string LibraryName = "ryu_storage_fs";
        internal const bool DefaultOptimal = true;

        [StructLayout(LayoutKind.Sequential)]
        public struct NsoHeaderInfo
        {
            public uint TextMemOffset;
            public uint RoMemOffset;
            public uint DataMemOffset;
            public uint TextSize;
            public uint RoSize;
            public uint DataSize;
            public uint BssSize;
            public uint RequiredRawBytes;
            public fixed byte BuildId[32];

            public readonly void CopyBuildIdTo(Span<byte> dst)
            {
                if (dst.Length >= 32)
                {
                    fixed (byte* p = BuildId)
                    {
                        new ReadOnlySpan<byte>(p, 32).CopyTo(dst);
                    }
                }
            }
        }

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, byte*, nuint, byte*, byte*, int> _decryptStream;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, byte*, nuint, byte*, byte*, ulong, int> _decryptCtrOffset;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, byte*, ulong, int> _decryptCtrInplace;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint*, int> _lz4Decompress;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint*, int> _lz4Compress;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint*, int> _zstdDecompress;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, int, nuint*, int> _zstdCompress;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, nuint*, int> _deflateDecompress;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, uint*, uint*, int> _pfs0Verify;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, ulong*, ulong*, int> _pfs0Find;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, uint, ulong*, ulong*, byte*, nuint, nuint*, int> _pfs0GetEntry;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, NsoHeaderInfo*, int> _nsoParseHeader;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, NsoHeaderInfo*, int> _nsoLoad;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte, byte*, nuint, nuint*, int> _nsoScanRoInfo;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => _isAvailable && !RyurustRuntime.BypassNative;

        static NativeStorageFs()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_storage_fs_version");
                    _decryptStream = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, byte*, nuint, byte*, byte*, int>)GetExportPtr(handle, "ryu_storage_nca_decrypt_stream");
                    _decryptCtrOffset = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, byte*, nuint, byte*, byte*, ulong, int>)GetExportPtr(handle, "ryu_storage_nca_decrypt_ctr_offset");
                    _decryptCtrInplace = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, byte*, ulong, int>)GetExportPtr(handle, "ryu_storage_nca_decrypt_ctr_inplace");
                    _lz4Decompress = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint*, int>)GetExportPtr(handle, "ryu_storage_lz4_decompress_block");
                    _lz4Compress = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint*, int>)GetExportPtr(handle, "ryu_storage_lz4_compress_block");
                    _zstdDecompress = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint*, int>)GetExportPtr(handle, "ryu_storage_zstd_decompress_block");
                    _zstdCompress = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, int, nuint*, int>)GetExportPtr(handle, "ryu_storage_zstd_compress_block");
                    _deflateDecompress = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, nuint*, int>)GetExportPtr(handle, "ryu_storage_deflate_decompress_block");
                    _pfs0Verify = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, uint*, uint*, int>)GetExportPtr(handle, "ryu_storage_pfs0_verify_header");
                    _pfs0Find = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, ulong*, ulong*, int>)GetExportPtr(handle, "ryu_storage_pfs0_find_file");
                    _pfs0GetEntry = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, uint, ulong*, ulong*, byte*, nuint, nuint*, int>)GetExportPtr(handle, "ryu_storage_pfs0_get_entry");
                    _nsoParseHeader = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, NsoHeaderInfo*, int>)GetExportPtr(handle, "ryu_storage_nso_parse_header");
                    _nsoLoad = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, NsoHeaderInfo*, int>)GetExportPtr(handle, "ryu_storage_nso_load");
                    _nsoScanRoInfo = (delegate* unmanaged[Cdecl]<byte*, nuint, byte, byte*, nuint, nuint*, int>)GetExportPtr(handle, "ryu_storage_nso_scan_ro_info");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _decryptStream != null
                        && _decryptCtrOffset != null
                        && _decryptCtrInplace != null
                        && _lz4Decompress != null
                        && _lz4Compress != null
                        && _zstdDecompress != null
                        && _zstdCompress != null
                        && _deflateDecompress != null
                        && _pfs0Verify != null
                        && _pfs0Find != null
                        && _pfs0GetEntry != null
                        && _nsoParseHeader != null
                        && _nsoLoad != null
                        && _nsoScanRoInfo != null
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

        public static bool TryDecryptCtrOffset(ReadOnlySpan<byte> src, Span<byte> dst, ReadOnlySpan<byte> key, ReadOnlySpan<byte> baseCounter, ulong offsetBytes)
        {
            if (!IsAvailable || key.Length < 16 || baseCounter.Length < 16 || src.Length != dst.Length) return false;
            if (src.IsEmpty) return true;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            fixed (byte* pKey = key)
            fixed (byte* pCtr = baseCounter)
            {
                return _decryptCtrOffset(pSrc, pDst, (nuint)src.Length, pKey, pCtr, offsetBytes) == 0;
            }
        }

        public static bool TryDecryptCtrInPlace(Span<byte> buf, ReadOnlySpan<byte> key, ReadOnlySpan<byte> baseCounter, ulong offsetBytes)
        {
            if (!IsAvailable || key.Length < 16 || baseCounter.Length < 16) return false;
            if (buf.IsEmpty) return true;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pBuf = buf)
            fixed (byte* pKey = key)
            fixed (byte* pCtr = baseCounter)
            {
                return _decryptCtrInplace(pBuf, (nuint)buf.Length, pKey, pCtr, offsetBytes) == 0;
            }
        }

        public static bool TryDecompressLz4(ReadOnlySpan<byte> src, Span<byte> dst, out int decompressedBytes)
        {
            decompressedBytes = 0;
            if (!IsAvailable || src.IsEmpty || dst.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            nuint outBytes = 0;
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                if (_lz4Decompress(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, &outBytes) == 0)
                {
                    decompressedBytes = (int)outBytes;
                    return true;
                }
            }
            return false;
        }

        public static bool TryCompressLz4(ReadOnlySpan<byte> src, Span<byte> dst, out int compressedBytes)
        {
            compressedBytes = 0;
            if (!IsAvailable || src.IsEmpty || dst.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            nuint outBytes = 0;
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                if (_lz4Compress(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, &outBytes) == 0)
                {
                    compressedBytes = (int)outBytes;
                    return true;
                }
            }
            return false;
        }

        public static bool TryDecompressZstd(ReadOnlySpan<byte> src, Span<byte> dst, out int decompressedBytes)
        {
            decompressedBytes = 0;
            if (!IsAvailable || src.IsEmpty || dst.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            nuint outBytes = 0;
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                if (_zstdDecompress(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, &outBytes) == 0)
                {
                    decompressedBytes = (int)outBytes;
                    return true;
                }
            }
            return false;
        }

        public static bool TryCompressZstd(ReadOnlySpan<byte> src, Span<byte> dst, int level, out int compressedBytes)
        {
            compressedBytes = 0;
            if (!IsAvailable || src.IsEmpty || dst.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            nuint outBytes = 0;
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                if (_zstdCompress(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, level, &outBytes) == 0)
                {
                    compressedBytes = (int)outBytes;
                    return true;
                }
            }
            return false;
        }

        public static bool TryDecompressDeflate(ReadOnlySpan<byte> src, Span<byte> dst, out nuint decompressedBytes)
        {
            decompressedBytes = 0;
            if (!IsAvailable) return false;
            if (src.IsEmpty) return true;
            if (dst.IsEmpty)
            {
                if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordFallback(_runtimeId);
                return false;
            }
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            nuint outBytes = 0;
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                if (_deflateDecompress(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, &outBytes) == 0)
                {
                    decompressedBytes = outBytes;
                    return true;
                }
            }
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordFallback(_runtimeId);
            return false;
        }

        public static bool TryPfs0FindFile(ReadOnlySpan<byte> header, ReadOnlySpan<byte> fileNameUtf8, out ulong offset, out ulong size)
        {
            offset = 0;
            size = 0;
            if (!IsAvailable || header.Length < 16 || fileNameUtf8.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            ulong off = 0, sz = 0;
            fixed (byte* pHdr = header)
            fixed (byte* pName = fileNameUtf8)
            {
                if (_pfs0Find(pHdr, (nuint)header.Length, pName, (nuint)fileNameUtf8.Length, &off, &sz) == 0)
                {
                    offset = off;
                    size = sz;
                    return true;
                }
            }
            return false;
        }

        public static bool TryPfs0VerifyHeader(ReadOnlySpan<byte> header, out uint numFiles, out uint stringTableSize)
        {
            numFiles = 0;
            stringTableSize = 0;
            if (!IsAvailable || header.Length < 16) return false;
            uint nf = 0, st = 0;
            fixed (byte* pHdr = header)
            {
                if (_pfs0Verify(pHdr, (nuint)header.Length, &nf, &st) == 0)
                {
                    numFiles = nf;
                    stringTableSize = st;
                    return true;
                }
            }
            return false;
        }

        public static bool TryNsoParseHeader(ReadOnlySpan<byte> header, out NsoHeaderInfo info)
        {
            info = default;
            if (!IsAvailable || header.Length < 0x100) return false;
            fixed (byte* pHdr = header)
            fixed (NsoHeaderInfo* pInfo = &info)
            {
                return _nsoParseHeader(pHdr, (nuint)header.Length, pInfo) == 0;
            }
        }

        public static bool TryNsoLoad(ReadOnlySpan<byte> rawNso, Span<byte> dstProgram, out NsoHeaderInfo info)
        {
            info = default;
            if (!IsAvailable || rawNso.Length < 0x100 || dstProgram.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pRaw = rawNso)
            fixed (byte* pDst = dstProgram)
            fixed (NsoHeaderInfo* pInfo = &info)
            {
                if (_nsoLoad(pRaw, (nuint)rawNso.Length, pDst, (nuint)dstProgram.Length, pInfo) == 0)
                {
                    return true;
                }
            }
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordFallback(_runtimeId);
            return false;
        }

        public static bool TryNsoScanRoInfo(ReadOnlySpan<byte> ro, out string formattedInfo)
        {
            formattedInfo = null;
            if (!IsAvailable) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            byte useCrlf = Environment.NewLine == "\r\n" ? (byte)1 : (byte)0;

            byte[] buf = ArrayPool<byte>.Shared.Rent(8192);
            try
            {
                nuint outLen = 0;
                int rc;
                fixed (byte* pRo = ro)
                fixed (byte* pBuf = buf)
                {
                    rc = _nsoScanRoInfo(pRo, (nuint)ro.Length, useCrlf, pBuf, (nuint)buf.Length, &outLen);
                }

                if (rc == -2 && outLen > 0 && outLen <= (nuint)(1024 * 1024))
                {
                    int needed = (int)outLen;
                    ArrayPool<byte>.Shared.Return(buf);
                    buf = ArrayPool<byte>.Shared.Rent(needed);
                    fixed (byte* pRo = ro)
                    fixed (byte* pBuf = buf)
                    {
                        rc = _nsoScanRoInfo(pRo, (nuint)ro.Length, useCrlf, pBuf, (nuint)buf.Length, &outLen);
                    }
                }

                if (rc == 0)
                {
                    formattedInfo = Encoding.UTF8.GetString(buf, 0, (int)outLen);
                    return true;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordFallback(_runtimeId);
            return false;
        }
    }
}
