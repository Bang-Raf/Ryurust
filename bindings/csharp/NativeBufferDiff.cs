using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Ryujinx.Graphics.Gpu.Memory
{
    public static unsafe class NativeBufferDiff
    {
        private const string LibraryName = "ryu_buffer_diff";
        internal const bool DefaultOptimal = true;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, byte*, nuint, nuint*, nuint*, int> _findDirtyRange;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, byte*, nuint, nuint*, nuint*, int> _diffAndCopy;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, byte*, nuint, int> _isEqual;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => _isAvailable && !RyurustRuntime.BypassNative;

        static NativeBufferDiff()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_buffer_diff_version");
                    _findDirtyRange = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, byte*, nuint, nuint*, nuint*, int>)GetExportPtr(handle, "ryu_buffer_find_dirty_range");
                    _diffAndCopy = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, byte*, nuint, nuint*, nuint*, int>)GetExportPtr(handle, "ryu_buffer_diff_and_copy");
                    _isEqual = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, byte*, nuint, int>)GetExportPtr(handle, "ryu_buffer_is_equal");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _findDirtyRange != null
                        && _diffAndCopy != null
                        && _isEqual != null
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

        public static bool TryFindDirtyRange(ReadOnlySpan<byte> src, ReadOnlySpan<byte> dst, out int offset, out int length)
        {
            offset = 0;
            length = 0;

            if (!IsAvailable || src.IsEmpty || dst.IsEmpty)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            int len = Math.Min(src.Length, dst.Length);
            nuint outOff = 0;
            nuint outLen = 0;

            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                int res = _findDirtyRange(pSrc, pDst, (nuint)len, &outOff, &outLen);
                if (res >= 0)
                {
                    offset = (int)outOff;
                    length = (int)outLen;
                    return true;
                }
            }

            return false;
        }

        public static bool TryDiffAndCopy(ReadOnlySpan<byte> src, Span<byte> dst, out int offset, out int length)
        {
            offset = 0;
            length = 0;

            if (!IsAvailable || src.IsEmpty || dst.IsEmpty)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            int len = Math.Min(src.Length, dst.Length);
            nuint outOff = 0;
            nuint outLen = 0;

            fixed (byte* pSrc = src)
            fixed (byte* pDst = dst)
            {
                int res = _diffAndCopy(pSrc, pDst, (nuint)len, &outOff, &outLen);
                if (res >= 0)
                {
                    offset = (int)outOff;
                    length = (int)outLen;
                    return true;
                }
            }

            return false;
        }

        public static bool TryIsEqual(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, out bool isEqual)
        {
            isEqual = false;
            if (!IsAvailable || a.Length != b.Length)
            {
                return false;
            }

            if (a.IsEmpty)
            {
                isEqual = true;
                return true;
            }

            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            fixed (byte* pA = a)
            fixed (byte* pB = b)
            {
                int res = _isEqual(pA, pB, (nuint)a.Length);
                if (res >= 0)
                {
                    isEqual = res == 1;
                    return true;
                }
            }

            return false;
        }
    }
}
