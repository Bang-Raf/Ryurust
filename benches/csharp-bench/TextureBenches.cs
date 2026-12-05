using Ryujinx.Common;
using Ryujinx.Common.Memory;
using Ryujinx.Graphics.GAL;
using Ryujinx.Graphics.Gpu.Image;
using Ryujinx.Graphics.Texture;
using Ryujinx.Graphics.Texture.Astc;
using System;
using System.Collections.Generic;

namespace RyurustBench
{
    public static class TextureBenches
    {
        private static byte[] MakeBytes(int len, uint seed)
        {
            byte[] buf = new byte[len];
            uint x = seed;
            for (int i = 0; i < len; i++)
            {
                x = x * 1664525u + 1013904223u;
                buf[i] = (byte)(x >> 24);
            }
            return buf;
        }

        public static void RunBcn(List<BenchCaseResult> results)
        {
            const int w = 256, h = 256;
            byte[] src8 = MakeBytes((w / 4) * (h / 4) * 8, 1);
            byte[] src16 = MakeBytes((w / 4) * (h / 4) * 16, 2);

            (string Name, Func<MemoryOwner<byte>> Run, int Iters)[] cases =
            [
                ("BC1 256x256", () => BCnDecoder.DecodeBC1(src8, w, h, 1, 1, 1), 150),
                ("BC2 256x256", () => BCnDecoder.DecodeBC2(src16, w, h, 1, 1, 1), 150),
                ("BC3 256x256", () => BCnDecoder.DecodeBC3(src16, w, h, 1, 1, 1), 150),
                ("BC4 256x256", () => BCnDecoder.DecodeBC4(src8, w, h, 1, 1, 1, false), 150),
                ("BC5 256x256", () => BCnDecoder.DecodeBC5(src16, w, h, 1, 1, 1, false), 150),
                ("BC6H 256x256", () => BCnDecoder.DecodeBC6(src16, w, h, 1, 1, 1, false), 60),
                ("BC7 256x256", () => BCnDecoder.DecodeBC7(src16, w, h, 1, 1, 1), 60),
            ];

            foreach (var c in cases)
            {
                RyurustRuntime.BypassNative = true;
                using MemoryOwner<byte> csOut = c.Run();
                RyurustRuntime.BypassNative = false;
                using MemoryOwner<byte> rsOut = c.Run();

                bool parity = csOut.Span.SequenceEqual(rsOut.Span);

                RyurustRuntime.BypassNative = true;
                var (_, csNs) = BenchRunner.Measure(() => { using var o = c.Run(); }, c.Iters);
                RyurustRuntime.BypassNative = false;
                var (_, rsNs) = BenchRunner.Measure(() => { using var o = c.Run(); }, c.Iters);

                double sp = csNs / Math.Max(1.0, rsNs);
                results.Add(new("ryu-texture-bcn", c.Name, parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "tune"));
            }

            // ETC2 RGB / PTA / RGBA 512x512 parity + ABBA microbench (exercising all modes across pseudo-random blocks)
            const int ew = 512, eh = 512;
            byte[] etcSrc8 = MakeBytes((ew / 4) * (eh / 4) * 8, 77);
            byte[] etcSrc16 = MakeBytes((ew / 4) * (eh / 4) * 16, 88);

            (string Name, Func<MemoryOwner<byte>> Run, int Iters)[] etcCases =
            [
                ("ETC2 RGB 512x512", () => ETC2Decoder.DecodeRgb(etcSrc8, ew, eh, 1, 1, 1), 30),
                ("ETC2 PTA 512x512", () => ETC2Decoder.DecodePta(etcSrc8, ew, eh, 1, 1, 1), 30),
                ("ETC2 RGBA 512x512", () => ETC2Decoder.DecodeRgba(etcSrc16, ew, eh, 1, 1, 1), 30),
            ];

            foreach (var c in etcCases)
            {
                RyurustRuntime.BypassNative = true;
                using MemoryOwner<byte> csOut = c.Run();
                RyurustRuntime.BypassNative = false;
                using MemoryOwner<byte> rsOut = c.Run();
                bool parity = csOut.Span.SequenceEqual(rsOut.Span);

                for (int i = 0; i < 10; i++)
                {
                    RyurustRuntime.BypassNative = true;
                    using (c.Run()) { }
                    RyurustRuntime.BypassNative = false;
                    using (c.Run()) { }
                }

                RyurustRuntime.BypassNative = true;
                var (_, cs1) = BenchRunner.Measure(() => { using var o = c.Run(); }, c.Iters);
                RyurustRuntime.BypassNative = false;
                var (_, rs1) = BenchRunner.Measure(() => { using var o = c.Run(); }, c.Iters);
                var (_, rs2) = BenchRunner.Measure(() => { using var o = c.Run(); }, c.Iters);
                RyurustRuntime.BypassNative = true;
                var (_, cs2) = BenchRunner.Measure(() => { using var o = c.Run(); }, c.Iters);
                RyurustRuntime.BypassNative = false;

                double csMed = 0.5 * (cs1 + cs2);
                double rsMed = 0.5 * (rs1 + rs2);
                double sp = csMed / Math.Max(1.0, rsMed);
                bool strict = Math.Max(rs1, rs2) < Math.Min(cs1, cs2) && sp >= 1.20;
                results.Add(new("ryu-texture-bcn", c.Name, parity, parity ? $"exact C#=[{cs1:F0},{cs2:F0}] Rs=[{rs1:F0},{rs2:F0}] nonOverlap={strict}" : "mismatch", csMed, rsMed, sp, strict ? "keep" : "fail"));
            }

            // Stage 4: BC7Encoder.EncodeBC7 (512x512 single & 256x256x8 mip=5 array)
            var bc7Cases = new (string Name, int Width, int Height, int Depth, int Levels, int Layers, int Iters)[]
            {
                ("EncodeBC7 512x512", 512, 512, 1, 1, 1, 15),
                ("EncodeBC7 Array 256x256x8 mip=5", 256, 256, 1, 5, 8, 8),
            };

            foreach (var bc in bc7Cases)
            {
                int rgbaLen = 0;
                for (int l = 0; l < bc.Levels; l++)
                {
                    int lw = Math.Max(1, bc.Width >> l);
                    int lh = Math.Max(1, bc.Height >> l);
                    int ld = Math.Max(1, bc.Depth >> l);
                    rgbaLen += lw * lh * ld * bc.Layers * 4;
                }

                byte[] srcRgba = MakeCompositeRgba(rgbaLen);

                RyurustRuntime.BypassNative = true;
                using MemoryOwner<byte> csEnc = BCnEncoder.EncodeBC7(srcRgba, bc.Width, bc.Height, bc.Depth, bc.Levels, bc.Layers);
                using MemoryOwner<byte> csDec = BCnDecoder.DecodeBC7(csEnc.Span, bc.Width, bc.Height, bc.Depth, bc.Levels, bc.Layers);
                RyurustRuntime.BypassNative = false;
                using MemoryOwner<byte> rsEnc = BCnEncoder.EncodeBC7(srcRgba, bc.Width, bc.Height, bc.Depth, bc.Levels, bc.Layers);
                RyurustRuntime.BypassNative = true;
                using MemoryOwner<byte> rsDec = BCnDecoder.DecodeBC7(rsEnc.Span, bc.Width, bc.Height, bc.Depth, bc.Levels, bc.Layers);
                RyurustRuntime.BypassNative = false;

                double csPsnr = ComputePsnr(srcRgba, csDec.Span);
                double rsPsnr = ComputePsnr(srcRgba, rsDec.Span);
                bool alphaOk = OpaqueAlphaExact(srcRgba, rsDec.Span);
                bool parity = rsPsnr >= csPsnr - 0.25 && alphaOk;

                RyurustRuntime.BypassNative = true;
                var (_, cs1) = BenchRunner.Measure(() => { using var o = BCnEncoder.EncodeBC7(srcRgba, bc.Width, bc.Height, bc.Depth, bc.Levels, bc.Layers); }, bc.Iters);
                RyurustRuntime.BypassNative = false;
                var (_, rs1) = BenchRunner.Measure(() => { using var o = BCnEncoder.EncodeBC7(srcRgba, bc.Width, bc.Height, bc.Depth, bc.Levels, bc.Layers); }, bc.Iters);
                var (_, rs2) = BenchRunner.Measure(() => { using var o = BCnEncoder.EncodeBC7(srcRgba, bc.Width, bc.Height, bc.Depth, bc.Levels, bc.Layers); }, bc.Iters);
                RyurustRuntime.BypassNative = true;
                var (_, cs2) = BenchRunner.Measure(() => { using var o = BCnEncoder.EncodeBC7(srcRgba, bc.Width, bc.Height, bc.Depth, bc.Levels, bc.Layers); }, bc.Iters);
                RyurustRuntime.BypassNative = false;

                double csMed = 0.5 * (cs1 + cs2);
                double rsMed = 0.5 * (rs1 + rs2);
                double sp = csMed / Math.Max(1.0, rsMed);
                bool strict = Math.Max(rs1, rs2) < Math.Min(cs1, cs2) && sp >= 1.20;
                results.Add(new(
                    "ryu-texture-bcn",
                    bc.Name,
                    parity,
                    $"PSNR C#={csPsnr:F2}dB Rs={rsPsnr:F2}dB a255={alphaOk} C#=[{cs1:F0},{cs2:F0}] Rs=[{rs1:F0},{rs2:F0}] nonOverlap={strict}",
                    csMed,
                    rsMed,
                    sp,
                    parity && strict ? "keep" : "fail"));
            }

            // Stage 7: Multi-mip/multi-layer BC3/BC7/BC6 unified surface decode
            const int mw = 256, mh = 256, mLevels = 6, mLayers = 16;
            int mInBytes = 0;
            for (int l = 0; l < mLevels; l++)
            {
                int bx = Math.Max(1, mw >> l) + 3 >> 2;
                int by = Math.Max(1, mh >> l) + 3 >> 2;
                mInBytes += bx * by * 16 * mLayers;
            }
            byte[] mSrc = MakeBytes(mInBytes, 61);

            var multiDecodeCases = new (string Name, Func<ReadOnlySpan<byte>, MemoryOwner<byte>> Run, int Iters)[]
            {
                ("BC7 Decode Array 256x256x16 mip=6", s => BCnDecoder.DecodeBC7(s, mw, mh, 1, mLevels, mLayers), 12),
                ("BC3 Decode Array 256x256x16 mip=6", s => BCnDecoder.DecodeBC3(s, mw, mh, 1, mLevels, mLayers), 15),
            };

            foreach (var mc in multiDecodeCases)
            {
                RyurustRuntime.BypassNative = true;
                using MemoryOwner<byte> mCs = mc.Run(mSrc);
                RyurustRuntime.BypassNative = false;
                using MemoryOwner<byte> mRs = mc.Run(mSrc);
                bool mParity = mCs.Span.SequenceEqual(mRs.Span);

                RyurustRuntime.BypassNative = true;
                var (_, mcs1) = BenchRunner.Measure(() => { using var o = mc.Run(mSrc); }, mc.Iters);
                RyurustRuntime.BypassNative = false;
                var (_, mrs1) = BenchRunner.Measure(() => { using var o = mc.Run(mSrc); }, mc.Iters);
                var (_, mrs2) = BenchRunner.Measure(() => { using var o = mc.Run(mSrc); }, mc.Iters);
                RyurustRuntime.BypassNative = true;
                var (_, mcs2) = BenchRunner.Measure(() => { using var o = mc.Run(mSrc); }, mc.Iters);
                RyurustRuntime.BypassNative = false;

                double mcsMed = 0.5 * (mcs1 + mcs2);
                double mrsMed = 0.5 * (mrs1 + mrs2);
                double msp = mcsMed / Math.Max(1.0, mrsMed);
                bool mstrict = Math.Max(mrs1, mrs2) < Math.Min(mcs1, mcs2) && msp >= 1.20;
                results.Add(new(
                    "ryu-texture-bcn",
                    mc.Name,
                    mParity,
                    mParity ? $"exact C#=[{mcs1:F0},{mcs2:F0}] Rs=[{mrs1:F0},{mrs2:F0}] nonOverlap={mstrict}" : "mismatch",
                    mcsMed,
                    mrsMed,
                    msp,
                    mParity && mstrict ? "keep" : "fail"));
            }

            // Odd-dimension mip chain BC6H parity verification (13x17, levels=5)
            int oddBytes = 0;
            for (int l = 0; l < 5; l++)
            {
                int bx = (Math.Max(1, 13 >> l) + 3) >> 2;
                int by = (Math.Max(1, 17 >> l) + 3) >> 2;
                oddBytes += bx * by * 16;
            }
            byte[] oddSrc = MakeBytes(oddBytes, 77);
            RyurustRuntime.BypassNative = true;
            using MemoryOwner<byte> oddCs = BCnDecoder.DecodeBC6(oddSrc, 13, 17, 1, 5, 1, true);
            RyurustRuntime.BypassNative = false;
            using MemoryOwner<byte> oddRs = BCnDecoder.DecodeBC6(oddSrc, 13, 17, 1, 5, 1, true);
            bool oddParity = oddCs.Span.SequenceEqual(oddRs.Span);
            RyurustRuntime.BypassNative = true;
            var (_, ocs1) = BenchRunner.Measure(() => { using var o = BCnDecoder.DecodeBC6(oddSrc, 13, 17, 1, 5, 1, true); }, 200);
            RyurustRuntime.BypassNative = false;
            var (_, ors1) = BenchRunner.Measure(() => { using var o = BCnDecoder.DecodeBC6(oddSrc, 13, 17, 1, 5, 1, true); }, 200);
            var (_, ors2) = BenchRunner.Measure(() => { using var o = BCnDecoder.DecodeBC6(oddSrc, 13, 17, 1, 5, 1, true); }, 200);
            RyurustRuntime.BypassNative = true;
            var (_, ocs2) = BenchRunner.Measure(() => { using var o = BCnDecoder.DecodeBC6(oddSrc, 13, 17, 1, 5, 1, true); }, 200);
            RyurustRuntime.BypassNative = false;
            double ocsMed = 0.5 * (ocs1 + ocs2);
            double orsMed = 0.5 * (ors1 + ors2);
            double osp = ocsMed / Math.Max(1.0, orsMed);
            bool ostrict = Math.Max(ors1, ors2) < Math.Min(ocs1, ocs2) && osp >= 1.20;
            results.Add(new("ryu-texture-bcn", "BC6H Signed Odd 13x17 mip=5", oddParity, oddParity ? $"exact C#=[{ocs1:F0},{ocs2:F0}] Rs=[{ors1:F0},{ors2:F0}] nonOverlap={ostrict}" : "mismatch", ocsMed, orsMed, osp, oddParity ? "keep" : "fail"));
        }

        public static void RunAstc(List<BenchCaseResult> results)
        {
            const int w = 256, h = 256, bw = 8, bh = 8;
            int blockCount = ((w + bw - 1) / bw) * ((h + bh - 1) / bh);
            byte[] astc = new byte[blockCount * 16];
            // Fill valid void-extent blocks so both decoders process uniform deterministic ASTC blocks.
            for (int i = 0; i < blockCount; i++)
            {
                int o = i * 16;
                astc[o + 0] = 0xFC;
                astc[o + 1] = 0xFD;
                astc[o + 8] = (byte)(i * 17);
                astc[o + 10] = (byte)(i * 31);
                astc[o + 12] = (byte)(i * 47);
                astc[o + 14] = 0xFF;
                astc[o + 15] = 0xFF;
            }

            RyurustRuntime.BypassNative = true;
            AstcDecoder.TryDecodeToRgba8P(astc, bw, bh, w, h, 1, 1, 1, out MemoryOwner<byte> csOut);
            RyurustRuntime.BypassNative = false;
            AstcDecoder.TryDecodeToRgba8P(astc, bw, bh, w, h, 1, 1, 1, out MemoryOwner<byte> rsOut);
            bool parity = csOut.Span.SequenceEqual(rsOut.Span);
            csOut.Dispose();
            rsOut.Dispose();

            RyurustRuntime.BypassNative = true;
            var (_, csNs) = BenchRunner.Measure(() =>
            {
                AstcDecoder.TryDecodeToRgba8P(astc, bw, bh, w, h, 1, 1, 1, out MemoryOwner<byte> d);
                d.Dispose();
            }, 60);

            RyurustRuntime.BypassNative = false;
            var (_, rsNs) = BenchRunner.Measure(() =>
            {
                AstcDecoder.TryDecodeToRgba8P(astc, bw, bh, w, h, 1, 1, 1, out MemoryOwner<byte> d);
                d.Dispose();
            }, 60);

            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-texture-astc", "ASTC 8x8 256x256", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "tune"));

            // Stage 4: Fused ASTC 8x8 -> BC7 transcode (256x256x8 mip=4)
            const int fw = 256, fh = 256, fd = 1, fLevels = 4, fLayers = 8, fBw = 8, fBh = 8;
            int fBlocks = 0;
            for (int l = 0; l < fLevels; l++)
            {
                int lw = Math.Max(1, fw >> l);
                int lh = Math.Max(1, fh >> l);
                int ld = Math.Max(1, fd >> l);
                fBlocks += ((lw + fBw - 1) / fBw) * ((lh + fBh - 1) / fBh) * ld * fLayers;
            }
            byte[] astcVol = MakeValidAstcBlocks(fBlocks);

            RyurustRuntime.BypassNative = true;
            AstcDecoder.TryDecodeToRgba8P(astcVol, fBw, fBh, fw, fh, fd, fLevels, fLayers, out MemoryOwner<byte> csAstcRgba);
            using MemoryOwner<byte> csFusedBc7 = BCnEncoder.EncodeBC7(csAstcRgba.Memory, fw, fh, fd, fLevels, fLayers);
            using MemoryOwner<byte> csFusedDec = BCnDecoder.DecodeBC7(csFusedBc7.Span, fw, fh, fd, fLevels, fLayers);
            RyurustRuntime.BypassNative = false;

            bool fusedOk = AstcDecoder.TryTranscodeToBc7(astcVol, fBw, fBh, fw, fh, fd, fLevels, fLayers, out MemoryOwner<byte> rsFusedBc7, out bool hadInvalid);
            RyurustRuntime.BypassNative = true;
            using MemoryOwner<byte> rsFusedDec = BCnDecoder.DecodeBC7(rsFusedBc7.Span, fw, fh, fd, fLevels, fLayers);
            RyurustRuntime.BypassNative = false;

            double fCsPsnr = ComputePsnr(csAstcRgba.Span, csFusedDec.Span);
            double fRsPsnr = ComputePsnr(csAstcRgba.Span, rsFusedDec.Span);
            bool fCsAlphaOk = OpaqueAlphaExact(csAstcRgba.Span, csFusedDec.Span);
            bool fAlphaOk = OpaqueAlphaExact(csAstcRgba.Span, rsFusedDec.Span);
            bool fAlphaParity = fAlphaOk || !fCsAlphaOk;
            bool fParity = fusedOk && !hadInvalid && fRsPsnr >= fCsPsnr - 0.25 && fAlphaParity;
            csAstcRgba.Dispose();
            rsFusedBc7.Dispose();

            MemoryOwner<byte> RunCSharpAstcToBc7()
            {
                AstcDecoder.TryDecodeToRgba8P(astcVol, fBw, fBh, fw, fh, fd, fLevels, fLayers, out MemoryOwner<byte> dec);
                using (dec)
                {
                    return BCnEncoder.EncodeBC7(dec.Memory, fw, fh, fd, fLevels, fLayers);
                }
            }

            RyurustRuntime.BypassNative = true;
            var (_, fcs1) = BenchRunner.Measure(() => { using var o = RunCSharpAstcToBc7(); }, 8);
            RyurustRuntime.BypassNative = false;
            var (_, frs1) = BenchRunner.Measure(() => { AstcDecoder.TryTranscodeToBc7(astcVol, fBw, fBh, fw, fh, fd, fLevels, fLayers, out var o, out _); o?.Dispose(); }, 8);
            var (_, frs2) = BenchRunner.Measure(() => { AstcDecoder.TryTranscodeToBc7(astcVol, fBw, fBh, fw, fh, fd, fLevels, fLayers, out var o, out _); o?.Dispose(); }, 8);
            RyurustRuntime.BypassNative = true;
            var (_, fcs2) = BenchRunner.Measure(() => { using var o = RunCSharpAstcToBc7(); }, 8);
            RyurustRuntime.BypassNative = false;

            double fCsMed = 0.5 * (fcs1 + fcs2);
            double fRsMed = 0.5 * (frs1 + frs2);
            double fSp = fCsMed / Math.Max(1.0, fRsMed);
            bool fStrict = Math.Max(frs1, frs2) < Math.Min(fcs1, fcs2) && fSp >= 1.20;
            results.Add(new(
                "ryu-texture-astc",
                "Fused ASTC 8x8->BC7 256x256x8 mip=4",
                fParity,
                $"PSNR C#={fCsPsnr:F2}dB Rs={fRsPsnr:F2}dB a255(C#/Rs)={fCsAlphaOk}/{fAlphaOk} C#=[{fcs1:F0},{fcs2:F0}] Rs=[{frs1:F0},{frs2:F0}] nonOverlap={fStrict}",
                fCsMed,
                fRsMed,
                fSp,
                fParity && fStrict ? "keep" : "fail"));
        }

        public static void RunPixelConverter(List<BenchCaseResult> results)
        {
            const int width = 1024, height = 512;
            byte[] src = MakeBytes(width * height * 2, 99);

            RyurustRuntime.BypassNative = true;
            using MemoryOwner<byte> cs565 = PixelConverter.ConvertR5G6B5ToR8G8B8A8(src, width);
            RyurustRuntime.BypassNative = false;
            using MemoryOwner<byte> rs565 = PixelConverter.ConvertR5G6B5ToR8G8B8A8(src, width);
            bool p565 = cs565.Span.SequenceEqual(rs565.Span);

            RyurustRuntime.BypassNative = true;
            var (_, csNs) = BenchRunner.Measure(() => { using var o = PixelConverter.ConvertR5G6B5ToR8G8B8A8(src, width); }, 100);
            RyurustRuntime.BypassNative = false;
            var (_, rsNs) = BenchRunner.Measure(() => { using var o = PixelConverter.ConvertR5G6B5ToR8G8B8A8(src, width); }, 100);
            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-pixel-converter", "R5G6B5->RGBA8 1024x512", p565, p565 ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));

            byte[] rgba = MakeBytes(width * height * 4, 123);
            byte[] dstCs = new byte[rgba.Length];
            byte[] dstRs = new byte[rgba.Length];
            // Also verify direct BGRA8->RGBA8 wrapper throughput
            bool pBgra = NativePixelConverter.TryConvertBgra8ToRgba8(rgba, dstRs);
            for (int i = 0; i < rgba.Length; i += 4)
            {
                dstCs[i + 0] = rgba[i + 2];
                dstCs[i + 1] = rgba[i + 1];
                dstCs[i + 2] = rgba[i + 0];
                dstCs[i + 3] = rgba[i + 3];
            }
            pBgra &= dstCs.AsSpan().SequenceEqual(dstRs);
            var (_, csBgraNs) = BenchRunner.Measure(() =>
            {
                for (int i = 0; i < rgba.Length; i += 4)
                {
                    dstCs[i + 0] = rgba[i + 2];
                    dstCs[i + 1] = rgba[i + 1];
                    dstCs[i + 2] = rgba[i + 0];
                    dstCs[i + 3] = rgba[i + 3];
                }
            }, 80);
            var (_, rsBgraNs) = BenchRunner.Measure(() => NativePixelConverter.TryConvertBgra8ToRgba8(rgba, dstRs), 80);
            double sp2 = csBgraNs / Math.Max(1.0, rsBgraNs);
            results.Add(new("ryu-pixel-converter", "BGRA8->RGBA8 2MB", pBgra, pBgra ? "exact" : "mismatch", csBgraNs, rsBgraNs, sp2, sp2 > 1.05 ? "keep" : "disable"));
        }

        public static void RunTegraSwizzle(List<BenchCaseResult> results)
        {
            const int w = 512, h = 512, bpp = 4, gobY = 2;
            int blSize = (int)NativeTegraSwizzle.QueryBlockLinearSize(w, h, 1, bpp, gobY, 1);
            byte[] bl = MakeBytes(blSize, 7);
            byte[] csOut = new byte[w * h * bpp];
            byte[] rsOut = new byte[w * h * bpp];

            RyurustRuntime.BypassNative = true;
            LayoutConverter.ConvertBlockLinearToLinear(csOut, w, h, w * bpp, bpp, gobY, bl);
            RyurustRuntime.BypassNative = false;
            LayoutConverter.ConvertBlockLinearToLinear(rsOut, w, h, w * bpp, bpp, gobY, bl);
            bool parity = csOut.AsSpan().SequenceEqual(rsOut);

            RyurustRuntime.BypassNative = true;
            var (_, csNs) = BenchRunner.Measure(() => LayoutConverter.ConvertBlockLinearToLinear(csOut, w, h, w * bpp, bpp, gobY, bl), 120);
            RyurustRuntime.BypassNative = false;
            var (_, rsNs) = BenchRunner.Measure(() => LayoutConverter.ConvertBlockLinearToLinear(rsOut, w, h, w * bpp, bpp, gobY, bl), 120);

            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-tegra-swizzle", "BL->Linear 512x512 RGBA8", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));

            // Stage 6: Multi-mip/multi-layer ASTC8x8 array (1024x1024x16 mip=6) and gobX=2 surface deswizzle
            const int aw = 1024, ah = 1024, aLevels = 6, aLayers = 16, abw = 8, abh = 8, abpp = 16, agy = 2;
            var arrSizeInfo = SizeCalculator.GetBlockLinearTextureSize(
                aw, ah, 1, aLevels, aLayers, abw, abh, abpp, agy, 1, 1);
            byte[] arrBl = MakeBytes(arrSizeInfo.TotalSize, 31);

            RyurustRuntime.BypassNative = true;
            using MemoryOwner<byte> csArr = LayoutConverter.ConvertBlockLinearToLinear(
                aw, ah, 1, 1, aLevels, aLayers, abw, abh, abpp, agy, 1, 1, arrSizeInfo, arrBl);
            RyurustRuntime.BypassNative = false;
            using MemoryOwner<byte> rsArr = LayoutConverter.ConvertBlockLinearToLinear(
                aw, ah, 1, 1, aLevels, aLayers, abw, abh, abpp, agy, 1, 1, arrSizeInfo, arrBl);
            bool arrParity = csArr.Span.SequenceEqual(rsArr.Span);

            RyurustRuntime.BypassNative = true;
            var (_, acs1) = BenchRunner.Measure(() => { using var o = LayoutConverter.ConvertBlockLinearToLinear(aw, ah, 1, 1, aLevels, aLayers, abw, abh, abpp, agy, 1, 1, arrSizeInfo, arrBl); }, 10);
            RyurustRuntime.BypassNative = false;
            var (_, ars1) = BenchRunner.Measure(() => { using var o = LayoutConverter.ConvertBlockLinearToLinear(aw, ah, 1, 1, aLevels, aLayers, abw, abh, abpp, agy, 1, 1, arrSizeInfo, arrBl); }, 10);
            var (_, ars2) = BenchRunner.Measure(() => { using var o = LayoutConverter.ConvertBlockLinearToLinear(aw, ah, 1, 1, aLevels, aLayers, abw, abh, abpp, agy, 1, 1, arrSizeInfo, arrBl); }, 10);
            RyurustRuntime.BypassNative = true;
            var (_, acs2) = BenchRunner.Measure(() => { using var o = LayoutConverter.ConvertBlockLinearToLinear(aw, ah, 1, 1, aLevels, aLayers, abw, abh, abpp, agy, 1, 1, arrSizeInfo, arrBl); }, 10);
            RyurustRuntime.BypassNative = false;

            double acsMed = 0.5 * (acs1 + acs2);
            double arsMed = 0.5 * (ars1 + ars2);
            double asp = acsMed / Math.Max(1.0, arsMed);
            bool astrict = Math.Max(ars1, ars2) < Math.Min(acs1, acs2) && asp >= 1.20;
            results.Add(new("ryu-tegra-swizzle", "BL->Linear Array 1024x1024x16 mip=6 ASTC", arrParity, $"exact C#=[{acs1:F0},{acs2:F0}] Rs=[{ars1:F0},{ars2:F0}] nonOverlap={astrict}", acsMed, arsMed, asp, arrParity && astrict ? "keep" : "fail"));

            const int gw = 512, gh = 512, gbpp = 4, ggy = 2, ggx = 2;
            var gxSizeInfo = SizeCalculator.GetBlockLinearTextureSize(
                gw, gh, 1, 1, 1, 1, 1, gbpp, ggy, 1, ggx);
            byte[] gxBl = MakeBytes(gxSizeInfo.TotalSize, 43);

            RyurustRuntime.BypassNative = true;
            using MemoryOwner<byte> csGx = LayoutConverter.ConvertBlockLinearToLinear(gw, gh, 1, 1, 1, 1, 1, 1, gbpp, ggy, 1, ggx, gxSizeInfo, gxBl);
            RyurustRuntime.BypassNative = false;
            using MemoryOwner<byte> rsGx = LayoutConverter.ConvertBlockLinearToLinear(gw, gh, 1, 1, 1, 1, 1, 1, gbpp, ggy, 1, ggx, gxSizeInfo, gxBl);
            bool gxParity = csGx.Span.SequenceEqual(rsGx.Span);

            RyurustRuntime.BypassNative = true;
            var (_, gcs1) = BenchRunner.Measure(() => { using var o = LayoutConverter.ConvertBlockLinearToLinear(gw, gh, 1, 1, 1, 1, 1, 1, gbpp, ggy, 1, ggx, gxSizeInfo, gxBl); }, 60);
            RyurustRuntime.BypassNative = false;
            var (_, grs1) = BenchRunner.Measure(() => { using var o = LayoutConverter.ConvertBlockLinearToLinear(gw, gh, 1, 1, 1, 1, 1, 1, gbpp, ggy, 1, ggx, gxSizeInfo, gxBl); }, 60);
            var (_, grs2) = BenchRunner.Measure(() => { using var o = LayoutConverter.ConvertBlockLinearToLinear(gw, gh, 1, 1, 1, 1, 1, 1, gbpp, ggy, 1, ggx, gxSizeInfo, gxBl); }, 60);
            RyurustRuntime.BypassNative = true;
            var (_, gcs2) = BenchRunner.Measure(() => { using var o = LayoutConverter.ConvertBlockLinearToLinear(gw, gh, 1, 1, 1, 1, 1, 1, gbpp, ggy, 1, ggx, gxSizeInfo, gxBl); }, 60);
            RyurustRuntime.BypassNative = false;

            double gcsMed = 0.5 * (gcs1 + gcs2);
            double grsMed = 0.5 * (grs1 + grs2);
            double gsp = gcsMed / Math.Max(1.0, grsMed);
            bool gstrict = Math.Max(grs1, grs2) < Math.Min(gcs1, gcs2) && gsp >= 1.20;
            results.Add(new("ryu-tegra-swizzle", "BL->Linear gobX=2 512x512 RGBA8", gxParity, $"exact C#=[{gcs1:F0},{gcs2:F0}] Rs=[{grs1:F0},{grs2:F0}] nonOverlap={gstrict}", gcsMed, grsMed, gsp, gxParity && gstrict ? "keep" : "fail"));

            // Multi-mip / multi-layer Linear -> BL parity check (512x512x4, levels=5, gobY=2, gobX=2)
            const int lw = 512, lh = 512, lLevels = 5, lLayers = 4, lbpp = 4, lgy = 2, lgx = 2;
            var linSizeInfo = SizeCalculator.GetBlockLinearTextureSize(
                lw, lh, 1, lLevels, lLayers, 1, 1, lbpp, lgy, 1, lgx);
            int linLen = 0;
            for (int l = 0; l < lLevels; l++)
            {
                int mlw = Math.Max(1, lw >> l);
                int mlh = Math.Max(1, lh >> l);
                linLen += BitUtils.AlignUp(mlw * lbpp, LayoutConverter.HostStrideAlignment) * mlh * lLayers;
            }
            byte[] linIn = MakeBytes(linLen, 59);
            byte[] csLin2Bl = new byte[linSizeInfo.TotalSize];
            byte[] rsLin2Bl = new byte[linSizeInfo.TotalSize];

            RyurustRuntime.BypassNative = true;
            LayoutConverter.ConvertLinearToBlockLinear(
                csLin2Bl, lw, lh, 1, 1, lLevels, lLayers, 1, 1, lbpp, lgy, 1, lgx, linSizeInfo, linIn);
            RyurustRuntime.BypassNative = false;
            LayoutConverter.ConvertLinearToBlockLinear(
                rsLin2Bl, lw, lh, 1, 1, lLevels, lLayers, 1, 1, lbpp, lgy, 1, lgx, linSizeInfo, linIn);
            bool lin2BlParity = csLin2Bl.AsSpan().SequenceEqual(rsLin2Bl);

            results.Add(new("ryu-tegra-swizzle", "Linear->BL Array 512x512x4 mip=5", lin2BlParity, lin2BlParity ? "exact" : "mismatch", 0, 0, 0, lin2BlParity ? "keep" : "fail"));
        }

        public static void RunTextureMatcher(List<BenchCaseResult> results)
        {
            Format[] fmts =
            [
                Format.R8G8B8A8Unorm, Format.R8G8B8A8Srgb, Format.B8G8R8A8Unorm,
                Format.R32Float, Format.D32Float, Format.D24UnormS8Uint, Format.D32FloatS8Uint,
                Format.R32G32Float, Format.R16G16B16A16Float, Format.R8Unorm, Format.S8Uint,
                Format.Bc1RgbaUnorm, Format.Bc3Unorm, Format.Bc7Unorm, Format.Astc4x4Unorm,
            ];

            FormatInfo MakeFmt(Format f)
            {
                int bpp = f switch
                {
                    Format.R8Unorm or Format.S8Uint => 1,
                    Format.Bc1RgbaUnorm or Format.R32G32Float => 8,
                    Format.Bc3Unorm or Format.Bc7Unorm or Format.Astc4x4Unorm or Format.R16G16B16A16Float => 16,
                    _ => 4,
                };
                bool comp = f is Format.Bc1RgbaUnorm or Format.Bc3Unorm or Format.Bc7Unorm or Format.Astc4x4Unorm;
                int bw = comp ? 4 : 1;
                return new FormatInfo(f, (byte)bw, (byte)bw, (byte)bpp, 1);
            }

            TextureInfo MakeTex(Format f, Target t) => new(0x1000, 256, 256, 1, 1, 1, 1, 1024, false, 2, 1, 1, t, MakeFmt(f));
            var caps = new Capabilities();

            int mismatches = 0;
            foreach (Format a in fmts)
            {
                foreach (Format b in fmts)
                {
                    var ta = MakeTex(a, Target.Texture2D);
                    var tb = MakeTex(b, Target.Texture2D);

                    RyurustRuntime.BypassNative = true;
                    var csFm = TextureCompatibility.FormatMatches(ta, tb, true, true);
                    var csVf = TextureCompatibility.ViewFormatCompatible(ta, tb, caps, TextureSearchFlags.ForSampler | TextureSearchFlags.DepthAlias);
                    RyurustRuntime.BypassNative = false;
                    var rsFm = TextureCompatibility.FormatMatches(ta, tb, true, true);
                    var rsVf = TextureCompatibility.ViewFormatCompatible(ta, tb, caps, TextureSearchFlags.ForSampler | TextureSearchFlags.DepthAlias);

                    if (csFm != rsFm || csVf != rsVf)
                    {
                        mismatches++;
                    }
                }
            }

            var t0 = MakeTex(Format.Bc3Unorm, Target.Texture2D);
            var t1 = MakeTex(Format.R8G8B8A8Unorm, Target.Texture2DArray);
            RyurustRuntime.BypassNative = true;
            var (_, csNs) = BenchRunner.Measure(() => BenchRunner.Consume(TextureCompatibility.ViewFormatCompatible(t0, t1, caps, TextureSearchFlags.None)), 20000);
            RyurustRuntime.BypassNative = false;
            var (_, rsNs) = BenchRunner.Measure(() => BenchRunner.Consume(TextureCompatibility.ViewFormatCompatible(t0, t1, caps, TextureSearchFlags.None)), 20000);

            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-texture-matcher", "ViewFormatCompatible matrix", mismatches == 0, mismatches == 0 ? "225/225 pairs" : $"{mismatches} diffs", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }

        private static byte[] MakeCompositeRgba(int len)
        {
            byte[] buf = new byte[len];
            int pixels = len / 4;
            for (int i = 0; i < pixels; i++)
            {
                int x = i & 63;
                int y = (i >> 6) & 63;
                int region = (i >> 12) & 3;
                uint h = (uint)(i * 2654435761u);
                byte r, g, b, a;
                switch (region)
                {
                    case 0: // gradient + opaque
                        r = (byte)(x * 4);
                        g = (byte)(y * 4);
                        b = (byte)((x + y) * 2);
                        a = 255;
                        break;
                    case 1: // checkerboard + opaque
                        byte v = ((x ^ y) & 4) != 0 ? (byte)230 : (byte)28;
                        r = v;
                        g = (byte)(255 - v);
                        b = (byte)((h >> 8) & 0xFF);
                        a = 255;
                        break;
                    case 2: // pseudo-random noise + opaque
                        r = (byte)(h & 0xFF);
                        g = (byte)((h >> 8) & 0xFF);
                        b = (byte)((h >> 16) & 0xFF);
                        a = 255;
                        break;
                    default: // semi-transparent alpha gradient
                        r = (byte)(x * 4);
                        g = (byte)(y * 4);
                        b = (byte)((h >> 24) & 0xFF);
                        a = (byte)((i & 31) == 0 ? 255 : ((x * 4 + 17) & 0xFF));
                        break;
                }
                int o = i * 4;
                buf[o + 0] = r;
                buf[o + 1] = g;
                buf[o + 2] = b;
                buf[o + 3] = a;
            }
            return buf;
        }

        private static byte[] MakeValidAstcBlocks(int blockCount)
        {
            const int poolSize = 64;
            byte[] pool = new byte[poolSize * 16];
            // Fill 32 deterministic varied void-extent LDR blocks (even slots).
            for (int slot = 0; slot < poolSize; slot += 2)
            {
                int o = slot * 16;
                pool[o + 0] = 0xFC;
                pool[o + 1] = 0xFD;
                pool[o + 2] = 0xFF;
                pool[o + 3] = 0xFF;
                pool[o + 4] = 0xFF;
                pool[o + 5] = 0xFF;
                pool[o + 6] = 0xFF;
                pool[o + 7] = 0xFF;
                byte r = (byte)((slot * 37) & 0xFF);
                byte g = (byte)((slot * 73 + 41) & 0xFF);
                byte b = (byte)((slot * 113 + 89) & 0xFF);
                byte a = (slot & 3) == 0 ? (byte)((slot * 19 + 55) & 0xFF) : (byte)0xFF;
                pool[o + 8] = r; pool[o + 9] = r;
                pool[o + 10] = g; pool[o + 11] = g;
                pool[o + 12] = b; pool[o + 13] = b;
                pool[o + 14] = a; pool[o + 15] = a;
            }

            // Fill 32 valid high-variance non-void-extent ASTC 8x8 blocks (odd slots) so BC7 exercises Modes 1/4/7.
            byte[] cand = new byte[16];
            ulong rng = 0x9E37_79B9_7F4A_7C15UL;
            int oddSlot = 1;
            int attempts = 0;
            while (oddSlot < poolSize && attempts < 20000)
            {
                attempts++;
                rng ^= rng << 13;
                rng ^= rng >> 7;
                rng ^= rng << 17;
                BitConverter.TryWriteBytes(cand.AsSpan(0, 8), rng);
                rng ^= rng << 13;
                rng ^= rng >> 7;
                rng ^= rng << 17;
                BitConverter.TryWriteBytes(cand.AsSpan(8, 8), rng);

                if ((cand[0] & 0xFF) == 0xFC && (cand[1] & 0x01) == 0x01)
                {
                    continue;
                }

                if (AstcDecoder.TryDecodeToRgba8(cand, 8, 8, 8, 8, 1, 1, 1, out Span<byte> dec) && dec.Length >= 256)
                {
                    byte minR = 255, maxR = 0;
                    for (int px = 0; px < 256; px += 4)
                    {
                        if (dec[px] < minR) minR = dec[px];
                        if (dec[px] > maxR) maxR = dec[px];
                    }
                    if (maxR - minR >= 24)
                    {
                        cand.CopyTo(pool, oddSlot * 16);
                        oddSlot += 2;
                    }
                }
            }

            byte[] buf = new byte[blockCount * 16];
            for (int i = 0; i < blockCount; i++)
            {
                int srcOff = (i & (poolSize - 1)) * 16;
                Buffer.BlockCopy(pool, srcOff, buf, i * 16, 16);
            }
            return buf;
        }

        private static double ComputePsnr(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
        {
            if (a.Length != b.Length || a.Length == 0)
            {
                return 0.0;
            }
            double sse = 0.0;
            for (int i = 0; i < a.Length; i++)
            {
                double d = a[i] - b[i];
                sse += d * d;
            }
            if (sse <= 0.0)
            {
                return 99.99;
            }
            double mse = sse / a.Length;
            return 10.0 * Math.Log10((255.0 * 255.0) / mse);
        }

        private static bool OpaqueAlphaExact(ReadOnlySpan<byte> srcRgba, ReadOnlySpan<byte> decRgba)
        {
            if (srcRgba.Length != decRgba.Length)
            {
                return false;
            }
            for (int i = 3; i < srcRgba.Length; i += 4)
            {
                if (srcRgba[i] == 255 && decRgba[i] != 255)
                {
                    return false;
                }
            }
            return true;
        }
    }
}
