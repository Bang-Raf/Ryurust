using Ryujinx.Common;
using Ryujinx.Graphics.Nvdec.Vp9;
using Ryujinx.Graphics.Nvdec.Vp9.Dsp;
using Ryujinx.Graphics.Vic;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace RyurustBench
{
    public static class VideoBenches
    {
        public static void RunNvdec(List<BenchCaseResult> results)
        {
            int[] coeffs = new int[256];
            for (int i = 0; i < coeffs.Length; i++) coeffs[i] = ((i * 73) % 200) - 100;
            byte[] dstCs = new byte[16 * 16];
            byte[] dstRs = new byte[16 * 16];

            RyurustRuntime.BypassNative = true;
            Idct.Idct16X16Add(coeffs, dstCs, 16, 256);
            RyurustRuntime.BypassNative = false;
            Idct.Idct16X16Add(coeffs, dstRs, 16, 256);
            bool p16 = dstCs.AsSpan().SequenceEqual(dstRs);

            RyurustRuntime.BypassNative = true;
            var (_, csNs) = BenchRunner.Measure(() => { Array.Fill<byte>(dstCs, 128); Idct.Idct16X16Add(coeffs, dstCs, 16, 256); }, 10000);
            RyurustRuntime.BypassNative = false;
            var (_, rsNs) = BenchRunner.Measure(() => { Array.Fill<byte>(dstRs, 128); Idct.Idct16X16Add(coeffs, dstRs, 16, 256); }, 10000);

            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-video-nvdec", "VP9 Idct16x16Add", p16, p16 ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));

            int[] c4 = new int[16];
            for (int i = 0; i < 16; i++) c4[i] = i * 11 - 40;
            byte[] d4Cs = new byte[16], d4Rs = new byte[16];
            RyurustRuntime.BypassNative = true;
            Idct.Idct4X4Add(c4, d4Cs, 4, 16);
            RyurustRuntime.BypassNative = false;
            Idct.Idct4X4Add(c4, d4Rs, 4, 16);
            bool p4 = d4Cs.AsSpan().SequenceEqual(d4Rs);

            RyurustRuntime.BypassNative = true;
            var (_, cs4Ns) = BenchRunner.Measure(() => Idct.Idct4X4Add(c4, d4Cs, 4, 16), 30000);
            RyurustRuntime.BypassNative = false;
            var (_, rs4Ns) = BenchRunner.Measure(() => Idct.Idct4X4Add(c4, d4Rs, 4, 16), 30000);
            double sp4 = cs4Ns / Math.Max(1.0, rs4Ns);
            results.Add(new("ryu-video-nvdec", "VP9 Idct4x4Add", p4, p4 ? "exact" : "mismatch", cs4Ns, rs4Ns, sp4, sp4 > 1.05 ? "keep" : "disable"));
        }

        public static void RunVic(List<BenchCaseResult> results)
        {
            const int w = 640, h = 480;
            NativeVicPixel[] src = new NativeVicPixel[w * h];
            NativeVicPixel[] dstRs = new NativeVicPixel[w * h];
            NativeVicPixel[] dstCs = new NativeVicPixel[w * h];
            for (int i = 0; i < src.Length; i++)
            {
                src[i] = new NativeVicPixel { R = (ushort)(i & 0x3FF), G = (ushort)((i * 3) & 0x3FF), B = (ushort)((i * 7) & 0x3FF), A = 1023 };
            }

            NativeVicRectangle rect = new() { X = 0, Y = 0, Width = w, Height = h };
            NativeVicColorMatrix mtx = new()
            {
                MatrixEnable = 1, RShift = 2,
                Coeff00 = 256, Coeff01 = 0, Coeff02 = 358, Coeff03 = -45824,
                Coeff10 = 256, Coeff11 = -88, Coeff12 = -182, Coeff13 = 34560,
                Coeff20 = 256, Coeff21 = 454, Coeff22 = 0, Coeff23 = -58112,
                ClampLow = 0, ClampHigh = 1023,
            };

            bool ok = NativeVideoVic.TryBlendSurface(dstRs, w, h, src, w, h, rect, mtx);
            void ManagedBlend()
            {
                for (int i = 0; i < src.Length; i++)
                {
                    int x = src[i].R, y = src[i].G, z = src[i].B;
                    int r = ((x * mtx.Coeff00 + y * mtx.Coeff01 + z * mtx.Coeff02) >> mtx.RShift) + mtx.Coeff03 >> 8;
                    int g = ((x * mtx.Coeff10 + y * mtx.Coeff11 + z * mtx.Coeff12) >> mtx.RShift) + mtx.Coeff13 >> 8;
                    int b = ((x * mtx.Coeff20 + y * mtx.Coeff21 + z * mtx.Coeff22) >> mtx.RShift) + mtx.Coeff23 >> 8;
                    dstCs[i] = new NativeVicPixel
                    {
                        R = (ushort)Math.Clamp(r, mtx.ClampLow, mtx.ClampHigh),
                        G = (ushort)Math.Clamp(g, mtx.ClampLow, mtx.ClampHigh),
                        B = (ushort)Math.Clamp(b, mtx.ClampLow, mtx.ClampHigh),
                        A = src[i].A,
                    };
                }
            }
            ManagedBlend();
            bool parity = ok && MemoryMarshal.AsBytes(dstRs.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(dstCs.AsSpan()));

            var (_, csNs) = BenchRunner.Measure(ManagedBlend, 80);
            var (_, rsNs) = BenchRunner.Measure(() => NativeVideoVic.TryBlendSurface(dstRs, w, h, src, w, h, rect, mtx), 80);
            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-video-vic", "BlendSurface 640x480", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }
    }
}
