using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Ryujinx.Graphics.Nvdec.Vp9
{
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeVp9FrameConfig
    {
        public uint Width;
        public uint Height;
        public uint IsKeyFrame;
        public uint IntraOnly;
        public uint FilterLevel;
        public uint Sharpness;
        public uint BaseQIndex;
        public uint TransformMode;
        public uint Lossless;
    }

    public static unsafe class NativeVideoNvdec
    {
        private const string LibraryName = "ryu_video_nvdec";
        internal const bool DefaultOptimal = true;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, byte*, nuint, int, int> _idct4;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, byte*, nuint, int, int> _idct8;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, byte*, nuint, int, int> _idct16;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, byte*, nuint, int, int> _idct32;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, byte*, nuint, int, int, int> _iht4;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, byte*, nuint, int, int, int> _iht8;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, nuint, nuint, byte, byte, byte, int, int, int> _loopFilterEdge;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, byte*, nuint, nuint, nuint, nuint, nuint, byte, byte, int> _loopFilterFrame;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, NativeVp9FrameConfig*, byte*, nuint, byte*, nuint, byte*, nuint, nuint, nuint, int> _decodeFrame;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => _isAvailable && !RyurustRuntime.BypassNative;

        static NativeVideoNvdec()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_video_nvdec_version");
                    _idct4 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, byte*, nuint, int, int>)GetExportPtr(handle, "ryu_nvdec_vp9_idct4x4_add");
                    _idct8 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, byte*, nuint, int, int>)GetExportPtr(handle, "ryu_nvdec_vp9_idct8x8_add");
                    _idct16 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, byte*, nuint, int, int>)GetExportPtr(handle, "ryu_nvdec_vp9_idct16x16_add");
                    _idct32 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, byte*, nuint, int, int>)GetExportPtr(handle, "ryu_nvdec_vp9_idct32x32_add");
                    _iht4 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, byte*, nuint, int, int, int>)GetExportPtr(handle, "ryu_nvdec_vp9_iht4x4_add");
                    _iht8 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, byte*, nuint, int, int, int>)GetExportPtr(handle, "ryu_nvdec_vp9_iht8x8_add");
                    _loopFilterEdge = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, nuint, nuint, byte, byte, byte, int, int, int>)GetExportPtr(handle, "ryu_nvdec_vp9_loop_filter_edge");
                    _loopFilterFrame = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, byte*, nuint, nuint, nuint, nuint, nuint, byte, byte, int>)GetExportPtr(handle, "ryu_nvdec_vp9_loop_filter_frame");
                    _decodeFrame = (delegate* unmanaged[Cdecl]<byte*, nuint, NativeVp9FrameConfig*, byte*, nuint, byte*, nuint, byte*, nuint, nuint, nuint, int>)GetExportPtr(handle, "ryu_nvdec_decode_vp9_frame");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _idct4 != null
                        && _idct8 != null
                        && _idct16 != null
                        && _idct32 != null
                        && _iht4 != null
                        && _iht8 != null
                        && _loopFilterEdge != null
                        && _loopFilterFrame != null
                        && _decodeFrame != null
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

        public static bool TryIdct4x4Add(ReadOnlySpan<int> input, Span<byte> dest, int stride, int eob)
        {
            if (!IsAvailable || input.Length < 16 || stride < 4 || dest.Length < stride * 4) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (int* pIn = input)
            fixed (byte* pDst = dest)
            {
                return _idct4(pIn, pDst, (nuint)stride, eob) == 0;
            }
        }

        public static bool TryIdct8x8Add(ReadOnlySpan<int> input, Span<byte> dest, int stride, int eob)
        {
            if (!IsAvailable || input.Length < 64 || stride < 8 || dest.Length < stride * 8) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (int* pIn = input)
            fixed (byte* pDst = dest)
            {
                return _idct8(pIn, pDst, (nuint)stride, eob) == 0;
            }
        }

        public static bool TryIdct16x16Add(ReadOnlySpan<int> input, Span<byte> dest, int stride, int eob)
        {
            if (!IsAvailable || input.Length < 256 || stride < 16 || dest.Length < stride * 16) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (int* pIn = input)
            fixed (byte* pDst = dest)
            {
                return _idct16(pIn, pDst, (nuint)stride, eob) == 0;
            }
        }

        public static bool TryIdct32x32Add(ReadOnlySpan<int> input, Span<byte> dest, int stride, int eob)
        {
            if (!IsAvailable || input.Length < 1024 || stride < 32 || dest.Length < stride * 32) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (int* pIn = input)
            fixed (byte* pDst = dest)
            {
                return _idct32(pIn, pDst, (nuint)stride, eob) == 0;
            }
        }

        public static bool TryIht4x4Add(ReadOnlySpan<int> input, Span<byte> dest, int stride, int txType, int eob)
        {
            if (!IsAvailable || input.Length < 16 || stride < 4 || dest.Length < stride * 4) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (int* pIn = input)
            fixed (byte* pDst = dest)
            {
                return _iht4(pIn, pDst, (nuint)stride, txType, eob) == 0;
            }
        }

        public static bool TryIht8x8Add(ReadOnlySpan<int> input, Span<byte> dest, int stride, int txType, int eob)
        {
            if (!IsAvailable || input.Length < 64 || stride < 8 || dest.Length < stride * 8) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (int* pIn = input)
            fixed (byte* pDst = dest)
            {
                return _iht8(pIn, pDst, (nuint)stride, txType, eob) == 0;
            }
        }

        public static bool TryLoopFilterEdge(Span<byte> buffer, int offset, int pitch, byte blimit, byte limit, byte thresh, int size, bool isVertical)
        {
            if (!IsAvailable || buffer.IsEmpty || offset < 0 || pitch <= 0) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pBuf = buffer)
            {
                return _loopFilterEdge(pBuf, (nuint)buffer.Length, (nuint)offset, (nuint)pitch, blimit, limit, thresh, size, isVertical ? 1 : 0) == 0;
            }
        }
    }
}
