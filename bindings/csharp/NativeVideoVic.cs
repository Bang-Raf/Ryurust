using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Ryujinx.Graphics.Vic
{
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeVicPixel
    {
        public ushort R;
        public ushort G;
        public ushort B;
        public ushort A;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeVicColorMatrix
    {
        public uint MatrixEnable;
        public int RShift;
        public int Coeff00;
        public int Coeff01;
        public int Coeff02;
        public int Coeff03;
        public int Coeff10;
        public int Coeff11;
        public int Coeff12;
        public int Coeff13;
        public int Coeff20;
        public int Coeff21;
        public int Coeff22;
        public int Coeff23;
        public int ClampLow;
        public int ClampHigh;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeVicRectangle
    {
        public int X;
        public int Y;
        public int Width;
        public int Height;
    }

    public static unsafe class NativeVideoVic
    {
        private const string LibraryName = "ryu_video_vic";
        internal const bool DefaultOptimal = true;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl]<NativeVicPixel*, nuint, nuint, nuint, NativeVicPixel*, nuint, nuint, nuint, NativeVicRectangle*, NativeVicColorMatrix*, int> _blendSurface;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, byte, int> _deinterlaceWeave;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, nuint, nuint, byte, int> _deinterlaceBob;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, byte*, nuint, nuint, nuint, byte, int> _deinterlaceMotionAdaptive;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => _isAvailable && !RyurustRuntime.BypassNative;

        static NativeVideoVic()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_video_vic_version");
                    _blendSurface = (delegate* unmanaged[Cdecl]<NativeVicPixel*, nuint, nuint, nuint, NativeVicPixel*, nuint, nuint, nuint, NativeVicRectangle*, NativeVicColorMatrix*, int>)GetExportPtr(handle, "ryu_vic_blend_surface");
                    _deinterlaceWeave = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, nuint, byte, int>)GetExportPtr(handle, "ryu_vic_deinterlace_weave_u8");
                    _deinterlaceBob = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, nuint, nuint, byte, int>)GetExportPtr(handle, "ryu_vic_deinterlace_bob_u8");
                    _deinterlaceMotionAdaptive = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, byte*, nuint, nuint, nuint, byte, int>)GetExportPtr(handle, "ryu_vic_deinterlace_motion_adaptive_u8");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _blendSurface != null
                        && _deinterlaceWeave != null
                        && _deinterlaceBob != null
                        && _deinterlaceMotionAdaptive != null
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

        public static bool TryBlendSurface(
            Span<NativeVicPixel> dst,
            int dstWidth,
            int dstHeight,
            ReadOnlySpan<NativeVicPixel> src,
            int srcWidth,
            int srcHeight,
            in NativeVicRectangle rect,
            in NativeVicColorMatrix matrix)
        {
            if (!IsAvailable || dst.IsEmpty || src.IsEmpty || dstWidth <= 0 || dstHeight <= 0 || srcWidth <= 0 || srcHeight <= 0)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            NativeVicRectangle r = rect;
            NativeVicColorMatrix m = matrix;
            fixed (NativeVicPixel* pDst = dst)
            fixed (NativeVicPixel* pSrc = src)
            {
                return _blendSurface(
                    pDst, (nuint)dst.Length, (nuint)dstWidth, (nuint)dstHeight,
                    pSrc, (nuint)src.Length, (nuint)srcWidth, (nuint)srcHeight,
                    &r, &m) == 0;
            }
        }

        public static bool TryDeinterlaceMotionAdaptive(
            Span<byte> data,
            ReadOnlySpan<byte> prevData,
            ReadOnlySpan<byte> nextData,
            int width,
            int fieldSize,
            bool isTopField)
        {
            if (!IsAvailable || data.IsEmpty || prevData.IsEmpty || nextData.IsEmpty || width <= 0 || fieldSize <= 0)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pData = data)
            fixed (byte* pPrev = prevData)
            fixed (byte* pNext = nextData)
            {
                return _deinterlaceMotionAdaptive(
                    pData, (nuint)data.Length,
                    pPrev, (nuint)prevData.Length,
                    pNext, (nuint)nextData.Length,
                    (nuint)width, (nuint)fieldSize,
                    isTopField ? (byte)1 : (byte)0) == 0;
            }
        }
    }
}
