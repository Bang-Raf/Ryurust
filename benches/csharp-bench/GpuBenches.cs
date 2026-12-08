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
            const int totalWords = 1024;
            int[] cmds = new int[totalWords];
            int p = 0;
            // FastUbo (0x8e4, NonInc SecOp=3, 64 words)
            cmds[p++] = (3 << 29) | (64 << 16) | 0x8e4;
            for (int i = 0; i < 64; i++) cmds[p++] = 0x1000 + i;
            // FastI2m (0x6d, NonInc SecOp=3, 64 words)
            cmds[p++] = (3 << 29) | (64 << 16) | 0x6d;
            for (int i = 0; i < 64; i++) cmds[p++] = 0x2000 + i;
            // 3x IncMethod bursts (128 words each)
            for (int b = 0; b < 3; b++)
            {
                cmds[p++] = (1 << 29) | (128 << 16) | (0x200 + b * 0x100);
                for (int i = 0; i < 128; i++) cmds[p++] = (b << 12) + i;
            }
            // NonIncMethod burst (128 words)
            cmds[p++] = (3 << 29) | (128 << 16) | 0x580;
            for (int i = 0; i < 128; i++) cmds[p++] = i * 3;
            // OneInc burst (64 words)
            cmds[p++] = (5 << 29) | (64 << 16) | 0x600;
            for (int i = 0; i < 64; i++) cmds[p++] = i * 5;
            // Fill remaining words with SecOp=7 skips and ImmdDataMethod calls
            while (p < totalWords)
            {
                if ((p & 3) == 0) cmds[p++] = (7 << 29);
                else cmds[p++] = (4 << 29) | ((p & 0xFF) << 16) | (0x100 + (p & 0x7F));
            }

            static (int Calls, ulong Hash) ScalarDecodeAndAccumulate(ReadOnlySpan<int> buf)
            {
                int m = 0, mc = 0, sub = 0;
                bool nonInc = false, incOnce = false;
                int emitted = 0;
                ulong hash = 0;
                for (int idx = 0; idx < buf.Length; idx++)
                {
                    int w = buf[idx];
                    if (mc != 0)
                    {
                        if (m == 0x6d && nonInc && sub <= 2)
                        {
                            int consume = Math.Min(mc, buf.Length - idx);
                            hash ^= ((ulong)(uint)consume << 32) ^ (uint)buf[idx];
                            emitted += consume;
                            idx += consume - 1;
                            mc -= consume;
                            continue;
                        }
                        emitted++;
                        bool isLast = mc <= 1;
                        hash = unchecked(hash * 1315423911UL ^ ((ulong)(uint)m << 16) ^ (uint)w ^ (isLast ? 1UL : 0UL));
                        if (!nonInc) m++;
                        if (incOnce) nonInc = true;
                        mc--;
                    }
                    else
                    {
                        var meth = Unsafe.As<int, CompressedMethod>(ref w);
                        int avail = buf.Length - idx;
                        if (meth.MethodAddress == 0x8e4 && meth.MethodCount < avail && meth.SecOp == SecOp.NonIncMethod)
                        {
                            int consume = meth.MethodCount;
                            if (consume > 0) hash ^= ((ulong)(uint)consume << 32) ^ (uint)buf[idx + 1];
                            emitted += consume;
                            idx += consume;
                            continue;
                        }
                        if (meth.SecOp == SecOp.ImmdDataMethod)
                        {
                            emitted++;
                            hash = unchecked(hash * 1315423911UL ^ ((ulong)(uint)meth.MethodAddress << 16) ^ (uint)meth.ImmdData ^ 1UL);
                        }
                        else if (meth.SecOp is SecOp.IncMethod or SecOp.NonIncMethod or SecOp.OneInc)
                        {
                            m = meth.MethodAddress;
                            sub = meth.MethodSubchannel;
                            mc = meth.MethodCount;
                            incOnce = meth.SecOp == SecOp.OneInc;
                            nonInc = meth.SecOp == SecOp.NonIncMethod;
                        }
                    }
                }
                return (emitted, hash);
            }

            static (int Calls, ulong Hash, int Runs) NativeDecodeAndAccumulate(ReadOnlySpan<int> buf, Span<NativeGpfifoRunEntryV3> runs)
            {
                NativeGpfifoState s = default;
                int idx = 0, emitted = 0, totalRuns = 0;
                ulong hash = 0;
                while (idx < buf.Length)
                {
                    if (!NativeGpuGpFifo.TryParseRunsV3(0x10000UL + (ulong)idx * 4UL, buf[idx..], ref s, runs, out int count, out int consumed) || consumed <= 0)
                    {
                        break;
                    }
                    totalRuns += count;
                    for (int i = 0; i < count; i++)
                    {
                        ref readonly NativeGpfifoRunEntryV3 r = ref runs[i];
                        switch (r.Kind)
                        {
                            case NativeGpfifoRunKind.ImmMethod:
                                emitted++;
                                hash = unchecked(hash * 1315423911UL ^ ((ulong)r.MethodAddress << 16) ^ (uint)r.ImmOrFlags ^ 1UL);
                                break;
                            case NativeGpfifoRunKind.IncrRun:
                            {
                                int wc = (int)r.WordCount;
                                int off = idx + (int)r.WordOffset;
                                int ma = r.MethodAddress;
                                bool endCall = r.ImmOrFlags != 0;
                                emitted += wc;
                                for (int w = 0; w < wc; w++)
                                {
                                    hash = unchecked(hash * 1315423911UL ^ ((ulong)(uint)(ma + w) << 16) ^ (uint)buf[off + w] ^ (endCall && w == wc - 1 ? 1UL : 0UL));
                                }
                                break;
                            }
                            case NativeGpfifoRunKind.NonIncrRun:
                            {
                                int wc = (int)r.WordCount;
                                int off = idx + (int)r.WordOffset;
                                int ma = r.MethodAddress;
                                bool endCall = r.ImmOrFlags != 0;
                                emitted += wc;
                                for (int w = 0; w < wc; w++)
                                {
                                    hash = unchecked(hash * 1315423911UL ^ ((ulong)(uint)ma << 16) ^ (uint)buf[off + w] ^ (endCall && w == wc - 1 ? 1UL : 0UL));
                                }
                                break;
                            }
                            case NativeGpfifoRunKind.FastI2m:
                            case NativeGpfifoRunKind.FastUbo:
                            {
                                int wc = (int)r.WordCount;
                                if (wc > 0) hash ^= ((ulong)(uint)wc << 32) ^ (uint)buf[idx + (int)r.WordOffset];
                                emitted += wc;
                                break;
                            }
                        }
                    }
                    idx += consumed;
                }
                return (emitted, hash, totalRuns);
            }

            var runBuf = new NativeGpfifoRunEntryV3[256];
            var csRes = ScalarDecodeAndAccumulate(cmds);
            var rsRes = NativeDecodeAndAccumulate(cmds, runBuf);
            bool parity = csRes.Calls == rsRes.Calls && csRes.Hash == rsRes.Hash && rsRes.Runs > 0;

            for (int w = 0; w < 2000; w++)
            {
                BenchRunner.Consume(ScalarDecodeAndAccumulate(cmds).Hash);
                BenchRunner.Consume(NativeDecodeAndAccumulate(cmds, runBuf).Hash);
            }

            var (_, cs1) = BenchRunner.Measure(() => BenchRunner.Consume(ScalarDecodeAndAccumulate(cmds).Hash), 5000);
            var (_, rs1) = BenchRunner.Measure(() => BenchRunner.Consume(NativeDecodeAndAccumulate(cmds, runBuf).Hash), 5000);
            var (_, rs2) = BenchRunner.Measure(() => BenchRunner.Consume(NativeDecodeAndAccumulate(cmds, runBuf).Hash), 5000);
            var (_, cs2) = BenchRunner.Measure(() => BenchRunner.Consume(ScalarDecodeAndAccumulate(cmds).Hash), 5000);
            double csMed = 0.5 * (cs1 + cs2);
            double rsMed = 0.5 * (rs1 + rs2);
            double sp = csMed / Math.Max(1.0, rsMed);
            results.Add(new("ryu-gpu-gpfifo", "ParseRunsV3 1024 words", parity, parity ? $"{rsRes.Runs} runs/{rsRes.Calls}w C#=[{cs1:F0},{cs2:F0}] Rs=[{rs1:F0},{rs2:F0}]" : $"mismatch cs={csRes} rs={rsRes}", csMed, rsMed, sp, parity && sp > 1.15 ? "keep" : "disable"));
        }

        public static void RunTegraMme(List<BenchCaseResult> results)
        {
            // Realistic 64K-word (256 KB) macro RAM buffer with a 16-parameter FIFO loop macro.
            int[] code = new int[65536];
            code[0] = 1 | (2 << 4) | (2 << 8) | (1 << 11);                         // R2 = arg0, SetMaddr(arg0)
            code[1] = 1 | (1 << 4) | (3 << 8) | (16 << 14);                        // R3 = 16 (loop count)
            code[2] = 1 | (4 << 8);                                                // R4 = FetchParam()
            code[3] = 1 | (4 << 4) | (4 << 11);                                    // Send(R4)
            code[4] = 1 | (1 << 4) | (3 << 8) | (3 << 11) | ((-1) << 14);          // R3 -= 1
            code[5] = 7 | 0x10 | 0x20 | (3 << 11) | ((-3) << 14);                  // if R3 != 0 jump code[2] (no_delays)
            code[6] = 0x80 | (1 << 4) | 1;                                         // Exit
            code[7] = 1 | (1 << 4);                                                // Delay slot NOP

            var stateCs = new RecordingDeviceState();
            var stateRs = new RecordingDeviceState();
            var mmeCs = new MacroInterpreter();
            var mmeRs = new MacroInterpreter();

            void Enqueue16(MacroInterpreter m)
            {
                for (int i = 0; i < 16; i++) m.Fifo.Enqueue(new FifoWord(0UL, 100 + i));
            }

            Enqueue16(mmeCs);
            Enqueue16(mmeRs);

            RyurustRuntime.BypassNative = true;
            mmeCs.Execute(code, stateCs, 0x1100);
            RyurustRuntime.BypassNative = false;
            mmeRs.Execute(code, stateRs, 0x1100);

            bool parity = stateCs.Writes.Count == 16 &&
                          stateRs.Writes.Count == 16 &&
                          mmeCs.Fifo.Count == mmeRs.Fifo.Count;
            if (parity)
            {
                for (int i = 0; i < stateCs.Writes.Count; i++)
                {
                    if (stateCs.Writes[i] != stateRs.Writes[i]) parity = false;
                }
            }

            // Also verify ReadImmediate (op=5) fallback parity with >= 8 FIFO words so native runs & hits NeedsFallback.
            int[] regCode = [5 | (3 << 4) | (1 << 11) | 0x80, 0, 0, 0];
            stateCs.Writes.Clear();
            stateRs.Writes.Clear();
            mmeCs.Fifo.Clear();
            mmeRs.Fifo.Clear();
            Enqueue16(mmeCs);
            Enqueue16(mmeRs);
            RyurustRuntime.BypassNative = true;
            mmeCs.Execute(regCode, stateCs, 0x10);
            RyurustRuntime.BypassNative = false;
            mmeRs.Execute(regCode, stateRs, 0x10);
            parity &= stateCs.Writes.Count == stateRs.Writes.Count && mmeCs.Fifo.Count == mmeRs.Fifo.Count;
            mmeCs.Fifo.Clear();
            mmeRs.Fifo.Clear();

            for (int w = 0; w < 2000; w++)
            {
                stateCs.Writes.Clear();
                Enqueue16(mmeCs);
                RyurustRuntime.BypassNative = true;
                mmeCs.Execute(code, stateCs, 0x1100);

                stateRs.Writes.Clear();
                Enqueue16(mmeRs);
                RyurustRuntime.BypassNative = false;
                mmeRs.Execute(code, stateRs, 0x1100);
            }

            RyurustRuntime.BypassNative = true;
            var (_, cs1) = BenchRunner.Measure(() => { stateCs.Writes.Clear(); Enqueue16(mmeCs); mmeCs.Execute(code, stateCs, 0x1100); }, 5000);
            RyurustRuntime.BypassNative = false;
            var (_, rs1) = BenchRunner.Measure(() => { stateRs.Writes.Clear(); Enqueue16(mmeRs); mmeRs.Execute(code, stateRs, 0x1100); }, 5000);
            var (_, rs2) = BenchRunner.Measure(() => { stateRs.Writes.Clear(); Enqueue16(mmeRs); mmeRs.Execute(code, stateRs, 0x1100); }, 5000);
            RyurustRuntime.BypassNative = true;
            var (_, cs2) = BenchRunner.Measure(() => { stateCs.Writes.Clear(); Enqueue16(mmeCs); mmeCs.Execute(code, stateCs, 0x1100); }, 5000);
            RyurustRuntime.BypassNative = false;

            double csMed = 0.5 * (cs1 + cs2);
            double rsMed = 0.5 * (rs1 + rs2);
            double sp = csMed / Math.Max(1.0, rsMed);
            results.Add(new("ryu-tegra-mme", "MME Loop Execute 16-param", parity, $"C#=[{cs1:F0},{cs2:F0}] Rs=[{rs1:F0},{rs2:F0}]", csMed, rsMed, sp, parity && sp > 1.15 ? "keep" : "disable"));

            // HLE XXH3-128 table lookup benchmark
            var caps = default(Capabilities);
            RyurustRuntime.BypassNative = true;
            bool hleCs = MacroHLETable.TryGetMacroHLEFunction(code, caps, out var nameCs);
            RyurustRuntime.BypassNative = false;
            bool hleRs = MacroHLETable.TryGetMacroHLEFunction(code, caps, out var nameRs);
            bool hleParity = hleCs == hleRs && nameCs == nameRs;

            for (int w = 0; w < 2000; w++)
            {
                RyurustRuntime.BypassNative = true;
                BenchRunner.Consume(MacroHLETable.TryGetMacroHLEFunction(code, caps, out _));
                RyurustRuntime.BypassNative = false;
                BenchRunner.Consume(MacroHLETable.TryGetMacroHLEFunction(code, caps, out _));
            }

            RyurustRuntime.BypassNative = true;
            var (_, hcs1) = BenchRunner.Measure(() => BenchRunner.Consume(MacroHLETable.TryGetMacroHLEFunction(code, caps, out _)), 5000);
            RyurustRuntime.BypassNative = false;
            var (_, hrs1) = BenchRunner.Measure(() => BenchRunner.Consume(MacroHLETable.TryGetMacroHLEFunction(code, caps, out _)), 5000);
            var (_, hrs2) = BenchRunner.Measure(() => BenchRunner.Consume(MacroHLETable.TryGetMacroHLEFunction(code, caps, out _)), 5000);
            RyurustRuntime.BypassNative = true;
            var (_, hcs2) = BenchRunner.Measure(() => BenchRunner.Consume(MacroHLETable.TryGetMacroHLEFunction(code, caps, out _)), 5000);
            RyurustRuntime.BypassNative = false;

            double hcsMed = 0.5 * (hcs1 + hcs2);
            double hrsMed = 0.5 * (hrs1 + hrs2);
            double hsp = hcsMed / Math.Max(1.0, hrsMed);
            results.Add(new("ryu-tegra-mme", "MME HLE Match 13-entry", hleParity, $"C#=[{hcs1:F0},{hcs2:F0}] Rs=[{hrs1:F0},{hrs2:F0}]", hcsMed, hrsMed, hsp, hleParity && hsp > 1.15 ? "keep" : "disable"));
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
            var srcInfos = new NativeVulkanDescriptors.NativeDescriptorBufferInfo[90];
            for (int i = 0; i < srcInfos.Length; i++)
            {
                srcInfos[i] = new NativeVulkanDescriptors.NativeDescriptorBufferInfo
                {
                    BufferHandle = (ulong)(0x10000 + i * 0x100),
                    Offset = (ulong)(i * 64),
                    Range = 256UL + (ulong)(i * 16),
                };
            }

            NativeVulkanDescriptors.RyuTemplateSegment[] segs =
            [
                new() { Binding = 0, Count = 2 },
                new() { Binding = 5, Count = 1 },
                new() { Binding = 12, Count = 4 },
                new() { Binding = 20, Count = 2 },
                new() { Binding = 28, Count = 3 },
                new() { Binding = 36, Count = 2 },
                new() { Binding = 45, Count = 4 },
                new() { Binding = 56, Count = 2 },
                new() { Binding = 68, Count = 3 },
                new() { Binding = 80, Count = 2 },
            ];

            int totalElems = 0;
            foreach (var s in segs) totalElems += (int)s.Count;
            int totalBytes = totalElems * 24;
            byte[] dstCs = new byte[totalBytes];
            byte[] dstRs = new byte[totalBytes];

            static void PackManaged(ReadOnlySpan<NativeVulkanDescriptors.NativeDescriptorBufferInfo> src, ReadOnlySpan<NativeVulkanDescriptors.RyuTemplateSegment> segs, Span<byte> dst)
            {
                var writer = new DescriptorSetTemplateWriter(dst);
                for (int i = 0; i < segs.Length; i++)
                {
                    writer.Push(src.Slice((int)segs[i].Binding, (int)segs[i].Count));
                }
            }

            PackManaged(srcInfos, segs, dstCs);
            bool ok = NativeVulkanDescriptors.TryPackSegments<NativeVulkanDescriptors.NativeDescriptorBufferInfo>(srcInfos, segs, dstRs, out int written);
            bool parity = ok && written == totalBytes && dstCs.AsSpan().SequenceEqual(dstRs);

            for (int w = 0; w < 200; w++)
            {
                PackManaged(srcInfos, segs, dstCs);
                NativeVulkanDescriptors.TryPackSegments<NativeVulkanDescriptors.NativeDescriptorBufferInfo>(srcInfos, segs, dstRs, out _);
            }

            var (_, cs1) = BenchRunner.Measure(() => PackManaged(srcInfos, segs, dstCs), 20000);
            var (_, rs1) = BenchRunner.Measure(() => NativeVulkanDescriptors.TryPackSegments<NativeVulkanDescriptors.NativeDescriptorBufferInfo>(srcInfos, segs, dstRs, out _), 20000);
            var (_, rs2) = BenchRunner.Measure(() => NativeVulkanDescriptors.TryPackSegments<NativeVulkanDescriptors.NativeDescriptorBufferInfo>(srcInfos, segs, dstRs, out _), 20000);
            var (_, cs2) = BenchRunner.Measure(() => PackManaged(srcInfos, segs, dstCs), 20000);

            double csMed = 0.5 * (cs1 + cs2);
            double rsMed = 0.5 * (rs1 + rs2);
            double sp = csMed / Math.Max(1.0, rsMed);
            results.Add(new("ryu-vulkan-descriptors", "PackSegments 10-seg/25buf", parity, $"C#=[{cs1:F1},{cs2:F1}] Rs=[{rs1:F1},{rs2:F1}]", csMed, rsMed, sp, parity && sp > 1.15 ? "keep" : "disable"));

            // Realistic Switch Maxwell small UBO pack (4 non-contiguous segments, 8 buffers = 192 B).
            // In Optimal mode ShouldUseNativeBufferPack bypasses FFI cleanly to division-free Push<T>.
            NativeVulkanDescriptors.RyuTemplateSegment[] smallSegs =
            [
                new() { Binding = 0, Count = 2 },
                new() { Binding = 3, Count = 2 },
                new() { Binding = 8, Count = 2 },
                new() { Binding = 14, Count = 2 },
            ];
            int smallBytes = 8 * 24;
            byte[] smallCs = new byte[smallBytes];
            byte[] smallRs = new byte[smallBytes];

            static void PackWithPolicy(
                ReadOnlySpan<NativeVulkanDescriptors.NativeDescriptorBufferInfo> src,
                ReadOnlySpan<NativeVulkanDescriptors.RyuTemplateSegment> segs,
                Span<byte> dst,
                int templateBytes)
            {
                if (DescriptorSetUpdater.ShouldUseNativeBufferPack(PipelineBase.UniformSetIndex, segs.Length, templateBytes, RyurustRuntime.Mode) &&
                    NativeVulkanDescriptors.IsAvailable &&
                    NativeVulkanDescriptors.TryPackSegments(src, segs, dst, out _))
                {
                    return;
                }

                PackManaged(src, segs, dst);
            }

            PackManaged(srcInfos, smallSegs, smallCs);
            PackWithPolicy(srcInfos, smallSegs, smallRs, smallBytes);
            bool smallParity = smallCs.AsSpan().SequenceEqual(smallRs);

            for (int w = 0; w < 200; w++)
            {
                PackManaged(srcInfos, smallSegs, smallCs);
                PackWithPolicy(srcInfos, smallSegs, smallRs, smallBytes);
            }

            var (_, scs1) = BenchRunner.Measure(() => PackManaged(srcInfos, smallSegs, smallCs), 20000);
            var (_, srs1) = BenchRunner.Measure(() => PackWithPolicy(srcInfos, smallSegs, smallRs, smallBytes), 20000);
            var (_, srs2) = BenchRunner.Measure(() => PackWithPolicy(srcInfos, smallSegs, smallRs, smallBytes), 20000);
            var (_, scs2) = BenchRunner.Measure(() => PackManaged(srcInfos, smallSegs, smallCs), 20000);
            double sCsMed = 0.5 * (scs1 + scs2);
            double sRsMed = 0.5 * (srs1 + srs2);
            double sSp = sCsMed / Math.Max(1.0, sRsMed);
            results.Add(new("ryu-vulkan-descriptors", "PackSegments 4-seg/8buf", smallParity, $"C#=[{scs1:F1},{scs2:F1}] Mode={RyurustRuntime.Mode} Rs=[{srs1:F1},{srs2:F1}]", sCsMed, sRsMed, sSp, smallParity && sSp >= 0.90 ? "keep-threshold" : "disable"));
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
