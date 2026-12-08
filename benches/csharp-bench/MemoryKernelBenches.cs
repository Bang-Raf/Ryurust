using Ryujinx.Common;
using Ryujinx.Common.Collections;
using Ryujinx.Graphics.Device;
using Ryujinx.Graphics.Host1x;
using Ryujinx.HLE.HOS.Ipc;
using Ryujinx.HLE.HOS.Kernel.Threading;
using Ryujinx.HLE.HOS.Services.SurfaceFlinger;
using Ryujinx.Memory;
using Ryujinx.Memory.Range;
using Ryujinx.Memory.Tracking;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace RyurustBench
{
    public static class MemoryKernelBenches
    {
        private sealed class FakeSyncMgr : ISynchronizationManager
        {
            public uint Count;
            public uint IncrementSyncpoint(uint id) => ++Count;
            public uint GetSyncpointValue(uint id) => Count;
            public bool WaitOnSyncpoint(uint id, uint threshold, TimeSpan timeout) => false;
        }

        public static void RunHost1xSyncpoint(List<BenchCaseResult> results)
        {
            var mgrCs = new FakeSyncMgr();
            var mgrRs = new FakeSyncMgr();
            RyurustRuntime.BypassNative = true;
            var sCs = new SyncptIncrManager(mgrCs);
            RyurustRuntime.BypassNative = false;
            var sRs = new SyncptIncrManager(mgrRs);

            uint h1 = sCs.IncrementWhenDone(ClassId.Gr3d, 1);
            sCs.Increment(1);
            sCs.SignalDone(h1);
            uint h2 = sRs.IncrementWhenDone(ClassId.Gr3d, 1);
            sRs.Increment(1);
            sRs.SignalDone(h2);
            bool parity = mgrCs.Count == 2 && mgrRs.Count == 2;

            var (_, csNs) = BenchRunner.Measure(() =>
            {
                for (int i = 0; i < 32; i++)
                {
                    uint h = sCs.IncrementWhenDone(ClassId.Gr3d, 1);
                    sCs.SignalDone(h);
                }
            }, 2000);
            var (_, rsNs) = BenchRunner.Measure(() =>
            {
                for (int i = 0; i < 32; i++)
                {
                    uint h = sRs.IncrementWhenDone(ClassId.Gr3d, 1);
                    sRs.SignalDone(h);
                }
            }, 2000);

            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-host1x-syncpoint", "SyncptIncr x32", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }

        public static void RunIntervalTree(List<BenchCaseResult> results)
        {
            RyurustRuntime.BypassNative = true;
            var csTree = new IntervalTree<ulong, ulong>();
            RyurustRuntime.BypassNative = false;
            var rsTree = new IntervalTree<ulong, ulong>();

            for (ulong i = 0; i < 500; i++)
            {
                csTree.Add(i * 0x1000, i * 0x1000 + 0x1800, i + 1);
                rsTree.Add(i * 0x1000, i * 0x1000 + 0x1800, i + 1);
            }

            ulong[] csOut = new ulong[64];
            ulong[] rsOut = new ulong[64];
            int csHit = csTree.Get(0x50000, 0x55000, ref csOut);
            int rsHit = rsTree.Get(0x50000, 0x55000, ref rsOut);
            bool parity = csHit == rsHit && csHit > 0 && csOut.AsSpan(0, csHit).SequenceEqual(rsOut.AsSpan(0, rsHit));

            // Test exact start lookup (including duplicate keys & large overlap sets > 32 items)
            csTree.Add(0x50000, 0x51800, 9999);
            rsTree.Add(0x50000, 0x51800, 9999);
            int csByStart = csTree.Get(0x50000, ref csOut);
            int rsByStart = rsTree.Get(0x50000, ref rsOut);
            parity &= csByStart == rsByStart && csByStart == 2 && csOut.AsSpan(0, csByStart).SequenceEqual(rsOut.AsSpan(0, rsByStart));

            int csBigHit = csTree.Get(0x10000, 0x38000, ref csOut);
            int rsBigHit = rsTree.Get(0x10000, 0x38000, ref rsOut);
            parity &= csBigHit == rsBigHit && csBigHit > 32 && csOut.AsSpan(0, csBigHit).SequenceEqual(rsOut.AsSpan(0, rsBigHit));

            csTree.Remove(0x50000, 9999);
            rsTree.Remove(0x50000, 9999);

            // Warm Tier-1 JIT before counterbalanced ABBA
            for (int w = 0; w < 500; w++)
            {
                BenchRunner.Consume(csTree.Get(0x50000, 0x55000, ref csOut));
                BenchRunner.Consume(rsTree.Get(0x50000, 0x55000, ref rsOut));
            }

            var (_, cs1) = BenchRunner.Measure(() => BenchRunner.Consume(csTree.Get(0x50000, 0x55000, ref csOut)), 20000);
            var (_, rs1) = BenchRunner.Measure(() => BenchRunner.Consume(rsTree.Get(0x50000, 0x55000, ref rsOut)), 20000);
            var (_, rs2) = BenchRunner.Measure(() => BenchRunner.Consume(rsTree.Get(0x50000, 0x55000, ref rsOut)), 20000);
            var (_, cs2) = BenchRunner.Measure(() => BenchRunner.Consume(csTree.Get(0x50000, 0x55000, ref csOut)), 20000);
            double csNs = 0.5 * (cs1 + cs2);
            double rsNs = 0.5 * (rs1 + rs2);
            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-interval-tree", "Query 500-node tree", parity, parity ? $"{csHit} overlaps C#=[{cs1:F0},{cs2:F0}] Rs=[{rs1:F0},{rs2:F0}]" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }

        public static void RunMemoryPageTable(List<BenchCaseResult> results)
        {
            RyurustRuntime.BypassNative = true;
            var csPt = new PageTable<ulong>();
            RyurustRuntime.BypassNative = false;
            var rsPt = new PageTable<ulong>();

            for (ulong i = 0; i < 512; i++)
            {
                ulong va = 0x1000_0000UL + i * 0x1000;
                csPt.Map(va, i + 0xBEEF);
                rsPt.Map(va, i + 0xBEEF);
            }

            bool parity = true;
            for (ulong i = 0; i < 512; i++)
            {
                ulong va = 0x1000_0000UL + i * 0x1000;
                if (csPt.Read(va) != rsPt.Read(va)) parity = false;
            }

            // Inline IsRangeNonZero / IsContiguous edge-case & L3 boundary parity against Rust FFI
            IntPtr ptHandle = NativeMemoryPageTable.Create();
            unsafe
            {
                nint* ptL0 = NativeMemoryPageTable.GetL0Ptr(ptHandle);
                NativeMemoryPageTable.MapRange(ptHandle, 0x100FF_C000UL, 16 * 4096UL, 0x8000_0000UL);
                ulong[] testCounts = [0, 1, 2, 16, 64, 128];
                foreach (ulong cnt in testCounts)
                {
                    if (NativeMemoryPageTable.IsRangeNonZero(ptHandle, 0x100FF_C000UL, cnt) != NativeMemoryPageTable.IsRangeNonZeroInline(ptL0, 0x100FF_C000UL, cnt) ||
                        NativeMemoryPageTable.IsContiguous(ptHandle, 0x100FF_C000UL, cnt) != NativeMemoryPageTable.IsContiguousInline(ptL0, 0x100FF_C000UL, cnt))
                    {
                        parity = false;
                    }
                }
                // Punch 1-page hole across L3 boundary (page 511->512)
                NativeMemoryPageTable.Unmap(ptHandle, 0x10100_0000UL);
                if (NativeMemoryPageTable.IsRangeNonZeroInline(ptL0, 0x100FF_C000UL, 16) ||
                    NativeMemoryPageTable.IsContiguousInline(ptL0, 0x100FF_C000UL, 16) ||
                    NativeMemoryPageTable.IsContiguousInline(ptL0, 0x100FF_F000UL, 3) ||
                    !NativeMemoryPageTable.IsContiguousInline(ptL0, 0x100FF_C000UL, 4))
                {
                    parity = false;
                }
            }
            NativeMemoryPageTable.Destroy(ptHandle);

            Action csReadAct = () =>
            {
                ulong sum = 0;
                for (ulong i = 0; i < 256; i++) sum += csPt.Read(0x1000_0000UL + i * 0x1000);
                BenchRunner.Consume(sum);
            };
            Action rsReadAct = () =>
            {
                ulong sum = 0;
                for (ulong i = 0; i < 256; i++) sum += rsPt.Read(0x1000_0000UL + i * 0x1000);
                BenchRunner.Consume(sum);
            };

            for (int w = 0; w < 1000; w++)
            {
                csReadAct();
                rsReadAct();
            }
            System.Threading.Thread.Sleep(50);
            for (int w = 0; w < 500; w++)
            {
                csReadAct();
                rsReadAct();
            }

            var (_, rCs1) = BenchRunner.Measure(csReadAct, 5000);
            var (_, rRs1) = BenchRunner.Measure(rsReadAct, 5000);
            var (_, rRs2) = BenchRunner.Measure(rsReadAct, 5000);
            var (_, rCs2) = BenchRunner.Measure(csReadAct, 5000);
            double csNs = 0.5 * (rCs1 + rCs2);
            double rsNs = 0.5 * (rRs1 + rRs2);

            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-memory-pagetable", "Read 256 VAs", parity, parity ? $"exact C#=[{rCs1:F0},{rCs2:F0}] Rs=[{rRs1:F0},{rRs2:F0}]" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));

            // ABBA end-to-end AddressSpaceManager test: 16 MiB (4096 pages) in 8 physical chunks.
            const ulong totalSize = 16UL * 1024 * 1024;
            const ulong chunkSize = 2UL * 1024 * 1024;
            using var backing = new MemoryBlock(totalSize + 64 * 4096);
            RyurustRuntime.BypassNative = true;
            var csAs = new AddressSpaceManager(backing, 1UL << 36);
            RyurustRuntime.BypassNative = false;
            var rsAs = new AddressSpaceManager(backing, 1UL << 36);

            void MapChunked(AddressSpaceManager mgr)
            {
                for (ulong c = 0; c < 8; c++)
                {
                    ulong va = 0x2000_0000UL + c * chunkSize;
                    // Interleave physical offsets to force 8 non-contiguous runs.
                    ulong pa = ((7 - c) * chunkSize) + c * 4096;
                    mgr.Map(va, pa, chunkSize, MemoryMapFlags.None);
                }
            }

            MapChunked(csAs);
            MapChunked(rsAs);

            var csRegions = csAs.GetHostRegions(0x2000_0000UL, totalSize).ToArray();
            var rsRegions = rsAs.GetHostRegions(0x2000_0000UL, totalSize).ToArray();
            bool rangeParity = csAs.IsRangeMapped(0x2000_0000UL, totalSize) == rsAs.IsRangeMapped(0x2000_0000UL, totalSize)
                && csRegions.Length == 8
                && csRegions.Length == rsRegions.Length;
            for (int r = 0; r < Math.Min(csRegions.Length, rsRegions.Length); r++)
            {
                if (csRegions[r].Address != rsRegions[r].Address || csRegions[r].Size != rsRegions[r].Size)
                {
                    rangeParity = false;
                }
            }

            // Unmap 1 page to verify hole detection matches.
            csAs.Unmap(0x2000_0000UL + 4096 * 123, 4096);
            rsAs.Unmap(0x2000_0000UL + 4096 * 123, 4096);
            if (csAs.IsRangeMapped(0x2000_0000UL, totalSize) || rsAs.IsRangeMapped(0x2000_0000UL, totalSize))
            {
                rangeParity = false;
            }
            csAs.Unmap(0x2000_0000UL, totalSize);
            rsAs.Unmap(0x2000_0000UL, totalSize);

            MapChunked(csAs);
            MapChunked(rsAs);

            static double Median(double a, double b) => 0.5 * (a + b);
            static void RecordAbba(List<BenchCaseResult> list, string name, bool ok, Action csAct, Action rsAct)
            {
                // Pre-promote both C# and Rust delegates to Tier-1 JIT before A1/B1/B2/A2 timing.
                for (int w = 0; w < 500; w++)
                {
                    csAct();
                    rsAct();
                }

                // ABBA: C#1 -> Rust1 -> Rust2 -> C#2
                var (_, cs1) = BenchRunner.Measure(csAct, 150);
                var (_, rs1) = BenchRunner.Measure(rsAct, 150);
                var (_, rs2) = BenchRunner.Measure(rsAct, 150);
                var (_, cs2) = BenchRunner.Measure(csAct, 150);
                double csMed = Median(cs1, cs2);
                double rsMed = Median(rs1, rs2);
                double ratio = csMed / Math.Max(1.0, rsMed);
                bool strict = Math.Max(rs1, rs2) < Math.Min(cs1, cs2) && ratio >= 1.20;
                string detail = $"ABBA C#=[{cs1:F0},{cs2:F0}] Rs=[{rs1:F0},{rs2:F0}] nonOverlap={strict}";
                list.Add(new("ryu-memory-pagetable", name, ok, detail, csMed, rsMed, ratio, strict ? "keep" : "fail"));
            }

            RecordAbba(results, "Map+Unmap 16MiB", rangeParity,
                () => { csAs.Map(0x4000_0000UL, 0, totalSize, MemoryMapFlags.None); csAs.Unmap(0x4000_0000UL, totalSize); },
                () => { rsAs.Map(0x4000_0000UL, 0, totalSize, MemoryMapFlags.None); rsAs.Unmap(0x4000_0000UL, totalSize); });

            RecordAbba(results, "IsRangeMapped 16MiB", rangeParity,
                () => BenchRunner.Consume(csAs.IsRangeMapped(0x2000_0000UL, totalSize) ? 1UL : 0UL),
                () => BenchRunner.Consume(rsAs.IsRangeMapped(0x2000_0000UL, totalSize) ? 1UL : 0UL));

            RecordAbba(results, "CoalesceRegions 16MiB", rangeParity,
                () =>
                {
                    ulong sum = 0;
                    foreach (var reg in csAs.GetHostRegions(0x2000_0000UL, totalSize)) sum += reg.Size;
                    BenchRunner.Consume(sum);
                },
                () =>
                {
                    ulong sum = 0;
                    foreach (var reg in rsAs.GetHostRegions(0x2000_0000UL, totalSize)) sum += reg.Size;
                    BenchRunner.Consume(sum);
                });
        }

        public static void RunMemoryTracking(List<BenchCaseResult> results)
        {
            RyurustRuntime.BypassNative = true;
            var csBm = new ConcurrentBitmap(4096, false);
            RyurustRuntime.BypassNative = false;
            var rsBm = new ConcurrentBitmap(4096, false);

            csBm.Set(1024, true);
            rsBm.Set(1024, true);
            bool parity = csBm.IsSet(1000, 2000) == rsBm.IsSet(1000, 2000)
                       && csBm.IsSet(0, 500) == rsBm.IsSet(0, 500)
                       && csBm.AnySet() == rsBm.AnySet();

            var (_, csNs) = BenchRunner.Measure(() =>
            {
                BenchRunner.Consume(csBm.IsSet(100, 3900));
            }, 50000);
            var (_, rsNs) = BenchRunner.Measure(() =>
            {
                BenchRunner.Consume(rsBm.IsSet(100, 3900));
            }, 50000);

            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-memory-tracking", "ConcurrentBitmap IsSetRange", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }

        public static void RunKernelScheduler(List<BenchCaseResult> results)
        {
            IntPtr sched = NativeKernelScheduler.Create();
            bool parity = sched != IntPtr.Zero;
            NativeKernelScheduler.Schedule(sched, 32, 0, 101);
            NativeKernelScheduler.Schedule(sched, 16, 0, 202);
            parity &= NativeKernelScheduler.FirstScheduled(sched, 0) == 202;
            NativeKernelScheduler.Unschedule(sched, 16, 0, 202);
            parity &= NativeKernelScheduler.FirstScheduled(sched, 0) == 101;
            NativeKernelScheduler.Unschedule(sched, 32, 0, 101);

            var csQueues = new LinkedList<ulong>[64];
            for (int i = 0; i < 64; i++) csQueues[i] = new LinkedList<ulong>();
            long csMask = 0;

            var (_, csNs) = BenchRunner.Measure(() =>
            {
                var node = csQueues[32].AddLast(101);
                csMask |= 1L << 32;
                int p = System.Numerics.BitOperations.TrailingZeroCount(csMask);
                BenchRunner.Consume(csQueues[p].First?.Value ?? 0);
                csQueues[32].Remove(node);
                if (csQueues[32].Count == 0) csMask &= ~(1L << 32);
            }, 30000);

            var (_, rsNs) = BenchRunner.Measure(() =>
            {
                NativeKernelScheduler.Schedule(sched, 32, 0, 101);
                BenchRunner.Consume(NativeKernelScheduler.FirstScheduled(sched, 0));
                NativeKernelScheduler.Unschedule(sched, 32, 0, 101);
            }, 30000);

            NativeKernelScheduler.Destroy(sched);
            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-kernel-scheduler", "Schedule+First+Unschedule", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }

        public static void RunKernelSync(List<BenchCaseResult> results)
        {
            IntPtr arb = NativeKernelSync.CreateUnsync();
            Span<ulong> woken = stackalloc ulong[4];
            NativeKernelSync.UnsyncInsertWaiter(arb, 0x20000, 11, 20);
            NativeKernelSync.UnsyncInsertWaiter(arb, 0x20000, 22, 10);
            int w = NativeKernelSync.UnsyncWakeWaiters(arb, 0x20000, 1, woken);
            bool parity = w == 1 && woken[0] == 22;
            NativeKernelSync.UnsyncClear(arb);

            var csWaiters = new List<(ulong tid, int prio)>(8);
            var (_, csNs) = BenchRunner.Measure(() =>
            {
                csWaiters.Add((11, 20));
                csWaiters.Add((22, 10));
                csWaiters.Sort((a, b) => a.prio.CompareTo(b.prio));
                csWaiters.RemoveAt(0);
                csWaiters.Clear();
            }, 20000);

            var (_, rsNs) = BenchRunner.Measure(() =>
            {
                NativeKernelSync.UnsyncInsertWaiter(arb, 0x20000, 11, 20);
                NativeKernelSync.UnsyncInsertWaiter(arb, 0x20000, 22, 10);
                NativeKernelSync.UnsyncWakeWaiters(arb, 0x20000, 1, MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(new ulong[4]), 4));
                NativeKernelSync.UnsyncRemoveWaiter(arb, 0x20000, 11);
            }, 20000);

            NativeKernelSync.DestroyUnsync(arb);
            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-kernel-sync", "Insert+Wake+Remove", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }

        public static void RunIpcParser(List<BenchCaseResult> results)
        {
            // Synthetic CMIF packet (Type=4 Request, RawDataSize=8 words = 32 bytes, aligned)
            byte[] pkt = new byte[64];
            uint w0 = 4u | (1u << 20); // Type 4, 1 send buff
            uint w1 = 8u;             // 8 raw words (32B)
            MemoryMarshal.Write(pkt.AsSpan(0, 4), in w0);
            MemoryMarshal.Write(pkt.AsSpan(4, 4), in w1);
            uint sb0 = 0x1000, sb1 = 0x80000, sb2 = 0;
            MemoryMarshal.Write(pkt.AsSpan(8, 4), in sb0);
            MemoryMarshal.Write(pkt.AsSpan(12, 4), in sb1);
            MemoryMarshal.Write(pkt.AsSpan(16, 4), in sb2);

            RyurustRuntime.BypassNative = true;
            var csMsg = new IpcMessage(pkt, 0x7100000000);
            RyurustRuntime.BypassNative = false;
            var rsMsg = new IpcMessage(pkt, 0x7100000000);

            bool parity = csMsg.Type == rsMsg.Type
                       && csMsg.SendBuff.Count == rsMsg.SendBuff.Count
                       && csMsg.SendBuff[0].Position == rsMsg.SendBuff[0].Position
                       && csMsg.RawData.AsSpan().SequenceEqual(rsMsg.RawData);

            RyurustRuntime.BypassNative = true;
            var (_, csNs) = BenchRunner.Measure(() => BenchRunner.Consume(new IpcMessage(pkt, 0x7100000000)), 10000);
            RyurustRuntime.BypassNative = false;
            var (_, rsNs) = BenchRunner.Measure(() => BenchRunner.Consume(new IpcMessage(pkt, 0x7100000000)), 10000);

            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-ipc-parser", "Parse CMIF IpcMessage", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }

        public static void RunSurfaceFlingerQueue(List<BenchCaseResult> results)
        {
            using var parcelCs = new Parcel(128, 0);
            using var parcelRs = new Parcel(128, 0);
            int[] values = new int[16];
            for (int i = 0; i < 16; i++) values[i] = i * 101 + 7;

            bool parity = true;
            RyurustRuntime.BypassNative = true;
            foreach (int v in values) parcelCs.WriteInt32(v);
            byte[] rawCs = parcelCs.Finish().ToArray();

            RyurustRuntime.BypassNative = false;
            foreach (int v in values) parcelRs.WriteInt32(v);
            byte[] rawRs = parcelRs.Finish().ToArray();
            parity &= rawCs.AsSpan().SequenceEqual(rawRs);

            var (_, csNs) = BenchRunner.Measure(() =>
            {
                RyurustRuntime.BypassNative = true;
                using var p = new Parcel(rawCs);
                int sum = 0;
                for (int i = 0; i < 16; i++) sum += p.ReadInt32();
                BenchRunner.Consume(sum);
            }, 10000);

            var (_, rsNs) = BenchRunner.Measure(() =>
            {
                RyurustRuntime.BypassNative = false;
                using var p = new Parcel(rawRs);
                int sum = 0;
                for (int i = 0; i < 16; i++) sum += p.ReadInt32();
                BenchRunner.Consume(sum);
            }, 10000);
            RyurustRuntime.BypassNative = false;

            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-surfaceflinger-queue", "Parcel 16x ReadInt32", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }
    }
}
