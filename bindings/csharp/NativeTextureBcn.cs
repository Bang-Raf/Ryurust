using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Ryujinx.Graphics.Texture
{
    public static unsafe class NativeTextureBcn
    {
        private const string LibraryName = "ryu_texture_bcn";
        internal const bool DefaultOptimal = true;

        public const int ParallelMinBlocks = 256;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, int> _bc1;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, int> _bc2;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, int> _bc3;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, int, int> _bc4;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, int, int> _bc5;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, int, int> _bc6h;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, int> _bc7;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, nuint, int, int> _bc4Stride;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, nuint, int, int> _bc5Stride;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, nuint, nuint, int> _bc1Parallel;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, nuint, nuint, int> _bc2Parallel;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, nuint, nuint, int> _bc3Parallel;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, nuint, nuint, int, int> _bc6hParallel;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, int, int> _bc6hCompat;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, nuint, nuint, int> _bc7Parallel;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, int, int, int, int, int, int> _etc2Rgb;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, int, int, int, int, int, int> _etc2Pta;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, int, int, int, int, int, int> _etc2Rgba;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, int, int, int, int, int, int> _encodeBc7;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, RyuBcnSurfaceDesc*, int> _decodeSurface;

        [StructLayout(LayoutKind.Sequential)]
        private struct RyuBcnSurfaceDesc
        {
            public int Kind;
            public int Width;
            public int Height;
            public int Depth;
            public int Levels;
            public int Layers;
            public int WidthAlign;
            public int Signed;
        }

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => _isAvailable && !RyurustRuntime.BypassNative;

        static NativeTextureBcn()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_texture_bcn_version");
                    _bc1 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, int>)GetExportPtr(handle, "ryu_texture_decode_bc1");
                    _bc2 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, int>)GetExportPtr(handle, "ryu_texture_decode_bc2");
                    _bc3 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, int>)GetExportPtr(handle, "ryu_texture_decode_bc3");
                    _bc4 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, int, int>)GetExportPtr(handle, "ryu_texture_decode_bc4");
                    _bc5 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, int, int>)GetExportPtr(handle, "ryu_texture_decode_bc5");
                    _bc6h = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, int, int>)GetExportPtr(handle, "ryu_texture_decode_bc6h");
                    _bc7 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, int>)GetExportPtr(handle, "ryu_texture_decode_bc7");
                    _bc4Stride = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, nuint, int, int>)GetExportPtr(handle, "ryu_texture_decode_bc4_stride");
                    _bc5Stride = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, nuint, int, int>)GetExportPtr(handle, "ryu_texture_decode_bc5_stride");
                    _bc1Parallel = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, nuint, nuint, int>)GetExportPtr(handle, "ryu_texture_decode_bc1_parallel");
                    _bc2Parallel = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, nuint, nuint, int>)GetExportPtr(handle, "ryu_texture_decode_bc2_parallel");
                    _bc3Parallel = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, nuint, nuint, int>)GetExportPtr(handle, "ryu_texture_decode_bc3_parallel");
                    _bc6hParallel = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, nuint, nuint, int, int>)GetExportPtr(handle, "ryu_texture_decode_bc6h_parallel");
                    _bc6hCompat = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, int, int>)GetExportPtr(handle, "ryu_texture_decode_bc6h_compat");
                    _bc7Parallel = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, nuint, nuint, int>)GetExportPtr(handle, "ryu_texture_decode_bc7_parallel");
                    _etc2Rgb = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, int, int, int, int, int, int>)GetExportPtr(handle, "ryu_bcn_decode_etc2_rgb");
                    _etc2Pta = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, int, int, int, int, int, int>)GetExportPtr(handle, "ryu_bcn_decode_etc2_pta");
                    _etc2Rgba = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, int, int, int, int, int, int>)GetExportPtr(handle, "ryu_bcn_decode_etc2_rgba");
                    _encodeBc7 = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, int, int, int, int, int, int>)GetExportPtr(handle, "ryu_bcn_encode_bc7");
                    _decodeSurface = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, RyuBcnSurfaceDesc*, int>)GetExportPtr(handle, "ryu_bcn_decode_surface");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _bc1 != null
                        && _bc2 != null
                        && _bc3 != null
                        && _bc4 != null
                        && _bc5 != null
                        && _bc6h != null
                        && _bc7 != null
                        && _bc4Stride != null
                        && _bc5Stride != null
                        && _bc1Parallel != null
                        && _bc2Parallel != null
                        && _bc3Parallel != null
                        && _bc6hParallel != null
                        && _bc6hCompat != null
                        && _bc7Parallel != null
                        && _etc2Rgb != null
                        && _etc2Pta != null
                        && _etc2Rgba != null
                        && _encodeBc7 != null
                        && _decodeSurface != null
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

        private static int BlockCount(int width, int height) => ((width + 3) >> 2) * ((height + 3) >> 2);

        public static bool TryDecodeBc1(ReadOnlySpan<byte> src, Span<byte> dst, int width, int height)
        {
            if (!IsAvailable || width <= 0 || height <= 0 || src.IsEmpty || dst.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                return (BlockCount(width, height) >= ParallelMinBlocks
                    ? _bc1Parallel(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, (nuint)width, (nuint)height)
                    : _bc1(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, (nuint)width, (nuint)height)) == 0;
            }
        }

        public static bool TryDecodeBc2(ReadOnlySpan<byte> src, Span<byte> dst, int width, int height)
        {
            if (!IsAvailable || width <= 0 || height <= 0 || src.IsEmpty || dst.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                return (BlockCount(width, height) >= ParallelMinBlocks
                    ? _bc2Parallel(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, (nuint)width, (nuint)height)
                    : _bc2(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, (nuint)width, (nuint)height)) == 0;
            }
        }

        public static bool TryDecodeBc3(ReadOnlySpan<byte> src, Span<byte> dst, int width, int height)
        {
            if (!IsAvailable || width <= 0 || height <= 0 || src.IsEmpty || dst.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                return (BlockCount(width, height) >= ParallelMinBlocks
                    ? _bc3Parallel(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, (nuint)width, (nuint)height)
                    : _bc3(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, (nuint)width, (nuint)height)) == 0;
            }
        }

        public static bool TryDecodeBc4Stride(ReadOnlySpan<byte> src, Span<byte> dst, int width, int height, int stride, bool signed)
        {
            if (!IsAvailable || width <= 0 || height <= 0 || stride < width || src.IsEmpty || dst.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                return _bc4Stride(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, (nuint)width, (nuint)height, (nuint)stride, signed ? 1 : 0) == 0;
            }
        }

        public static bool TryDecodeBc5Stride(ReadOnlySpan<byte> src, Span<byte> dst, int width, int height, int stridePixels, bool signed)
        {
            if (!IsAvailable || width <= 0 || height <= 0 || stridePixels < width || src.IsEmpty || dst.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                return _bc5Stride(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, (nuint)width, (nuint)height, (nuint)stridePixels, signed ? 1 : 0) == 0;
            }
        }

        public static bool TryDecodeBc6hCompat(ReadOnlySpan<byte> src, Span<byte> dst, int width, int height, bool signed)
        {
            if (!IsAvailable || width <= 0 || height <= 0 || src.IsEmpty || dst.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                return _bc6hCompat(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, (nuint)width, (nuint)height, signed ? 1 : 0) == 0;
            }
        }

        public static bool TryDecodeBc7(ReadOnlySpan<byte> src, Span<byte> dst, int width, int height)
        {
            if (!IsAvailable || width <= 0 || height <= 0 || src.IsEmpty || dst.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                return (BlockCount(width, height) >= ParallelMinBlocks
                    ? _bc7Parallel(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, (nuint)width, (nuint)height)
                    : _bc7(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, (nuint)width, (nuint)height)) == 0;
            }
        }

        public static bool TryDecodeEtc2Rgb(ReadOnlySpan<byte> src, Span<byte> dst, int width, int height, int depth, int levels, int layers)
        {
            if (!IsAvailable || width <= 0 || height <= 0 || depth <= 0 || levels <= 0 || layers <= 0 || src.IsEmpty || dst.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                return _etc2Rgb(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, width, height, depth, levels, layers) == 0;
            }
        }

        public static bool TryDecodeEtc2Pta(ReadOnlySpan<byte> src, Span<byte> dst, int width, int height, int depth, int levels, int layers)
        {
            if (!IsAvailable || width <= 0 || height <= 0 || depth <= 0 || levels <= 0 || layers <= 0 || src.IsEmpty || dst.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                return _etc2Pta(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, width, height, depth, levels, layers) == 0;
            }
        }

        public static bool TryDecodeEtc2Rgba(ReadOnlySpan<byte> src, Span<byte> dst, int width, int height, int depth, int levels, int layers)
        {
            if (!IsAvailable || width <= 0 || height <= 0 || depth <= 0 || levels <= 0 || layers <= 0 || src.IsEmpty || dst.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                return _etc2Rgba(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, width, height, depth, levels, layers) == 0;
            }
        }

        public static bool TryEncodeBc7(ReadOnlySpan<byte> src, Span<byte> dst, int width, int height, int depth, int levels, int layers)
        {
            if (!IsAvailable || width <= 0 || height <= 0 || depth <= 0 || levels <= 0 || layers <= 0 || src.IsEmpty || dst.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                return _encodeBc7(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, width, height, depth, levels, layers) == 0;
            }
        }

        public static bool TryDecodeSurface(
            int kind,
            ReadOnlySpan<byte> src,
            Span<byte> dst,
            int width,
            int height,
            int depth,
            int levels,
            int layers,
            int widthAlign,
            bool signed)
        {
            if (!IsAvailable || width <= 0 || height <= 0 || depth <= 0 || levels <= 0 || layers <= 0 || src.IsEmpty || dst.IsEmpty)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            RyuBcnSurfaceDesc desc = new()
            {
                Kind = kind,
                Width = width,
                Height = height,
                Depth = depth,
                Levels = levels,
                Layers = layers,
                WidthAlign = widthAlign,
                Signed = signed ? 1 : 0,
            };

            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                return _decodeSurface(pSrc, (nuint)src.Length, pDst, (nuint)dst.Length, &desc) == 0;
            }
        }
    }
}
