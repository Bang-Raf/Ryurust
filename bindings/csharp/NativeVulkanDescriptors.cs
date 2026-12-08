using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Ryujinx.Graphics.Vulkan
{
    public static unsafe class NativeVulkanDescriptors
    {
        private const string LibraryName = "ryu_vulkan_descriptors";
        internal const bool DefaultOptimal = false;

        [StructLayout(LayoutKind.Sequential)]
        public struct NativeDescriptorBufferInfo
        {
            public ulong BufferHandle;
            public ulong Offset;
            public ulong Range;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct NativeDescriptorImageInfo
        {
            public ulong SamplerHandle;
            public ulong ImageViewHandle;
            public uint ImageLayout;
            public uint Pad;
        }

        [StructLayout(LayoutKind.Sequential, Size = 8)]
        public struct RyuTemplateSegment
        {
            public uint Binding;
            public uint Count;
        }

        public const uint SetUniform = 0;
        public const uint SetStorage = 1;
        public const uint SetTexture = 2;
        public const uint SetImage = 3;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr> _create;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> _destroy;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, void> _reset;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong, ulong, ulong, int> _updateBuffer;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong, ulong, uint, int> _updateImage;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint*, NativeDescriptorBufferInfo*, nuint, nuint*, int> _filterBuffers;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint*, NativeDescriptorImageInfo*, nuint, nuint*, int> _filterImages;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, uint, byte*, nuint, nuint*, int> _packTemplate;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, int> _commitAll;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, nuint, RyuTemplateSegment*, nuint, byte*, nuint, nuint> _packSegments;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => RyurustRuntime.IsActive(_isAvailable);

        static NativeVulkanDescriptors()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_vulkan_descriptors_version");
                    _create = (delegate* unmanaged[Cdecl]<IntPtr>)GetExportPtr(handle, "ryu_vulkan_descriptors_create");
                    _destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetExportPtr(handle, "ryu_vulkan_descriptors_destroy");
                    _reset = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, void>)GetExportPtr(handle, "ryu_vulkan_descriptors_reset");
                    _updateBuffer = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong, ulong, ulong, int>)GetExportPtr(handle, "ryu_vulkan_descriptors_update_buffer");
                    _updateImage = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, ulong, ulong, uint, int>)GetExportPtr(handle, "ryu_vulkan_descriptors_update_image");
                    _filterBuffers = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint*, NativeDescriptorBufferInfo*, nuint, nuint*, int>)GetExportPtr(handle, "ryu_vulkan_descriptors_filter_redundant_buffers");
                    _filterImages = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint*, NativeDescriptorImageInfo*, nuint, nuint*, int>)GetExportPtr(handle, "ryu_vulkan_descriptors_filter_redundant_images");
                    _packTemplate = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, uint, uint, byte*, nuint, nuint*, int>)GetExportPtr(handle, "ryu_vulkan_descriptors_pack_template_slice");
                    _commitAll = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, uint, int>)GetExportPtr(handle, "ryu_vulkan_descriptors_commit_all");
                    _packSegments = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, nuint, RyuTemplateSegment*, nuint, byte*, nuint, nuint>)GetExportPtr(handle, "ryu_vk_desc_pack_segments");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _create != null
                        && _destroy != null
                        && _reset != null
                        && _updateBuffer != null
                        && _updateImage != null
                        && _filterBuffers != null
                        && _filterImages != null
                        && _packTemplate != null
                        && _commitAll != null
                        && _packSegments != null
                        && version >= 0x00010001;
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

        public static IntPtr Create() => IsAvailable ? _create() : IntPtr.Zero;
        public static void Destroy(IntPtr state) { if (state != IntPtr.Zero && _destroy != null) _destroy(state); }
        public static void Reset(IntPtr state) { if (state != IntPtr.Zero && IsAvailable) _reset(state); }

        public static bool UpdateBuffer(IntPtr state, uint setType, uint index, ulong bufferHandle, ulong offset, ulong range)
        {
            if (state == IntPtr.Zero || !IsAvailable) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            return _updateBuffer(state, setType, index, bufferHandle, offset, range) == 1;
        }

        public static bool UpdateImage(IntPtr state, uint setType, uint index, ulong samplerHandle, ulong imageViewHandle, uint layout)
        {
            if (state == IntPtr.Zero || !IsAvailable) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            return _updateImage(state, setType, index, samplerHandle, imageViewHandle, layout) == 1;
        }

        public static int FilterRedundantBuffers(IntPtr state, uint setType, Span<uint> outIndices, Span<NativeDescriptorBufferInfo> outInfos, out int count)
        {
            count = 0;
            if (state == IntPtr.Zero || !IsAvailable) return -1;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            int cap = Math.Min(outIndices.Length, outInfos.Length);
            nuint outCnt = 0;
            fixed (uint* pIdx = outIndices)
            fixed (NativeDescriptorBufferInfo* pInf = outInfos)
            {
                int res = _filterBuffers(state, setType, pIdx, pInf, (nuint)cap, &outCnt);
                count = (int)outCnt;
                return res;
            }
        }

        public static int FilterRedundantImages(IntPtr state, uint setType, Span<uint> outIndices, Span<NativeDescriptorImageInfo> outInfos, out int count)
        {
            count = 0;
            if (state == IntPtr.Zero || !IsAvailable) return -1;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            int cap = Math.Min(outIndices.Length, outInfos.Length);
            nuint outCnt = 0;
            fixed (uint* pIdx = outIndices)
            fixed (NativeDescriptorImageInfo* pInf = outInfos)
            {
                int res = _filterImages(state, setType, pIdx, pInf, (nuint)cap, &outCnt);
                count = (int)outCnt;
                return res;
            }
        }

        public static int PackTemplateSlice(IntPtr state, uint setType, uint binding, uint count, Span<byte> outBuf, out int written)
        {
            written = 0;
            if (state == IntPtr.Zero || !IsAvailable) return -1;
            nuint outWritten = 0;
            fixed (byte* pOut = outBuf)
            {
                int res = _packTemplate(state, setType, binding, count, pOut, (nuint)outBuf.Length, &outWritten);
                written = (int)outWritten;
                return res;
            }
        }

        public static void CommitAll(IntPtr state, uint setType)
        {
            if (state != IntPtr.Zero && IsAvailable)
            {
                _commitAll(state, setType);
            }
        }

        public static bool TryPackSegments<T>(ReadOnlySpan<T> source, ReadOnlySpan<RyuTemplateSegment> segments, Span<byte> destination, out int bytesWritten) where T : unmanaged
        {
            bytesWritten = 0;
            if (!IsAvailable || source.IsEmpty || segments.IsEmpty || destination.IsEmpty)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (T* pSrc = source)
            fixed (RyuTemplateSegment* pSeg = segments)
            fixed (byte* pDst = destination)
            {
                nuint written = _packSegments(
                    (byte*)pSrc,
                    (nuint)source.Length,
                    (nuint)sizeof(T),
                    pSeg,
                    (nuint)segments.Length,
                    pDst,
                    (nuint)destination.Length);
                bytesWritten = (int)written;
                return written > 0;
            }
        }
    }
}
