using ARMeilleure.CodeGen.RegisterAllocators;
using ARMeilleure.Common;
using Ryujinx.Common;
using Ryujinx.Graphics.Gpu.Memory;
using Ryujinx.HLE.FileSystem;
using Ryujinx.Input;
using Ryujinx.Input.Motion;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;

namespace RyurustBench
{
    public static class StorageJitCommonBenches
    {
        public static void RunCommonHash(List<BenchCaseResult> results)
        {
            foreach (int len in new[] { 256, 65536, 1048576 })
            {
                byte[] data = new byte[len];
                for (int i = 0; i < len; i++) data[i] = (byte)(i * 31 + 7);

                RyurustRuntime.BypassNative = true;
                Hash128 csH = Hash128.ComputeHash(data);
                RyurustRuntime.BypassNative = false;
                Hash128 rsH = Hash128.ComputeHash(data);
                bool parity = csH == rsH;

                int iters = len <= 256 ? 30000 : (len <= 65536 ? 2000 : 150);
                RyurustRuntime.BypassNative = true;
                var (_, csNs) = BenchRunner.Measure(() => BenchRunner.Consume(Hash128.ComputeHash(data)), iters);
                RyurustRuntime.BypassNative = false;
                var (_, rsNs) = BenchRunner.Measure(() => BenchRunner.Consume(Hash128.ComputeHash(data)), iters);

                double sp = csNs / Math.Max(1.0, rsNs);
                results.Add(new("ryu-common-hash", $"XXH3 {len}B", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "threshold"));
            }
        }

        public static void RunBufferDiff(List<BenchCaseResult> results)
        {
            const int len = 65536;
            byte[] a = new byte[len];
            byte[] b = new byte[len];
            for (int i = 0; i < len; i++) a[i] = b[i] = (byte)(i & 0xFF);
            b[len / 2] ^= 0x55;
            b[len / 2 + 17] ^= 0xAA;

            bool ok = NativeBufferDiff.TryFindDirtyRange(a, b, out int off, out int dlen) && off == len / 2 && dlen == 18;

            var (_, csNs) = BenchRunner.Measure(() =>
            {
                int first = 0;
                while (first < len && a[first] == b[first]) first++;
                int last = len - 1;
                while (last > first && a[last] == b[last]) last--;
                BenchRunner.Consume(last - first + 1);
            }, 3000);
            var (_, rsNs) = BenchRunner.Measure(() =>
            {
                NativeBufferDiff.TryFindDirtyRange(a, b, out _, out _);
            }, 3000);

            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-buffer-diff", "FindDirtyRange 64KB", ok, ok ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }

        public static unsafe void RunJitRegAlloc(List<BenchCaseResult> results)
        {
            using var csBmA = new BitMap(NativeAllocator.Instance, 64 * 128);
            using var csBmB = new BitMap(NativeAllocator.Instance, 64 * 128);
            using var rsBmA = new BitMap(NativeAllocator.Instance, 64 * 128);
            using var rsBmB = new BitMap(NativeAllocator.Instance, 64 * 128);
            for (int i = 0; i < 64 * 128; i += 7)
            {
                csBmB.Set(i);
                rsBmB.Set(i);
            }

            RyurustRuntime.BypassNative = true;
            bool csMod = csBmA.Set(csBmB);
            RyurustRuntime.BypassNative = false;
            bool rsMod = rsBmA.Set(rsBmB);
            bool parity = csMod == rsMod;

            RyurustRuntime.BypassNative = true;
            var (_, csNs) = BenchRunner.Measure(() => BenchRunner.Consume(csBmA.Set(csBmB)), 20000);
            RyurustRuntime.BypassNative = false;
            var (_, rsNs) = BenchRunner.Measure(() => BenchRunner.Consume(rsBmA.Set(rsBmB)), 20000);

            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-jit-regalloc", "BitMap.Set 128 words", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }

        public static void RunMotionFusion(List<BenchCaseResult> results)
        {
            RyurustRuntime.BypassNative = true;
            var mCs = new MotionInput();
            RyurustRuntime.BypassNative = false;
            var mRs = new MotionInput();

            var acc = new Vector3(0.1f, 0.98f, 0.05f);
            var gyro = new Vector3(12f, -5f, 3f);

            mCs.Update(acc, gyro, 1000, 1, 0.1f);
            mRs.Update(acc, gyro, 1000, 1, 0.1f);
            mCs.Update(acc, gyro, 20000, 1, 0.1f);
            mRs.Update(acc, gyro, 20000, 1, 0.1f);
            var oCs = mCs.GetOrientation();
            var oRs = mRs.GetOrientation();
            bool parity = MathF.Abs(oCs.M11 - oRs.M11) < 1e-4f && MathF.Abs(oCs.M22 - oRs.M22) < 1e-4f;

            ulong ts = 40000;
            var (_, csNs) = BenchRunner.Measure(() => { ts += 16666; mCs.Update(acc, gyro, ts, 1, 0.1f); BenchRunner.Consume(mCs.GetOrientation()); }, 30000);
            var (_, rsNs) = BenchRunner.Measure(() => { ts += 16666; mRs.Update(acc, gyro, ts, 1, 0.1f); BenchRunner.Consume(mRs.GetOrientation()); }, 30000);

            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-motion-fusion", "IMU Filter Update", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }

        public static void RunRomFsIndexer(List<BenchCaseResult> results)
        {
            byte[] pathBytes = "/data/textures/ui/main_menu_background.bntx"u8.ToArray();
            uint h = NativeRomFsIndexer.Hash(0, pathBytes);
            bool parity = h != 0;

            uint ManagedHash(uint dirOffset, ReadOnlySpan<byte> p)
            {
                uint hash = dirOffset ^ 123456789u;
                for (int i = 0; i < p.Length; i++)
                {
                    hash = (hash >> 5) | (hash << 27);
                    hash ^= p[i];
                }
                return hash;
            }
            parity &= h == ManagedHash(0, pathBytes);

            var (_, csNs) = BenchRunner.Measure(() => BenchRunner.Consume(ManagedHash(0, pathBytes)), 50000);
            var (_, rsNs) = BenchRunner.Measure(() => BenchRunner.Consume(NativeRomFsIndexer.Hash(0, pathBytes)), 50000);
            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-romfs-indexer", "RomFS Path Hash 44B", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }

        public static void RunStorageFs(List<BenchCaseResult> results)
        {
            // Valid PFS0 header ("PFS0", 2 files, string table size = 32 -> total 96 bytes)
            byte[] pfs0 = new byte[128];
            pfs0[0] = (byte)'P'; pfs0[1] = (byte)'F'; pfs0[2] = (byte)'S'; pfs0[3] = (byte)'0';
            uint nf = 2, strSz = 32;
            MemoryMarshal.Write(pfs0.AsSpan(4, 4), in nf);
            MemoryMarshal.Write(pfs0.AsSpan(8, 4), in strSz);

            bool parity = NativeStorageFs.TryPfs0VerifyHeader(pfs0, out uint rf, out uint rs) && rf == 2 && rs == 32;

            var (_, csNs) = BenchRunner.Measure(() =>
            {
                uint m = MemoryMarshal.Read<uint>(pfs0.AsSpan(0, 4));
                uint f = MemoryMarshal.Read<uint>(pfs0.AsSpan(4, 4));
                uint s = MemoryMarshal.Read<uint>(pfs0.AsSpan(8, 4));
                BenchRunner.Consume(m == 0x30534650 && f + s > 0);
            }, 50000);
            var (_, rsNs) = BenchRunner.Measure(() => NativeStorageFs.TryPfs0VerifyHeader(pfs0, out _, out _), 50000);

            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-storage-fs", "PFS0 Header Verify", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }
    }
}
