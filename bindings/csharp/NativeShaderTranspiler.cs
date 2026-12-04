using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Ryujinx.Graphics.Shader
{
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeShaderTranspileOptions
    {
        public uint Stage;
        public uint ComputeLocalSizeX;
        public uint ComputeLocalSizeY;
        public uint ComputeLocalSizeZ;
        public uint TargetSpirvVersion;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeShaderTranspileResult
    {
        public int Status;
        public uint InstructionCount;
        public uint SpirvWordCount;
        public uint BytesEmitted;
    }

    /// <summary>
    /// Benchmark-only binding for the incomplete <c>ryu_shader_transpiler</c> prototype.
    /// Never wire into live Vulkan paths (<see cref="DefaultOptimal"/> is always false).
    /// </summary>
    public static unsafe class NativeShaderTranspiler
    {
        private const string LibraryName = "ryu_shader_transpiler";
        internal const bool DefaultOptimal = false;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl]<byte*, nuint, NativeShaderTranspileOptions*, uint*, nuint, NativeShaderTranspileResult*, int> _transpile;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, nuint*, int> _disassemble;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => _isAvailable && !RyurustRuntime.BypassNative;

        static NativeShaderTranspiler()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_shader_transpiler_version");
                    _transpile = (delegate* unmanaged[Cdecl]<byte*, nuint, NativeShaderTranspileOptions*, uint*, nuint, NativeShaderTranspileResult*, int>)GetExportPtr(handle, "ryu_shader_transpile_maxwell_to_spirv");
                    _disassemble = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, nuint*, int>)GetExportPtr(handle, "ryu_shader_disassemble_maxwell");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _transpile != null
                        && _disassemble != null
                        && version >= 0x00010000;
                }
            }
            catch (Exception e)
            {
                _loaded = false;
                _loadFailure = e.Message;
            }

            _isAvailable = _loaded && RyurustRuntime.IsEnabled(LibraryName, DefaultOptimal);
            _runtimeId = RyurustRuntime.RegisterLibrary(LibraryName, _loaded, DefaultOptimal, "benchmark-only (incomplete SPIR-V)");
            RyurustRuntime.LogLoadResult(LibraryName, version, _loadedFrom, _loadFailure, _missingExports, _loaded, _isAvailable);
        }

        private static IntPtr GetExportPtr(IntPtr handle, string name) => RyurustRuntime.GetExportPtr(handle, name, _missingExports);

        public static bool TryTranspileBenchmarkOnly(
            ReadOnlySpan<byte> code,
            in NativeShaderTranspileOptions options,
            Span<uint> outSpirv,
            out NativeShaderTranspileResult result)
        {
            result = default;
            if (!_loaded || code.IsEmpty || outSpirv.IsEmpty) return false;
            if (RyurustRuntime.StatsEnabled) RyurustRuntime.RecordCall(_runtimeId);
            NativeShaderTranspileOptions opts = options;
            fixed (byte* pCode = code)
            fixed (uint* pOut = outSpirv)
            fixed (NativeShaderTranspileResult* pRes = &result)
            {
                return _transpile(pCode, (nuint)code.Length, &opts, pOut, (nuint)outSpirv.Length, pRes) == 0;
            }
        }

        public static bool TryDisassembleCount(ReadOnlySpan<byte> code, out int instructionCount)
        {
            instructionCount = 0;
            if (!_loaded || code.IsEmpty) return false;
            nuint cnt = 0;
            fixed (byte* pCode = code)
            {
                if (_disassemble(pCode, (nuint)code.Length, &cnt) == 0)
                {
                    instructionCount = (int)cnt;
                    return true;
                }
            }
            return false;
        }
    }
}
