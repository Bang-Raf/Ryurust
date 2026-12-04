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
    }
}
