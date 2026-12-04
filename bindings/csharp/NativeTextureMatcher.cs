using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Ryujinx.Graphics.Gpu.Image
{
    internal static unsafe class NativeTextureMatcher
    {
        private const string LibraryName = "ryu_texture_matcher";
        internal const bool DefaultOptimal = false;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<ushort, byte, byte, byte, byte, byte, byte, byte, byte, int, byte, int, int, ulong> _packKey;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong, ulong, int> _samplerMatches;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong, ulong, int> _targetSamplesCompatible;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint, uint, int, int, int> _formatMatches;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint, uint, int, int> _viewTargetCompatible;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint, uint> _getFormatClass;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong, ulong, int, int, int, int, int> _viewFormatCompatible;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => _isAvailable && !RyurustRuntime.BypassNative;

        static NativeTextureMatcher()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_texture_matcher_version");
                    _packKey = (delegate* unmanaged[Cdecl, SuppressGCTransition]<ushort, byte, byte, byte, byte, byte, byte, byte, byte, int, byte, int, int, ulong>)GetExportPtr(handle, "ryu_texture_pack_key");
                    _samplerMatches = (delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong, ulong, int>)GetExportPtr(handle, "ryu_texture_sampler_matches");
                    _targetSamplesCompatible = (delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong, ulong, int>)GetExportPtr(handle, "ryu_texture_target_samples_compatible");
                    _formatMatches = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint, uint, int, int, int>)GetExportPtr(handle, "ryu_texture_format_matches");
                    _viewTargetCompatible = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint, uint, int, int>)GetExportPtr(handle, "ryu_texture_view_target_compatible");
                    _getFormatClass = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint, uint>)GetExportPtr(handle, "ryu_texture_get_format_class");
                    _viewFormatCompatible = (delegate* unmanaged[Cdecl, SuppressGCTransition]<ulong, ulong, int, int, int, int, int>)GetExportPtr(handle, "ryu_texture_view_format_compatible");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _packKey != null
                        && _samplerMatches != null
                        && _targetSamplesCompatible != null
                        && _formatMatches != null
                        && _viewTargetCompatible != null
                        && _getFormatClass != null
                        && _viewFormatCompatible != null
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

        public static ulong PackKey(
            ushort format,
            byte target,
            byte swizzleR,
            byte swizzleG,
            byte swizzleB,
            byte swizzleA,
            byte depthStencilMode,
            byte samplesX,
            byte samplesY,
            bool isLinear,
            byte bpp,
            bool isCompressed,
            bool isDepthStencil)
        {
            if (IsAvailable)
            {
                if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
                return _packKey(
                    format, target, swizzleR, swizzleG, swizzleB, swizzleA,
                    depthStencilMode, samplesX, samplesY,
                    isLinear ? 1 : 0, bpp, isCompressed ? 1 : 0, isDepthStencil ? 1 : 0);
            }

            ulong sx = (ulong)((samplesX > 0 ? samplesX - 1 : 0) & 0x0F);
            ulong sy = (ulong)((samplesY > 0 ? samplesY - 1 : 0) & 0x0F);
            ulong v = format;
            v |= (ulong)target << 16;
            v |= (ulong)(swizzleR & 0x07) << 24;
            v |= (ulong)(swizzleG & 0x07) << 27;
            v |= (ulong)(swizzleB & 0x07) << 30;
            v |= (ulong)(swizzleA & 0x07) << 33;
            v |= (ulong)(depthStencilMode & 0x01) << 36;
            v |= sx << 37;
            v |= sy << 41;
            if (isLinear) v |= 1UL << 45;
            v |= (ulong)(bpp & 0x3F) << 46;
            if (isCompressed) v |= 1UL << 58;
            if (isDepthStencil) v |= 1UL << 59;
            return v;
        }

        public static bool SamplerMatches(ulong keyA, ulong keyB)
        {
            if (IsAvailable)
            {
                if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
                return _samplerMatches(keyA, keyB) != 0;
            }
            const ulong samplerMask = 0x0000_001F_FF00_0000;
            return ((keyA ^ keyB) & samplerMask) == 0;
        }

        public static bool TargetSamplesCompatible(ulong keyA, ulong keyB)
        {
            if (IsAvailable)
            {
                if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
                return _targetSamplesCompatible(keyA, keyB) != 0;
            }
            const ulong targetAndSamplesMask = 0x0000_0000_00FF_0000 | 0x0000_1FE0_0000_0000;
            return ((keyA ^ keyB) & targetAndSamplesMask) == 0;
        }

        public static TextureMatchQuality FormatMatches(uint formatA, uint formatB, bool forSampler, bool depthAlias)
        {
            if (IsAvailable)
            {
                if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
                return (TextureMatchQuality)_formatMatches(formatA, formatB, forSampler ? 1 : 0, depthAlias ? 1 : 0);
            }
            return formatA == formatB ? TextureMatchQuality.Perfect : TextureMatchQuality.NoMatch;
        }

        public static TextureViewCompatibility ViewTargetCompatible(uint targetA, uint targetB, bool supportsCubemap)
        {
            if (IsAvailable)
            {
                if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
                return (TextureViewCompatibility)_viewTargetCompatible(targetA, targetB, supportsCubemap ? 1 : 0);
            }
            return targetA == targetB ? TextureViewCompatibility.Full : TextureViewCompatibility.Incompatible;
        }

        public static byte GetFormatClass(uint format)
        {
            if (IsAvailable)
            {
                if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
                return (byte)_getFormatClass(format);
            }
            return 0;
        }

        public static TextureViewCompatibility ViewFormatCompatible(
            ulong keyA,
            ulong keyB,
            bool capsIncompatA,
            bool capsIncompatB,
            bool forSampler,
            bool depthAlias)
        {
            if (IsAvailable)
            {
                if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
                return (TextureViewCompatibility)_viewFormatCompatible(
                    keyA, keyB, capsIncompatA ? 1 : 0, capsIncompatB ? 1 : 0, forSampler ? 1 : 0, depthAlias ? 1 : 0);
            }
            return TextureViewCompatibility.Incompatible;
        }
    }
}
