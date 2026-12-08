using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Ryujinx.Graphics.Texture
{
    public static unsafe class NativeTegraSwizzle
    {
        private const string LibraryName = "ryu_tegra_swizzle";
        internal const bool DefaultOptimal = true;

        public const int SeqMinBytes = 4096;
        public const int ParallelMinBytes = 2 * 1024 * 1024;
        private static readonly bool AllowParallel = Environment.ProcessorCount > 4;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<int, int, int, int, int, int, nuint> _querySize;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, int, int, int, int, int, int> _blToPitch;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, int, int, int, int, int, int> _blToPitchPar;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, int, int, int, int, int, int> _pitchToBl;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, int, int, int, int, int, int> _pitchToBlPar;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, RyuSwizzleSurfaceDesc*, nuint*, nuint, int> _surfaceBlToLinear;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, RyuSwizzleSurfaceDesc*, nuint*, nuint, int> _surfaceLinearToBl;

        [StructLayout(LayoutKind.Sequential)]
        private struct RyuSwizzleSurfaceDesc
        {
            public int Width;
            public int Height;
            public int Depth;
            public int SliceDepth;
            public int Levels;
            public int Layers;
            public int BlockWidth;
            public int BlockHeight;
            public int BytesPerPixel;
            public int GobBlocksInY;
            public int GobBlocksInZ;
            public int GobBlocksInX;
            public nuint LayerSize;
        }

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => RyurustRuntime.IsActive(_isAvailable);

        static NativeTegraSwizzle()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_tegra_swizzle_version");
                    _querySize = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int, int, int, int, int, int, nuint>)GetExportPtr(handle, "ryu_swizzle_query_block_linear_size");
                    _blToPitch = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, int, int, int, int, int, int>)GetExportPtr(handle, "ryu_swizzle_block_linear_to_pitch");
                    _blToPitchPar = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, int, int, int, int, int, int>)GetExportPtr(handle, "ryu_swizzle_block_linear_to_pitch_parallel");
                    _pitchToBl = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, int, int, int, int, int, int>)GetExportPtr(handle, "ryu_swizzle_pitch_to_block_linear");
                    _pitchToBlPar = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, int, int, int, int, int, int>)GetExportPtr(handle, "ryu_swizzle_pitch_to_block_linear_parallel");
                    _surfaceBlToLinear = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, RyuSwizzleSurfaceDesc*, nuint*, nuint, int>)GetExportPtr(handle, "ryu_swizzle_surface_bl_to_linear");
                    _surfaceLinearToBl = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, RyuSwizzleSurfaceDesc*, nuint*, nuint, int>)GetExportPtr(handle, "ryu_swizzle_surface_linear_to_bl");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _querySize != null
                        && _blToPitch != null
                        && _blToPitchPar != null
                        && _pitchToBl != null
                        && _pitchToBlPar != null
                        && _surfaceBlToLinear != null
                        && _surfaceLinearToBl != null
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

        public static nuint QueryBlockLinearSize(int width, int height, int depth, int bytesPerPixel, int gobBlocksInY, int gobBlocksInZ)
        {
            return IsAvailable ? _querySize(width, height, depth, bytesPerPixel, gobBlocksInY, gobBlocksInZ) : 0;
        }

        public static bool TryBlockLinearToLinear(
            Span<byte> dst,
            ReadOnlySpan<byte> src,
            int width,
            int height,
            int stride,
            int bytesPerPixel,
            int gobBlocksInY)
        {
            if (!IsAvailable || bytesPerPixel == 12 || width <= 0 || height <= 0 || stride <= 0 || gobBlocksInY <= 0)
            {
                return false;
            }

            long sliceBytes = (long)stride * height;
            if (sliceBytes < SeqMinBytes)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pDst = dst)
            fixed (byte* pSrc = src)
            {
                int status = AllowParallel && sliceBytes >= ParallelMinBytes
                    ? _blToPitchPar(pDst, (nuint)dst.Length, pSrc, (nuint)src.Length, width, height, stride, bytesPerPixel, gobBlocksInY)
                    : _blToPitch(pDst, (nuint)dst.Length, pSrc, (nuint)src.Length, width, height, stride, bytesPerPixel, gobBlocksInY);
                return status == 0;
            }
        }

        public static bool TryLinearToBlockLinear(
            Span<byte> dst,
            ReadOnlySpan<byte> src,
            int width,
            int height,
            int stride,
            int bytesPerPixel,
            int gobBlocksInY)
        {
            if (!IsAvailable || bytesPerPixel == 12 || width <= 0 || height <= 0 || stride <= 0 || gobBlocksInY <= 0)
            {
                return false;
            }

            long sliceBytes = (long)stride * height;
            if (sliceBytes < SeqMinBytes)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pDst = dst)
            fixed (byte* pSrc = src)
            {
                int status = AllowParallel && sliceBytes >= ParallelMinBytes
                    ? _pitchToBlPar(pDst, (nuint)dst.Length, pSrc, (nuint)src.Length, width, height, stride, bytesPerPixel, gobBlocksInY)
                    : _pitchToBl(pDst, (nuint)dst.Length, pSrc, (nuint)src.Length, width, height, stride, bytesPerPixel, gobBlocksInY);
                return status == 0;
            }
        }

        public static bool TrySurfaceBlockLinearToLinear(
            Span<byte> dst,
            ReadOnlySpan<byte> src,
            int width,
            int height,
            int depth,
            int sliceDepth,
            int levels,
            int layers,
            int blockWidth,
            int blockHeight,
            int bytesPerPixel,
            int gobBlocksInY,
            int gobBlocksInZ,
            int gobBlocksInX,
            int layerSize,
            ReadOnlySpan<nuint> mipOffsets)
        {
            if (!IsAvailable || bytesPerPixel == 12 || levels <= 0 || mipOffsets.Length < levels || dst.IsEmpty || src.IsEmpty || layerSize < 0)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            RyuSwizzleSurfaceDesc desc = new()
            {
                Width = width,
                Height = height,
                Depth = depth,
                SliceDepth = sliceDepth,
                Levels = levels,
                Layers = layers,
                BlockWidth = blockWidth,
                BlockHeight = blockHeight,
                BytesPerPixel = bytesPerPixel,
                GobBlocksInY = gobBlocksInY,
                GobBlocksInZ = gobBlocksInZ,
                GobBlocksInX = gobBlocksInX,
                LayerSize = (nuint)layerSize,
            };

            fixed (byte* pDst = dst)
            fixed (byte* pSrc = src)
            fixed (nuint* pMips = mipOffsets)
            {
                return _surfaceBlToLinear(pDst, (nuint)dst.Length, pSrc, (nuint)src.Length, &desc, pMips, (nuint)levels) == 0;
            }
        }

        public static bool TrySurfaceLinearToBlockLinear(
            Span<byte> dst,
            ReadOnlySpan<byte> src,
            int width,
            int height,
            int depth,
            int sliceDepth,
            int levels,
            int layers,
            int blockWidth,
            int blockHeight,
            int bytesPerPixel,
            int gobBlocksInY,
            int gobBlocksInZ,
            int gobBlocksInX,
            int layerSize,
            ReadOnlySpan<nuint> mipOffsets)
        {
            if (!IsAvailable || bytesPerPixel == 12 || levels <= 0 || mipOffsets.Length < levels || dst.IsEmpty || src.IsEmpty || layerSize < 0)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            RyuSwizzleSurfaceDesc desc = new()
            {
                Width = width,
                Height = height,
                Depth = depth,
                SliceDepth = sliceDepth,
                Levels = levels,
                Layers = layers,
                BlockWidth = blockWidth,
                BlockHeight = blockHeight,
                BytesPerPixel = bytesPerPixel,
                GobBlocksInY = gobBlocksInY,
                GobBlocksInZ = gobBlocksInZ,
                GobBlocksInX = gobBlocksInX,
                LayerSize = (nuint)layerSize,
            };

            fixed (byte* pDst = dst)
            fixed (byte* pSrc = src)
            fixed (nuint* pMips = mipOffsets)
            {
                return _surfaceLinearToBl(pDst, (nuint)dst.Length, pSrc, (nuint)src.Length, &desc, pMips, (nuint)levels) == 0;
            }
        }
    }
}
