using ARMeilleure.CodeGen.RegisterAllocators;
using ARMeilleure.Common;
using LibHac.Fs;
using LibHac.Tools.FsSystem;
using Ryujinx.Common;
using Ryujinx.Graphics.Gpu.Memory;
using Ryujinx.HLE.FileSystem;
using Ryujinx.HLE.Loaders.Executables;
using Ryujinx.Input;
using Ryujinx.Input.Motion;
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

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

            // Stage 8: Parallel NSO0 loader (LZ4 + SHA-256 + zero-LOH .rodata info scanner)
            const int textLen = 8 * 1024 * 1024;
            const int roLen = 5 * 1024 * 1024;
            const int dataLen = 3 * 1024 * 1024;
            byte[] textRaw = new byte[textLen];
            byte[] roRaw = new byte[roLen];
            byte[] dataRaw = new byte[dataLen];
            for (int i = 0; i < textLen; i += 4)
            {
                // Structured ARM64-like instruction mix (~50% LZ4 compressible like real Switch .text)
                uint v = ((i & 0x3FF) < 0x1E0)
                    ? (uint)(0xD2800000u + ((i * 7) & 0xFFFF))
                    : (uint)(0x91000000u + (i & 0x1FFF));
                MemoryMarshal.Write(textRaw.AsSpan(i, 4), in v);
            }
            for (int i = 0; i < roLen; i++)
            {
                roRaw[i] = (i & 63) < 28
                    ? (byte)((((i * 13) % 95) + 0x20) ^ ((i >> 8) & 1))
                    : (byte)0;
            }
            // Non-zero prefix forces Patterns.Module regex branch; >=0x80 bytes inside rodata verify ASCII '?' parity
            roRaw[0] = 1; roRaw[1] = 2; roRaw[2] = 3; roRaw[3] = 4;
            void WriteAsciiSlice(byte[] dst, int off, string s)
            {
                Encoding.ASCII.GetBytes(s, dst.AsSpan(off));
            }
            WriteAsciiSlice(roRaw, 1024, "c:\\Build\\Switch\\Game\\App.nss\0");
            WriteAsciiSlice(roRaw, 200_000, "sdk_version: 16.2.4\0");
            WriteAsciiSlice(roRaw, 800_000, "SDK MW+Nintendo+LibA\0");
            WriteAsciiSlice(roRaw, 1_900_000, "SDK MW+Nintendo+LibB\0");
            WriteAsciiSlice(roRaw, 3_100_000, "SDK MW+Nintendo+LibC\0");
            WriteAsciiSlice(roRaw, 4_200_000, "SDK MW+Nintendo+LibD\0");
            roRaw[4_200_000 + 21] = 0x85; // non-ASCII tail before '\0' -> '?'
            roRaw[4_200_000 + 22] = 0;
            for (int i = 0; i < dataLen; i++)
            {
                dataRaw[i] = (i & 31) < 12 ? (byte)(((i >> 8) ^ (i * 19)) & 0xFF) : (byte)0;
            }

            byte[] compTextBuf = new byte[textLen * 2 + 4096];
            byte[] compRoBuf = new byte[roLen * 2 + 4096];
            byte[] compDataBuf = new byte[dataLen * 2 + 4096];
            int ctLen = 0, crLen = 0, cdLen = 0;
            bool compOk = NativeStorageFs.TryCompressLz4(textRaw, compTextBuf, out ctLen)
                && NativeStorageFs.TryCompressLz4(roRaw, compRoBuf, out crLen)
                && NativeStorageFs.TryCompressLz4(dataRaw, compDataBuf, out cdLen);
            if (!compOk) throw new InvalidOperationException("Failed to synthesize LZ4 NSO fixture");

            int f0 = 0x100;
            int f1 = f0 + ctLen;
            int f2 = f1 + crLen;
            byte[] nsoBytes = new byte[f2 + cdLen];
            nsoBytes[0] = (byte)'N'; nsoBytes[1] = (byte)'S'; nsoBytes[2] = (byte)'O'; nsoBytes[3] = (byte)'0';
            uint flags = 0x3Fu; // compressed (0..2) + SHA-256 checked (3..5)
            MemoryMarshal.Write(nsoBytes.AsSpan(0x0C, 4), in flags);
            uint m0 = 0, m1 = 0x801000u, m2 = 0xD02000u;
            uint uf0 = (uint)f0, uf1 = (uint)f1, uf2 = (uint)f2;
            uint us0 = (uint)textLen, us1 = (uint)roLen, us2 = (uint)dataLen;
            uint uc0 = (uint)ctLen, uc1 = (uint)crLen, uc2 = (uint)cdLen;
            uint bss = 0x4000u;
            MemoryMarshal.Write(nsoBytes.AsSpan(0x10, 4), in uf0);
            MemoryMarshal.Write(nsoBytes.AsSpan(0x14, 4), in m0);
            MemoryMarshal.Write(nsoBytes.AsSpan(0x18, 4), in us0);
            MemoryMarshal.Write(nsoBytes.AsSpan(0x20, 4), in uf1);
            MemoryMarshal.Write(nsoBytes.AsSpan(0x24, 4), in m1);
            MemoryMarshal.Write(nsoBytes.AsSpan(0x28, 4), in us1);
            MemoryMarshal.Write(nsoBytes.AsSpan(0x30, 4), in uf2);
            MemoryMarshal.Write(nsoBytes.AsSpan(0x34, 4), in m2);
            MemoryMarshal.Write(nsoBytes.AsSpan(0x38, 4), in us2);
            MemoryMarshal.Write(nsoBytes.AsSpan(0x3C, 4), in bss);
            for (int i = 0; i < 32; i++) nsoBytes[0x40 + i] = (byte)(0xB0 + i);
            MemoryMarshal.Write(nsoBytes.AsSpan(0x60, 4), in uc0);
            MemoryMarshal.Write(nsoBytes.AsSpan(0x64, 4), in uc1);
            MemoryMarshal.Write(nsoBytes.AsSpan(0x68, 4), in uc2);
            SHA256.HashData(textRaw, nsoBytes.AsSpan(0xA0, 32));
            SHA256.HashData(roRaw, nsoBytes.AsSpan(0xC0, 32));
            SHA256.HashData(dataRaw, nsoBytes.AsSpan(0xE0, 32));
            compTextBuf.AsSpan(0, ctLen).CopyTo(nsoBytes.AsSpan(f0));
            compRoBuf.AsSpan(0, crLen).CopyTo(nsoBytes.AsSpan(f1));
            compDataBuf.AsSpan(0, cdLen).CopyTo(nsoBytes.AsSpan(f2));

            NsoExecutable LoadNsoFromBytes() => new(new MemoryStream(nsoBytes, writable: false).AsStorage(), "main");

            RyurustRuntime.BypassNative = true;
            var csNso = LoadNsoFromBytes();
            string csRoSummary = csNso.FormatRoSectionInfo();
            RyurustRuntime.BypassNative = false;
            var rsNso = LoadNsoFromBytes();
            string rsRoSummary = rsNso.FormatRoSectionInfo();

            bool nsoParity = compOk
                && csNso.Program.AsSpan().SequenceEqual(rsNso.Program)
                && MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref csNso.BuildId, 1))
                    .SequenceEqual(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref rsNso.BuildId, 1)))
                && csNso.TextOffset == rsNso.TextOffset
                && csNso.RoOffset == rsNso.RoOffset
                && csNso.DataOffset == rsNso.DataOffset
                && csNso.TextSize == rsNso.TextSize
                && csNso.RoSize == rsNso.RoSize
                && csNso.DataSize == rsNso.DataSize
                && csNso.BssSize == rsNso.BssSize
                && csRoSummary == rsRoSummary
                && csRoSummary.Contains("c:\\Build\\Switch\\Game\\App.nss", StringComparison.Ordinal);

            RyurustRuntime.BypassNative = true;
            var (_, ncs1) = BenchRunner.Measure(() => BenchRunner.Consume(LoadNsoFromBytes().Program.Length), 10);
            RyurustRuntime.BypassNative = false;
            var (_, nrs1) = BenchRunner.Measure(() => BenchRunner.Consume(LoadNsoFromBytes().Program.Length), 10);
            var (_, nrs2) = BenchRunner.Measure(() => BenchRunner.Consume(LoadNsoFromBytes().Program.Length), 10);
            RyurustRuntime.BypassNative = true;
            var (_, ncs2) = BenchRunner.Measure(() => BenchRunner.Consume(LoadNsoFromBytes().Program.Length), 10);
            RyurustRuntime.BypassNative = false;

            double nCsMed = 0.5 * (ncs1 + ncs2);
            double nRsMed = 0.5 * (nrs1 + nrs2);
            double nSp = nCsMed / Math.Max(1.0, nRsMed);
            bool nStrict = Math.Max(nrs1, nrs2) < Math.Min(ncs1, ncs2) && nSp >= 1.20;
            results.Add(new(
                "ryu-storage-fs",
                "NSO Load+Verify 16MiB",
                nsoParity,
                $"{(nsoParity ? "exact" : "mismatch")} C#=[{ncs1:F0},{ncs2:F0}] Rs=[{nrs1:F0},{nrs2:F0}] nonOverlap={nStrict}",
                nCsMed,
                nRsMed,
                nSp,
                nsoParity && nStrict ? "keep" : "fail"));
        }
    }
}
