using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ryujinx.HLE.HOS.Ipc
{
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct NativeIpcBufferDesc
    {
        public ulong Position;
        public ulong Size;
        public byte Flags;
        private fixed byte _padding[7];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeIpcPtrBufferDesc
    {
        public ulong Position;
        public ulong Size;
        public uint Index;
        private uint _padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeIpcRecvListBufferDesc
    {
        public ulong Position;
        public ulong Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct NativeIpcHandleDescriptor
    {
        public uint HasPId;
        private uint _padding;
        public ulong PId;
        public uint CopyCount;
        public uint MoveCount;
        public fixed int CopyHandles[16];
        public fixed int MoveHandles[16];
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct NativeParsedIpcMessage
    {
        public uint MsgType;
        public uint HandleDescEnabled;
        public NativeIpcHandleDescriptor HandleDesc;

        public uint PtrBuffCount;
        private uint _padPtrBuffs;
        public fixed byte PtrBuffs[16 * 24]; // 8-byte aligned to match Rust [IpcPtrBufferDesc; 16]

        public uint SendBuffCount;
        private uint _padSendBuffs;
        public fixed byte SendBuffs[16 * 24]; // 8-byte aligned to match Rust [IpcBufferDesc; 16]

        public uint RecvBuffCount;
        private uint _padRecvBuffs;
        public fixed byte RecvBuffs[16 * 24];

        public uint XchgBuffCount;
        private uint _padXchgBuffs;
        public fixed byte XchgBuffs[16 * 24];

        public uint RawDataOffset;
        public uint RawDataLength;

        public uint RecvListCount;
        private uint _reserved;
        public fixed byte RecvListBuffs[16 * 16]; // 8-byte aligned to match Rust [IpcRecvListBufferDesc; 16]
    }

    public static unsafe class NativeIpcParser
    {
        private const string LibraryName = "ryu_ipc_parser";
        internal const bool DefaultOptimal = true;

        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<uint> _version;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, long, NativeParsedIpcMessage*, int> _parse;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<NativeParsedIpcMessage*, byte*, nuint, long, ulong, byte*, nuint, nuint*, int> _serializeCmif;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<NativeParsedIpcMessage*, byte*, nuint, byte*, nuint, nuint*, int> _serializeTipc;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<NativeParsedIpcMessage*, uint, ulong*, ulong*, int> _getBuffer0x21;
        private static readonly delegate* unmanaged[Cdecl, SuppressGCTransition]<NativeParsedIpcMessage*, uint, ulong*, ulong*, int> _getBuffer0x22;

        private static readonly bool _loaded;
        private static readonly bool _isAvailable;
        private static readonly int _runtimeId;
        private static string _loadedFrom;
        private static string _loadFailure;
        private static readonly List<string> _missingExports = [];

        public static bool IsLoaded => _loaded;
        public static bool IsAvailable => RyurustRuntime.IsActive(_isAvailable);

        static NativeIpcParser()
        {
            uint? version = null;
            try
            {
                IntPtr handle = RyurustRuntime.LoadNativeLibrary(LibraryName, Assembly.GetExecutingAssembly(), out _loadedFrom);
                if (handle != IntPtr.Zero)
                {
                    _version = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint>)GetExportPtr(handle, "ryu_ipc_version");
                    _parse = (delegate* unmanaged[Cdecl, SuppressGCTransition]<byte*, nuint, long, NativeParsedIpcMessage*, int>)GetExportPtr(handle, "ryu_ipc_parse");
                    _serializeCmif = (delegate* unmanaged[Cdecl, SuppressGCTransition]<NativeParsedIpcMessage*, byte*, nuint, long, ulong, byte*, nuint, nuint*, int>)GetExportPtr(handle, "ryu_ipc_serialize_cmif");
                    _serializeTipc = (delegate* unmanaged[Cdecl, SuppressGCTransition]<NativeParsedIpcMessage*, byte*, nuint, byte*, nuint, nuint*, int>)GetExportPtr(handle, "ryu_ipc_serialize_tipc");
                    _getBuffer0x21 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<NativeParsedIpcMessage*, uint, ulong*, ulong*, int>)GetExportPtr(handle, "ryu_ipc_get_buffer_0x21");
                    _getBuffer0x22 = (delegate* unmanaged[Cdecl, SuppressGCTransition]<NativeParsedIpcMessage*, uint, ulong*, ulong*, int>)GetExportPtr(handle, "ryu_ipc_get_buffer_0x22");

                    if (_version != null)
                    {
                        version = _version();
                    }

                    _loaded = _version != null
                        && _parse != null
                        && _serializeCmif != null
                        && _serializeTipc != null
                        && _getBuffer0x21 != null
                        && _getBuffer0x22 != null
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
        public static bool TryParse(ReadOnlySpan<byte> data, long cmdPtr, out NativeParsedIpcMessage parsed)
        {
            if (!IsAvailable || data.Length < 8)
            {
                parsed = default;
                return false;
            }

            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            Unsafe.SkipInit(out parsed);
            fixed (byte* pData = data)
            fixed (NativeParsedIpcMessage* pParsed = &parsed)
            {
                if (_parse(pData, (nuint)data.Length, cmdPtr, pParsed) == 0)
                {
                    return true;
                }
            }

            parsed = default;
            return false;
        }

        public static bool TrySerializeCmif(ref NativeParsedIpcMessage msg, ReadOnlySpan<byte> rawData, long cmdPtr, ulong recvListAddr, Span<byte> output, out int bytesWritten)
        {
            bytesWritten = 0;
            if (!IsAvailable || output.IsEmpty)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            nuint written = 0;
            fixed (NativeParsedIpcMessage* pMsg = &msg)
            fixed (byte* pRaw = rawData)
            fixed (byte* pOut = output)
            {
                if (_serializeCmif(pMsg, pRaw, (nuint)rawData.Length, cmdPtr, recvListAddr, pOut, (nuint)output.Length, &written) == 0)
                {
                    bytesWritten = (int)written;
                    return true;
                }
            }
            return false;
        }

        public static bool TrySerializeTipc(ref NativeParsedIpcMessage msg, ReadOnlySpan<byte> rawData, Span<byte> output, out int bytesWritten)
        {
            bytesWritten = 0;
            if (!IsAvailable || output.IsEmpty)
            {
                return false;
            }

            if (RyurustRuntime.StatsEnabled)
            {
                RyurustRuntime.RecordCall(_runtimeId);
            }

            nuint written = 0;
            fixed (NativeParsedIpcMessage* pMsg = &msg)
            fixed (byte* pRaw = rawData)
            fixed (byte* pOut = output)
            {
                if (_serializeTipc(pMsg, pRaw, (nuint)rawData.Length, pOut, (nuint)output.Length, &written) == 0)
                {
                    bytesWritten = (int)written;
                    return true;
                }
            }
            return false;
        }
    }
}
