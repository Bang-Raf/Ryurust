using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Ryujinx.Graphics.Texture.Astc
{
    public static unsafe class NativeTextureAstc
    {
        private const string LibraryName = "ryu_texture_astc";
        internal const bool DefaultOptimal = true;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<int, int, int, int, int, nuint> _querySize;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, uint*, int, int, int> _decompressBlock;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, int, int, int, int, int, int, int, int> _decodeSeq;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, int, int, int, int, int, int, int, int> _decodeParallel;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<int, int, int, int, int, nuint> _queryBc7Size;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, int, int, int, int, int, int, int, int> _transcodeBc7;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => _isAvailable && !RyurustRuntime.BypassNative;

        public const int StatusUnavailable = -100;

        static NativeTextureAstc()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_texture_astc_version");
                    _querySize = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int, int, int, int, int, nuint>)GetExportPtr(handle, "ryu_astc_query_decompressed_size");
                    _decompressBlock = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, uint*, int, int, int>)GetExportPtr(handle, "ryu_astc_decompress_block");
                    _decodeSeq = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, byte*, nuint, int, int, int, int, int, int, int, int>)GetExportPtr(handle, "ryu_astc_decode_to_rgba8");
                    _decodeParallel = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, int, int, int, int, int, int, int, int>)GetExportPtr(handle, "ryu_astc_decode_to_rgba8_parallel");
                    _queryBc7Size = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int, int, int, int, int, nuint>)GetExportPtr(handle, "ryu_astc_query_bc7_size");
                    _transcodeBc7 = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, int, int, int, int, int, int, int, int>)GetExportPtr(handle, "ryu_astc_transcode_bc7");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _querySize != null
                        && _decompressBlock != null
                        && _decodeSeq != null
                        && _decodeParallel != null
                        && _queryBc7Size != null
                        && _transcodeBc7 != null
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

        public static nuint QueryDecompressedSize(int width, int height, int depth, int levels, int layers) =>
            IsAvailable ? _querySize(width, height, depth, levels, layers) : 0;

        public static int DecodeToRgba8(
            ReadOnlySpan<byte> data,
            Span<byte> output,
            int blockWidth,
            int blockHeight,
            int width,
            int height,
            int depth,
            int levels,
            int layers)
        {
            if (!IsAvailable || data.IsEmpty || output.IsEmpty)
            {
                return StatusUnavailable;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            int blocks = ((width + blockWidth - 1) / blockWidth) * ((height + blockHeight - 1) / blockHeight) * Math.Max(1, depth) * Math.Max(1, layers);
            fixed (byte* pIn = data)
            fixed (byte* pOut = output)
            {
                return blocks >= 64
                    ? _decodeParallel(pIn, (nuint)data.Length, pOut, (nuint)output.Length, blockWidth, blockHeight, width, height, depth, levels, layers)
                    : _decodeSeq(pIn, (nuint)data.Length, pOut, (nuint)output.Length, blockWidth, blockHeight, width, height, depth, levels, layers);
            }
        }

        public static nuint QueryBc7Size(int width, int height, int depth, int levels, int layers) =>
            IsAvailable ? _queryBc7Size(width, height, depth, levels, layers) : 0;

        public static int TranscodeToBc7(
            ReadOnlySpan<byte> data,
            Span<byte> bc7Output,
            int blockWidth,
            int blockHeight,
            int width,
            int height,
            int depth,
            int levels,
            int layers)
        {
            if (!IsAvailable || data.IsEmpty || bc7Output.IsEmpty)
            {
                return StatusUnavailable;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (byte* pIn = data)
            fixed (byte* pOut = bc7Output)
            {
                return _transcodeBc7(pIn, (nuint)data.Length, pOut, (nuint)bc7Output.Length, blockWidth, blockHeight, width, height, depth, levels, layers);
            }
        }
    }
}
