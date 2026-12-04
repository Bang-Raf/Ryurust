using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Ryujinx.Graphics.Texture
{
    public static unsafe class NativePixelConverter
    {
        private const string LibraryName = "ryu_pixel_converter";
        internal const bool DefaultOptimal = true;

        /// <summary>
        /// Minimum input buffer size (bytes) above which native AVX2 conversion wins over C#.
        /// </summary>
        public const int MinInputBytes = 4096;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, int> _r4g4;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, int> _r5g6b5;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, int> _r5g6b5Fast;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, int, int> _r5g5b5;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, int> _a1b5g5r5;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, int> _r4g4b4a4;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, int> _bgra8;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => _isAvailable && !RyurustRuntime.BypassNative;

        static NativePixelConverter()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_pixel_converter_version");
                    _r4g4 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, int>)GetExportPtr(handle, "ryu_pixel_convert_r4g4_to_r4g4b4a4");
                    _r5g6b5 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, int>)GetExportPtr(handle, "ryu_pixel_convert_r5g6b5_to_r8g8b8a8");
                    _r5g6b5Fast = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, int>)GetExportPtr(handle, "ryu_pixel_convert_r5g6b5_to_rgba8");
                    _r5g5b5 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, int, int>)GetExportPtr(handle, "ryu_pixel_convert_r5g5b5_to_r8g8b8a8");
                    _a1b5g5r5 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, int>)GetExportPtr(handle, "ryu_pixel_convert_a1b5g5r5_to_r8g8b8a8");
                    _r4g4b4a4 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, nuint, int>)GetExportPtr(handle, "ryu_pixel_convert_r4g4b4a4_to_r8g8b8a8");
                    _bgra8 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, int>)GetExportPtr(handle, "ryu_pixel_convert_bgra8_to_rgba8");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _r4g4 != null
                        && _r5g6b5 != null
                        && _r5g6b5Fast != null
                        && _r5g5b5 != null
                        && _a1b5g5r5 != null
                        && _r4g4b4a4 != null
                        && _bgra8 != null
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

        public static bool TryConvertR4G4ToR4G4B4A4(ReadOnlySpan<byte> data, Span<byte> output, int width)
        {
            if (!IsAvailable || data.Length < MinInputBytes || width <= 0)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pIn = data)
            fixed (byte* pOut = output)
            {
                return _r4g4(pIn, (nuint)data.Length, pOut, (nuint)output.Length, (nuint)width) == 0;
            }
        }

        public static bool TryConvertR5G6B5ToR8G8B8A8(ReadOnlySpan<byte> data, Span<byte> output, int width)
        {
            if (!IsAvailable || data.Length < MinInputBytes || width <= 0)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pIn = data)
            fixed (byte* pOut = output)
            {
                return _r5g6b5(pIn, (nuint)data.Length, pOut, (nuint)output.Length, (nuint)width) == 0;
            }
        }

        public static bool TryConvertR5G6B5ToRgba8Direct(ReadOnlySpan<byte> data, Span<byte> output, int width)
        {
            if (!IsAvailable || data.Length < MinInputBytes || width <= 0)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pIn = data)
            fixed (byte* pOut = output)
            {
                return _r5g6b5Fast(pIn, (nuint)data.Length, pOut, (nuint)output.Length, (nuint)width) == 0;
            }
        }

        public static bool TryConvertR5G5B5ToR8G8B8A8(ReadOnlySpan<byte> data, Span<byte> output, int width, bool forceAlpha)
        {
            if (!IsAvailable || data.Length < MinInputBytes || width <= 0)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pIn = data)
            fixed (byte* pOut = output)
            {
                return _r5g5b5(pIn, (nuint)data.Length, pOut, (nuint)output.Length, (nuint)width, forceAlpha ? 1 : 0) == 0;
            }
        }

        public static bool TryConvertA1B5G5R5ToR8G8B8A8(ReadOnlySpan<byte> data, Span<byte> output, int width)
        {
            if (!IsAvailable || data.Length < MinInputBytes || width <= 0)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pIn = data)
            fixed (byte* pOut = output)
            {
                return _a1b5g5r5(pIn, (nuint)data.Length, pOut, (nuint)output.Length, (nuint)width) == 0;
            }
        }

        public static bool TryConvertR4G4B4A4ToR8G8B8A8(ReadOnlySpan<byte> data, Span<byte> output, int width)
        {
            if (!IsAvailable || data.Length < MinInputBytes || width <= 0)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pIn = data)
            fixed (byte* pOut = output)
            {
                return _r4g4b4a4(pIn, (nuint)data.Length, pOut, (nuint)output.Length, (nuint)width) == 0;
            }
        }

        public static bool TryConvertBgra8ToRgba8(ReadOnlySpan<byte> data, Span<byte> output)
        {
            if (!IsAvailable || data.Length < MinInputBytes || output.Length < data.Length)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pIn = data)
            fixed (byte* pOut = output)
            {
                return _bgra8(pIn, (nuint)data.Length, pOut, (nuint)output.Length) == 0;
            }
        }
    }
}
