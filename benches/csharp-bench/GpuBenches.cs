using Ryujinx.Common;
using Ryujinx.Graphics.Device;
using Ryujinx.Graphics.GAL;
using Ryujinx.Graphics.GAL.Multithreading;
using Ryujinx.Graphics.GAL.Multithreading.Model;
using Ryujinx.Graphics.Gpu.Engine.GPFifo;
using Ryujinx.Graphics.Gpu.Engine.MME;
using Ryujinx.Graphics.Gpu.Shader.DiskCache;
using Ryujinx.Graphics.Shader;
using Ryujinx.Graphics.Vulkan;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace RyurustBench
{
    public static class GpuBenches
    {
        private sealed class RecordingDeviceState : IDeviceState
        {
            public readonly List<(int Offset, int Value)> Writes = [];
            public int Read(int offset) => 0;
            public void Write(int offset, int value) => Writes.Add((offset, value));
        }

        public static void RunGpFifo(List<BenchCaseResult> results)
        {
            int[] cmds = new int[128];
            for (int i = 0; i < cmds.Length; i += 2)
            {
                // CompressedMethod: SecOp=ImmdDataMethod (4), Subchannel=0, Method=0x100+i, ImmdData=i
                cmds[i] = (4 << 29) | (1 << 16) | (0x100 + i);
                cmds[i + 1] = i * 7;
            }
            // IncMethod header with 16 words
            cmds[0] = (1 << 29) | (16 << 16) | 0x200;

            NativeGpfifoParsedMethodV2[] outBuf = new NativeGpfifoParsedMethodV2[256];
            NativeGpfifoState nState = default;
            bool ok = NativeGpuGpFifo.TryParseChunkV2(0x10000, cmds, ref nState, outBuf, out int count, out int consumed);

            // C# scalar header decode equivalent
            int ScalarDecode(ReadOnlySpan<int> buf)
            {
                int m = 0, mc = 0;
                bool nonInc = false, incOnce = false;
                int emitted = 0;
                for (int idx = 0; idx < buf.Length; idx++)
                {
                    int w = buf[idx];
                    if (mc != 0)
                    {
                        emitted++;
                        if (!nonInc) m++;
                        if (incOnce) nonInc = true;
                        mc--;
                    }
                    else
                    {
                        var meth = Unsafe.As<int, CompressedMethod>(ref w);
                        if (meth.SecOp == SecOp.ImmdDataMethod) emitted++;
                        else if (meth.SecOp is SecOp.IncMethod or SecOp.NonIncMethod or SecOp.OneInc)
                        {
                            m = meth.MethodAddress;
                            mc = meth.MethodCount;
                            incOnce = meth.SecOp == SecOp.OneInc;
                            nonInc = meth.SecOp == SecOp.NonIncMethod;
                        }
                    }
                }
                return emitted;
            }

            int scalarCount = ScalarDecode(cmds);
            bool parity = ok && consumed == cmds.Length && count == scalarCount;

            var (_, csNs) = BenchRunner.Measure(() => BenchRunner.Consume(ScalarDecode(cmds)), 20000);
            var (_, rsNs) = BenchRunner.Measure(() =>
            {
                NativeGpfifoState s = default;
                NativeGpuGpFifo.TryParseChunkV2(0x10000, cmds, ref s, outBuf, out _, out _);
            }, 20000);
            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-gpu-gpfifo", "ParseChunkV2 128 words", parity, parity ? $"{count} calls" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }

        public static void RunTegraMme(List<BenchCaseResult> results)
        {
            // MME macro:
            // inst 0: Fetch parameter -> MoveAndSetMaddr (asgOp=2 -> 0x20), srcA=R1(0<<11), op=AddImm(1)
            // inst 1: Branch / Exit with delay slot: Wait — let's run standard ALU+Send:
            //   op0 = AluReg Add, dest=R2, asg=MoveAndSetMaddr(2): (2<<4) | (2<<8) | (1<<11)
            //   op1 = Exit (bit 7 = 0x80), FetchAndSend(3<<4), op=AddImm(1)
            //   op2 = delay slot nop (AddImm 1)
            int[] code =
            [
                (2 << 4) | (2 << 8) | (1 << 11) | 1,
                0x80 | (3 << 4) | 1,
                (1 << 4) | 1,
                (1 << 4) | 1,
            ];

            var stateCs = new RecordingDeviceState();
            var stateRs = new RecordingDeviceState();
            var mmeCs = new MacroInterpreter();
            var mmeRs = new MacroInterpreter();

            mmeCs.Fifo.Enqueue(new FifoWord(42, 0));
            mmeRs.Fifo.Enqueue(new FifoWord(42, 0));

            RyurustRuntime.BypassNative = true;
            mmeCs.Execute(code, stateCs, 0x300);
            RyurustRuntime.BypassNative = false;
            mmeRs.Execute(code, stateRs, 0x300);

            bool parity = stateCs.Writes.Count == stateRs.Writes.Count && mmeCs.Fifo.Count == mmeRs.Fifo.Count;
            if (parity)
            {
                for (int i = 0; i < stateCs.Writes.Count; i++)
                {
                    if (stateCs.Writes[i] != stateRs.Writes[i]) parity = false;
                }
            }

            RyurustRuntime.BypassNative = true;
            var (_, csNs) = BenchRunner.Measure(() =>
            {
                stateCs.Writes.Clear();
                mmeCs.Fifo.Enqueue(new FifoWord(42, 0));
                mmeCs.Execute(code, stateCs, 0x300);
            }, 20000);
            RyurustRuntime.BypassNative = false;
            var (_, rsNs) = BenchRunner.Measure(() =>
            {
                stateRs.Writes.Clear();
                mmeRs.Fifo.Enqueue(new FifoWord(42, 0));
                mmeRs.Execute(code, stateRs, 0x300);
            }, 20000);

            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-tegra-mme", "MME Macro Execute", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }

        public static void RunMaxwellState(List<BenchCaseResult> results)
        {
            PipelineUid a = default, b = default;
            a.Id0 = 0x123456789ABCDEF0UL;
            a.Id5 = 4UL << 38 | 2UL << 46; // 4 attrs, 2 bindings
            a.Id6 = 2UL << 8 | 1UL << 63;  // 2 attachments + depth
            a.VertexAttributeDescriptions[0] = new() { Binding = 0, Location = 0, Offset = 0 };
            a.ColorBlendAttachmentState[0] = new() { BlendEnable = 1 };
            a.AttachmentFormats[0] = Silk.NET.Vulkan.Format.R8G8B8A8Unorm;
            b = a;

            RyurustRuntime.BypassNative = true;
            bool csEq = a.Equals(ref b);
            int csHash = a.GetHashCode();
            RyurustRuntime.BypassNative = false;
            bool rsEq = a.Equals(ref b);
            int rsHash = a.GetHashCode();

            PipelineUid c = a;
            c.AttachmentFormats[1] = Silk.NET.Vulkan.Format.D32Sfloat;
            bool csNeq, rsNeq;
            RyurustRuntime.BypassNative = true;
            csNeq = !a.Equals(ref c);
            RyurustRuntime.BypassNative = false;
            rsNeq = !a.Equals(ref c);

            bool parity = csEq && rsEq && csNeq && rsNeq && csHash != 0 && rsHash != 0 && rsHash != c.GetHashCode();

            // Benchmark bulk Maxwell 3D register shadow state scanning (14,336 bytes / 3,584 registers).
            const int regCount = 3584;
            const int stateBytes = regCount * 4;
            byte[] current = new byte[stateBytes];
            byte[] shadow = new byte[stateBytes];
            byte[] regGroup = new byte[regCount];
            IntPtr tracker = NativeMaxwellState.CreateTracker();
            bool trackerParity = tracker != IntPtr.Zero;

            for (int g = 0; g < 64; g++)
            {
                uint startReg = (uint)(g * 56);
                NativeMaxwellState.MapRange(tracker, startReg * 4, 56 * 4, (byte)g);
                for (int r = 0; r < 56; r++)
                {
                    regGroup[startReg + r] = (byte)(g + 1);
                }
            }

            // Flip 4 scattered registers across 4 distinct groups.
            current[16] = 1;
            current[512] = 2;
            current[4096] = 3;
            current[12000] = 4;

            ulong csMask = ScanChangesCSharp(current, shadow, regGroup);
            NativeMaxwellState.ClearDirty(tracker, ulong.MaxValue);
            ulong rsMask = NativeMaxwellState.ScanChanges(tracker, current, shadow);
            trackerParity &= csMask == rsMask && rsMask != 0;

            var (_, csScanNs) = BenchRunner.Measure(() => BenchRunner.Consume(ScanChangesCSharp(current, shadow, regGroup)), 2000);
            var (_, rsScanNs) = BenchRunner.Measure(() =>
            {
                NativeMaxwellState.ClearDirty(tracker, ulong.MaxValue);
                BenchRunner.Consume(NativeMaxwellState.ScanChanges(tracker, current, shadow));
            }, 2000);
            NativeMaxwellState.DestroyTracker(tracker);

            double spScan = csScanNs / Math.Max(1.0, rsScanNs);
            results.Add(new("ryu-maxwell-state", "PipelineUid Equals parity", parity, parity ? "exact" : "mismatch", 0, 0, 1.0, parity ? "keep" : "fail"));
            results.Add(new("ryu-maxwell-state", "ScanChanges 14KB regs", trackerParity, trackerParity ? $"mask=0x{rsMask:X}" : "mismatch", csScanNs, rsScanNs, spScan, spScan > 1.05 ? "keep" : "disable"));
        }

        private static ulong ScanChangesCSharp(ReadOnlySpan<byte> current, ReadOnlySpan<byte> shadow, ReadOnlySpan<byte> regGroup)
        {
            ulong mask = 0;
            ReadOnlySpan<uint> curU32 = MemoryMarshal.Cast<byte, uint>(current);
            ReadOnlySpan<uint> shadU32 = MemoryMarshal.Cast<byte, uint>(shadow);
            for (int i = 0; i < curU32.Length; i++)
            {
                if (curU32[i] != shadU32[i])
                {
                    byte grp = regGroup[i];
                    if (grp != 0)
                    {
                        mask |= 1UL << (grp - 1);
                    }
                }
            }
            return mask;
        }

        public static void RunVulkanDescriptors(List<BenchCaseResult> results)
        {
            IntPtr state = NativeVulkanDescriptors.Create();
            bool parity = state != IntPtr.Zero;
            var shadow = new (ulong h, ulong o, ulong r)[32];
            uint[] dirtyIdx = new uint[32];
            var outInfos = new NativeVulkanDescriptors.NativeDescriptorBufferInfo[32];

            for (uint i = 0; i < 32; i++)
            {
                bool csDirty = shadow[i].h != (i + 1) || shadow[i].o != i * 64 || shadow[i].r != 256;
                shadow[i] = (i + 1, i * 64, 256);
                bool rsDirty = NativeVulkanDescriptors.UpdateBuffer(state, NativeVulkanDescriptors.SetUniform, i, i + 1, i * 64, 256);
                parity &= (csDirty == rsDirty);
            }

            var (_, csNs) = BenchRunner.Measure(() =>
            {
                int d = 0;
                for (uint i = 0; i < 32; i++)
                {
                    if (shadow[i].h != (i + 1) || shadow[i].o != i * 64 || shadow[i].r != 256)
                    {
                        shadow[i] = (i + 1, i * 64, 256);
                        d++;
                    }
                }
                BenchRunner.Consume(d);
            }, 30000);

            var (_, rsNs) = BenchRunner.Measure(() =>
            {
                for (uint i = 0; i < 32; i++)
                {
                    NativeVulkanDescriptors.UpdateBuffer(state, NativeVulkanDescriptors.SetUniform, i, i + 1, i * 64, 256);
                }
                NativeVulkanDescriptors.FilterRedundantBuffers(state, NativeVulkanDescriptors.SetUniform, dirtyIdx, outInfos, out _);
            }, 30000);

            NativeVulkanDescriptors.Destroy(state);
            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-vulkan-descriptors", "32-binding dirty check", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }

        public static void RunGalQueue(List<BenchCaseResult> results)
        {
            int[] data = new int[64];
            for (int i = 0; i < data.Length; i++) data[i] = i + 1;

            RyurustRuntime.BypassNative = true;
            var poolCs = new CircularSpanPool(null, 1024 * 1024);
            var rCs = poolCs.Insert<int>(data);
            var gCs = poolCs.Get<int>(data.Length);
            bool parityCs = gCs.SequenceEqual(data);
            poolCs.Dispose<int>(data.Length);

            RyurustRuntime.BypassNative = false;
            var poolRs = new CircularSpanPool(null, 1024 * 1024);
            var rRs = poolRs.Insert<int>(data);
            var gRs = poolRs.Get<int>(data.Length);
            bool parity = parityCs && gRs.SequenceEqual(data);
            poolRs.Dispose<int>(data.Length);

            var (_, csNs) = BenchRunner.Measure(() =>
            {
                var r = poolCs.Insert<int>(data);
                _ = poolCs.Get<int>(data.Length);
                poolCs.Dispose<int>(data.Length);
                BenchRunner.Consume(r);
            }, 30000);

            var (_, rsNs) = BenchRunner.Measure(() =>
            {
                var r = poolRs.Insert<int>(data);
                _ = poolRs.Get<int>(data.Length);
                poolRs.Dispose<int>(data.Length);
                BenchRunner.Consume(r);
            }, 30000);

            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-gal-queue", "CircularSpanPool 256B", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }

        public static void RunShaderCache(List<BenchCaseResult> results)
        {
            const int entries = 512;
            byte[] toc = new byte[32 + entries * 16];
            uint magic = (byte)'T' | ((byte)'O' << 8) | ((byte)'C' << 16) | ((byte)'G' << 24);
            MemoryMarshal.Write(toc.AsSpan(0, 4), in magic);
            uint ver = 0x00010001u;
            MemoryMarshal.Write(toc.AsSpan(4, 4), in ver);
            for (int i = 0; i < entries; i++)
            {
                var e = new NativeTocGuestEntry { Offset = (uint)(i * 256), CodeSize = 128, Cb1DataSize = 64, Hash = (uint)(i * 2654435761u) };
                MemoryMarshal.Write(toc.AsSpan(32 + i * 16, 16), in e);
            }

            NativeTocGuestEntry[] outEntries = new NativeTocGuestEntry[entries];
            bool ok = NativeShaderCache.TryValidateGuestToc(toc, out _) &&
                      NativeShaderCache.TryParseGuestToc(toc, outEntries, out int count) &&
                      count == entries &&
                      outEntries[entries - 1].Offset == (uint)((entries - 1) * 256);

            using var ms = new MemoryStream(toc);
            var (_, csNs) = BenchRunner.Measure(() =>
            {
                ms.Position = 0;
                using var br = new BinaryReader(ms, System.Text.Encoding.UTF8, leaveOpen: true);
                _ = br.ReadBytes(32);
                uint sum = 0;
                for (int i = 0; i < entries; i++)
                {
                    sum += br.ReadUInt32();
                    br.ReadUInt32();
                    br.ReadUInt32();
                    br.ReadUInt32();
                }
                BenchRunner.Consume(sum);
            }, 2000);

            var (_, rsNs) = BenchRunner.Measure(() =>
            {
                NativeShaderCache.TryValidateGuestToc(toc, out _);
                NativeShaderCache.TryParseGuestToc(toc, outEntries, out _);
            }, 2000);

            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-shader-cache", "Parse Guest TOC 512", ok, ok ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }

        public static void RunShaderTranspiler(List<BenchCaseResult> results)
        {
            byte[] stubShader = new byte[64];
            uint[] outSpv = new uint[1024];
            NativeShaderTranspileOptions opts = default;
            var (_, rsNs) = BenchRunner.Measure(() =>
            {
                NativeShaderTranspiler.TryTranspileBenchmarkOnly(stubShader, opts, outSpv, out _);
            }, 5000);
            results.Add(new("ryu-shader-transpiler", "SPIR-V stub (bench-only)", false, "stub prototype (never live-wired)", 0.0, rsNs, 0.0, "disabled-optimal"));
        }
    }
}
