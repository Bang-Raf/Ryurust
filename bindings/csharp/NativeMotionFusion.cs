using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Ryujinx.Input.Motion
{
    public sealed unsafe class NativeMotionFusion : IDisposable
    {
        private const string LibraryName = "ryu_motion_fusion";
        internal const bool DefaultOptimal = true;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl]<float, float, float, IntPtr> _create;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, void> _destroy;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, void> _reset;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, float, void> _setPeriod;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, float, float, float, float, float, float, void> _update;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, float*, void> _getQuat;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, float*, void> _getMatrix;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => RyurustRuntime.IsActive(_isAvailable);

        private IntPtr _handle;

        static NativeMotionFusion()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_motion_fusion_version");
                    _create = (delegate* unmanaged[Cdecl]<float, float, float, IntPtr>)GetExportPtr(handle, "ryu_motion_filter_create");
                    _destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetExportPtr(handle, "ryu_motion_filter_destroy");
                    _reset = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, void>)GetExportPtr(handle, "ryu_motion_filter_reset");
                    _setPeriod = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, float, void>)GetExportPtr(handle, "ryu_motion_filter_set_sample_period");
                    _update = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, float, float, float, float, float, float, void>)GetExportPtr(handle, "ryu_motion_filter_update");
                    _getQuat = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, float*, void>)GetExportPtr(handle, "ryu_motion_filter_get_quaternion");
                    _getMatrix = (delegate* unmanaged[Cdecl, SuppressGCTransition]<IntPtr, float*, void>)GetExportPtr(handle, "ryu_motion_filter_get_orientation_matrix");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _create != null
                        && _destroy != null
                        && _reset != null
                        && _setPeriod != null
                        && _update != null
                        && _getQuat != null
                        && _getMatrix != null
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

        public NativeMotionFusion(float samplePeriod, float kp = 1.0f, float ki = 0.0f)
        {
            if (IsAvailable)
            {
                _handle = _create(samplePeriod, kp, ki);
            }

            if (_handle == IntPtr.Zero)
            {
                GC.SuppressFinalize(this);
            }
        }

        public void SetSamplePeriod(float period)
        {
            if (_handle != IntPtr.Zero && IsAvailable)
            {
                _setPeriod(_handle, period);
                GC.KeepAlive(this);
            }
        }

        public void Reset()
        {
            if (_handle != IntPtr.Zero && IsAvailable)
            {
                _reset(_handle);
                GC.KeepAlive(this);
            }
        }

        public void Update(float ax, float ay, float az, float gx, float gy, float gz)
        {
            if (_handle != IntPtr.Zero && IsAvailable)
            {
                if (RyurustRuntime.StatsEnabled)
                {
                    RyurustRuntime.RecordCall(_runtimeId);
                }

                _update(_handle, ax, ay, az, gx, gy, gz);
                GC.KeepAlive(this);
            }
        }

        public void GetQuaternion(out float x, out float y, out float z, out float w)
        {
            x = 0; y = 0; z = 0; w = 1;
            if (_handle != IntPtr.Zero && IsAvailable)
            {
                float* q = stackalloc float[4];
                _getQuat(_handle, q);
                x = q[0];
                y = q[1];
                z = q[2];
                w = q[3];
                GC.KeepAlive(this);
            }
        }

        public bool TryGetOrientationMatrix(Span<float> matrix9)
        {
            if (_handle != IntPtr.Zero && IsAvailable && matrix9.Length >= 9)
            {
                fixed (float* pM = matrix9)
                {
                    _getMatrix(_handle, pM);
                    GC.KeepAlive(this);
                    return true;
                }
            }
            return false;
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero)
            {
                _destroy(_handle);
                _handle = IntPtr.Zero;
                GC.SuppressFinalize(this);
            }
        }

        ~NativeMotionFusion()
        {
            if (_handle != IntPtr.Zero && _destroy != null)
            {
                _destroy(_handle);
                _handle = IntPtr.Zero;
            }
        }
    }
}
