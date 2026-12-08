using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Ryujinx.Common
{
    public static unsafe class NativeCommonHash
    {
        private const string LibraryName = "ryu_common_hash";
        internal const bool DefaultOptimal = true;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, Hash128*, int> _hash128;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, ulong, Hash128*, int> _hash128Seed;
        private static readonly delegate* unmanaged[Cdecl]<byte**, nuint*, nuint, Hash128*, int> _hash128BatchParallel;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => RyurustRuntime.IsActive(_isAvailable);

        static NativeCommonHash()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_common_hash_version");
                    _hash128 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, Hash128*, int>)GetExportPtr(handle, "ryu_hash_xxh3_128");
                    _hash128Seed = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, ulong, Hash128*, int>)GetExportPtr(handle, "ryu_hash_xxh3_128_with_seed");
                    _hash128BatchParallel = (delegate* unmanaged[Cdecl]<byte**, nuint*, nuint, Hash128*, int>)GetExportPtr(handle, "ryu_hash_xxh3_128_batch_parallel");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _hash128 != null
                        && _hash128Seed != null
                        && _hash128BatchParallel != null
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

        [SkipLocalsInit]
        public static bool TryComputeHash(ReadOnlySpan<byte> input, out Hash128 hash)
        {
            if (!IsAvailable)
            {
                hash = default;
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            Unsafe.SkipInit(out hash);
            fixed (byte* pIn = input)
            fixed (Hash128* pOut = &hash)
            {
                if (_hash128(pIn, (nuint)input.Length, pOut) == 0)
                {
                    return true;
                }
            }

            hash = default;
            return false;
        }

        [SkipLocalsInit]
        public static bool TryComputeHashWithSeed(ReadOnlySpan<byte> input, ulong seed, out Hash128 hash)
        {
            if (!IsAvailable)
            {
                hash = default;
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            Unsafe.SkipInit(out hash);
            fixed (byte* pIn = input)
            fixed (Hash128* pOut = &hash)
            {
                if (_hash128Seed(pIn, (nuint)input.Length, seed, pOut) == 0)
                {
                    return true;
                }
            }

            hash = default;
            return false;
        }

        public static bool TryComputeHashBatch(byte** pointers, ReadOnlySpan<nuint> lengths, Span<Hash128> results)
        {
            int count = Math.Min(lengths.Length, results.Length);
            if (!IsAvailable || pointers == null || count <= 0)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            fixed (nuint* pLen = lengths)
            fixed (Hash128* pRes = results)
            {
                return _hash128BatchParallel(pointers, pLen, (nuint)count, pRes) == 0;
            }
        }
    }
}
