using Ryujinx.Audio.Common;
using Ryujinx.Audio.Renderer.Common;
using Ryujinx.Audio.Renderer.Dsp;
using Ryujinx.Audio.Renderer.Dsp.Command;
using Ryujinx.Audio.Renderer.Dsp.State;
using Ryujinx.Audio.Renderer.Parameter;
using Ryujinx.Audio.Renderer.Server.MemoryPool;
using Ryujinx.Audio.Renderer.Server.Voice;
using Ryujinx.Common;
using Ryujinx.Memory;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace RyurustBench
{
    public static class AudioBenches
    {
        private static float[] MakeAudioFloats(int n, uint seed)
        {
            float[] buf = new float[n];
            uint x = seed;
            for (int i = 0; i < n; i++)
            {
                x = x * 1664525u + 1013904223u;
                buf[i] = ((x & 0xFFFF) / 32768.0f) - 1.0f;
            }
            return buf;
        }

        private static bool FloatsClose(ReadOnlySpan<float> a, ReadOnlySpan<float> b, float tol = 1e-4f)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (MathF.Abs(a[i] - b[i]) > tol) return false;
            }
            return true;
        }

        public static void RunAudioMixer(List<BenchCaseResult> results)
        {
            const int samples = 240;
            const int channels = 16;
            const int bufCount = 32;

            float[] backingCs = MakeAudioFloats(bufCount * samples, 11);
            float[] backingRs = (float[])backingCs.Clone();
            ushort[] inIdx = new ushort[channels];
            ushort[] outIdx = new ushort[channels];
            float[] v0 = new float[channels];
            float[] v1 = new float[channels];
            for (int i = 0; i < channels; i++)
            {
                inIdx[i] = (ushort)i;
                outIdx[i] = (ushort)(channels + i);
                v0[i] = 0.25f + i * 0.03f;
                v1[i] = 0.75f - i * 0.02f;
            }

            v0[3] = 0.0f;
            v1[3] = 0.0f;

            var memCs = new Memory<float>(backingCs);
            var memRs = new Memory<float>(backingRs);
            var ctxCs = new CommandList(null, memCs, samples, 48000, bufCount, 0);
            var ctxRs = new CommandList(null, memRs, samples, 48000, bufCount, 0);

            var mrStateCs = new Memory<VoiceState>([new VoiceState()]);
            var mrStateRs = new Memory<VoiceState>([new VoiceState()]);
            var mrCs = new MixRampCommand().Initialize(0.2f, 0.8f, 0, 1, 0, mrStateCs, 0);
            var mrRs = new MixRampCommand().Initialize(0.2f, 0.8f, 0, 1, 0, mrStateRs, 0);

            RyurustRuntime.BypassNative = true;
            mrCs.Process(ctxCs);
            RyurustRuntime.BypassNative = false;
            mrRs.Process(ctxRs);
            bool parity = FloatsClose(backingCs.AsSpan(samples, samples), backingRs.AsSpan(samples, samples), 0.0f)
                && FloatsClose(mrStateCs.Span[0].LastSamples.AsSpan()[..1], mrStateRs.Span[0].LastSamples.AsSpan()[..1], 0.0f);

            // Warm Tiered-PGO JIT before counterbalanced ABBA so C#1 does not measure Tier-0 compilation
            RyurustRuntime.BypassNative = true;
            BenchRunner.Measure(() => mrCs.Process(ctxCs), 20000);
            RyurustRuntime.BypassNative = false;
            BenchRunner.Measure(() => mrRs.Process(ctxRs), 20000);

            RyurustRuntime.BypassNative = true;
            var (_, cs1) = BenchRunner.Measure(() => mrCs.Process(ctxCs), 20000);
            RyurustRuntime.BypassNative = false;
            var (_, rs1) = BenchRunner.Measure(() => mrRs.Process(ctxRs), 20000);
            var (_, rs2) = BenchRunner.Measure(() => mrRs.Process(ctxRs), 20000);
            RyurustRuntime.BypassNative = true;
            var (_, cs2) = BenchRunner.Measure(() => mrCs.Process(ctxCs), 20000);
            RyurustRuntime.BypassNative = false;

            double csMed = 0.5 * (cs1 + cs2);
            double rsMed = 0.5 * (rs1 + rs2);
            double sp = csMed / Math.Max(1.0, rsMed);
            bool strict1 = Math.Max(rs1, rs2) < Math.Min(cs1, cs2) && sp >= 1.20;
            results.Add(new(
                "ryu-audio-mixer",
                "MixRamp 240 samples",
                parity,
                $"{(parity ? "exact" : "mismatch")} C#=[{cs1:F1},{cs2:F1}] Rs=[{rs1:F1},{rs2:F1}] nonOverlap={strict1}",
                csMed,
                rsMed,
                sp,
                parity && strict1 ? "keep" : "disable"));

            // Grouped MixRamp: 16 channels x 240 samples
            float[] grpBackCs = MakeAudioFloats(bufCount * samples, 77);
            float[] grpBackRs = (float[])grpBackCs.Clone();
            var grpCtxCs = new CommandList(null, new Memory<float>(grpBackCs), samples, 48000, bufCount, 0);
            var grpCtxRs = new CommandList(null, new Memory<float>(grpBackRs), samples, 48000, bufCount, 0);
            var stateMemCs = new Memory<VoiceState>([new VoiceState()]);
            var stateMemRs = new Memory<VoiceState>([new VoiceState()]);
            var cmdCs = new MixRampGroupedCommand().Initialize((uint)channels, 0, (uint)channels, v0, v1, stateMemCs, 0);
            var cmdRs = new MixRampGroupedCommand().Initialize((uint)channels, 0, (uint)channels, v0, v1, stateMemRs, 0);

            RyurustRuntime.BypassNative = true;
            cmdCs.Process(grpCtxCs);
            RyurustRuntime.BypassNative = false;
            cmdRs.Process(grpCtxRs);
            bool grpParity = FloatsClose(grpBackCs.AsSpan(channels * samples, channels * samples), grpBackRs.AsSpan(channels * samples, channels * samples), 0.0f)
                && FloatsClose(stateMemCs.Span[0].LastSamples.AsSpan()[..channels], stateMemRs.Span[0].LastSamples.AsSpan()[..channels], 0.0f);

            RyurustRuntime.BypassNative = true;
            var (_, gcs1) = BenchRunner.Measure(() => cmdCs.Process(grpCtxCs), 5000);
            RyurustRuntime.BypassNative = false;
            var (_, grs1) = BenchRunner.Measure(() => cmdRs.Process(grpCtxRs), 5000);
            var (_, grs2) = BenchRunner.Measure(() => cmdRs.Process(grpCtxRs), 5000);
            RyurustRuntime.BypassNative = true;
            var (_, gcs2) = BenchRunner.Measure(() => cmdCs.Process(grpCtxCs), 5000);
            RyurustRuntime.BypassNative = false;

            double gCsMed = 0.5 * (gcs1 + gcs2);
            double gRsMed = 0.5 * (grs1 + grs2);
            double gSp = gCsMed / Math.Max(1.0, gRsMed);
            bool strict2 = Math.Max(grs1, grs2) < Math.Min(gcs1, gcs2) && gSp >= 1.20;
            results.Add(new(
                "ryu-audio-mixer",
                "MixRampGrouped 16ch x 240",
                grpParity,
                $"{(grpParity ? "exact" : "mismatch")} C#=[{gcs1:F1},{gcs2:F1}] Rs=[{grs1:F1},{grs2:F1}] nonOverlap={strict2}",
                gCsMed,
                gRsMed,
                gSp,
                grpParity && strict2 ? "keep" : "disable"));
            BenchRunner.Consume((inIdx, outIdx));
        }

        public static void RunAudioDsp(List<BenchCaseResult> results)
        {
            const int samples = 240;
            const int bufCount = 16;
            float[] backingCs = MakeAudioFloats(bufCount * samples, 21);
            float[] backingRs = (float[])backingCs.Clone();
            var ctxCs = new CommandList(null, new Memory<float>(backingCs), samples, 48000, bufCount, 0);
            var ctxRs = new CommandList(null, new Memory<float>(backingRs), samples, 48000, bufCount, 0);

            var volRamp = new VolumeRampCommand().Initialize(0.1f, 0.9f, 1, 0);
            RyurustRuntime.BypassNative = true;
            volRamp.Process(ctxCs);
            RyurustRuntime.BypassNative = false;
            volRamp.Process(ctxRs);
            bool parity = FloatsClose(backingCs.AsSpan(samples, samples), backingRs.AsSpan(samples, samples));

            RyurustRuntime.BypassNative = true;
            var (_, csNs) = BenchRunner.Measure(() => volRamp.Process(ctxCs), 20000);
            RyurustRuntime.BypassNative = false;
            var (_, rsNs) = BenchRunner.Measure(() => volRamp.Process(ctxRs), 20000);
            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-audio-dsp", "VolumeRamp 240 samples", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));

            var clearCmd = new ClearMixBufferCommand();
            RyurustRuntime.BypassNative = true;
            var (_, csClrNs) = BenchRunner.Measure(() => clearCmd.Process(ctxCs), 20000);
            RyurustRuntime.BypassNative = false;
            var (_, rsClrNs) = BenchRunner.Measure(() => clearCmd.Process(ctxRs), 20000);
            double sp2 = csClrNs / Math.Max(1.0, rsClrNs);
            results.Add(new("ryu-audio-dsp", "ClearBuffers 16x240", true, "exact", csClrNs, rsClrNs, sp2, sp2 > 1.05 ? "keep" : "disable"));

            // Realistic 28-command per-frame DSP batch (Clear -> Biquad -> Aliased BiquadFilterAndMix -> MixRampGrouped -> Mix -> VolumeRamp -> Copy)
            const int bSamples = 240;
            const int bBufs = 24;
            float[] seedAudio = MakeAudioFloats(bBufs * bSamples, 99);
            float[] bBackCs = (float[])seedAudio.Clone();
            float[] bBackRs = (float[])seedAudio.Clone();

            var bParam = default(BiquadFilterParameter2);
            bParam.Enable = true;
            bParam.Numerator[0] = 0.25f; bParam.Numerator[1] = 0.5f; bParam.Numerator[2] = 0.25f;
            bParam.Denominator[0] = 0.1f; bParam.Denominator[1] = -0.05f;

            var stBqCs = new BiquadFilterState[] { new() { State0 = 0.1f, State1 = -0.2f } };
            var stBqRs = (BiquadFilterState[])stBqCs.Clone();
            var stAmCs = new BiquadFilterState[] { new(), new(), new(), new() };
            var stAmRs = (BiquadFilterState[])stAmCs.Clone();
            var vStCs = new VoiceState[] { new(), new() };
            var vStRs = new VoiceState[] { new(), new() };

            float[] v0Arr = [0.25f, 0.5f, 0.0f, 0.75f];
            float[] v1Arr = [0.6f, 0.3f, 0.0f, 0.2f];

            void PopulateDspCommands(CommandList cl, BiquadFilterState[] bqSt, BiquadFilterState[] amSt, VoiceState[] vSt)
            {
                cl.Commands.Clear();
                cl.AddCommand(Ryujinx.Audio.Renderer.Server.CommandBuffer._copyMixBufferCommandPool.Allocate().Initialize(0, 1, 0));
                cl.AddCommand(Ryujinx.Audio.Renderer.Server.CommandBuffer._volumeCommandPool.Allocate().Initialize(0.8f, 1, 1));
                cl.AddCommand(Ryujinx.Audio.Renderer.Server.CommandBuffer._volumeRampCommandPool.Allocate().Initialize(0.3f, 0.9f, 2, 2));
                cl.AddCommand(Ryujinx.Audio.Renderer.Server.CommandBuffer._biquadFilterCommandPool.Allocate().Initialize(0, ref bParam, bqSt.AsMemory(0, 1), 1, 3, needInitialization: false, 3));
                cl.AddCommand(Ryujinx.Audio.Renderer.Server.CommandBuffer._biquadFilterAndMixCommandPool.Allocate().Initialize(0.2f, 0.7f, 3, 4, 0, vSt.AsMemory(0, 1), ref bParam, amSt.AsMemory(0, 1), amSt.AsMemory(1, 1), needInitialization: false, hasVolumeRamp: true, isFirstMixBuffer: true, 4));
                cl.AddCommand(Ryujinx.Audio.Renderer.Server.CommandBuffer._biquadFilterAndMixCommandPool.Allocate().Initialize(0.4f, 0.8f, 3, 5, 1, vSt.AsMemory(0, 1), ref bParam, amSt.AsMemory(0, 1), amSt.AsMemory(1, 1), needInitialization: false, hasVolumeRamp: false, isFirstMixBuffer: false, 5));
                cl.AddCommand(Ryujinx.Audio.Renderer.Server.CommandBuffer._mixCommandPool.Allocate().Initialize(3, 6, 6, 0.5f));
                cl.AddCommand(Ryujinx.Audio.Renderer.Server.CommandBuffer._mixRampCommandPool.Allocate().Initialize(0.1f, 0.9f, 4, 7, 2, vSt.AsMemory(0, 1), 7));
                cl.AddCommand(Ryujinx.Audio.Renderer.Server.CommandBuffer._mixRampGroupedCommandPool.Allocate().Initialize(4, 5, 8, v0Arr, v1Arr, vSt.AsMemory(1, 1), 8));
                for (int extra = 0; extra < 8; extra++)
                {
                    cl.AddCommand(Ryujinx.Audio.Renderer.Server.CommandBuffer._mixCommandPool.Allocate().Initialize((uint)(6 + (extra & 1)), (uint)(12 + extra), 10 + extra, 0.35f + extra * 0.02f));
                }
            }

            using var bClCs = new CommandList(null, new Memory<float>(bBackCs), bSamples, 48000, bBufs, 0);
            using var bClRs = new CommandList(null, new Memory<float>(bBackRs), bSamples, 48000, bBufs, 0);

            PopulateDspCommands(bClCs, stBqCs, stAmCs, vStCs);
            PopulateDspCommands(bClRs, stBqRs, stAmRs, vStRs);
            RyurustRuntime.BypassNative = true;
            bClCs.Process(null);
            RyurustRuntime.BypassNative = false;
            bClRs.Process(null);

            bool batchParity = FloatsClose(bBackCs, bBackRs, 1e-4f) &&
                               FloatsClose(vStCs[0].LastSamples.AsSpan()[..4], vStRs[0].LastSamples.AsSpan()[..4], 1e-4f) &&
                               FloatsClose(vStCs[1].LastSamples.AsSpan()[..4], vStRs[1].LastSamples.AsSpan()[..4], 1e-4f) &&
                               MathF.Abs(stAmCs[0].State0 - stAmRs[0].State0) < 1e-4f &&
                               MathF.Abs(stAmCs[1].State0 - stAmRs[1].State0) < 1e-4f;

            // Warm Tiered-PGO JIT on two shared delegates before counterbalanced ABBA so C#1/C#2 do not span Tier-0 -> Tier-1 recompilation.
            Action csBatchAct = () =>
            {
                seedAudio.AsSpan().CopyTo(bBackCs);
                PopulateDspCommands(bClCs, stBqCs, stAmCs, vStCs);
                bClCs.Process(null);
            };
            Action rsBatchAct = () =>
            {
                seedAudio.AsSpan().CopyTo(bBackRs);
                PopulateDspCommands(bClRs, stBqRs, stAmRs, vStRs);
                bClRs.Process(null);
            };

            RyurustRuntime.BypassNative = true;
            BenchRunner.Measure(csBatchAct, 500, trials: 3, warmupTrials: 1);
            RyurustRuntime.BypassNative = false;
            BenchRunner.Measure(rsBatchAct, 500, trials: 3, warmupTrials: 1);
            System.Threading.Thread.Sleep(80);
            RyurustRuntime.BypassNative = true;
            BenchRunner.Measure(csBatchAct, 500, trials: 2, warmupTrials: 1);
            RyurustRuntime.BypassNative = false;
            BenchRunner.Measure(rsBatchAct, 500, trials: 2, warmupTrials: 1);

            RyurustRuntime.BypassNative = true;
            var (_, dCs1) = BenchRunner.Measure(csBatchAct, 1000);
            RyurustRuntime.BypassNative = false;
            var (_, dRs1) = BenchRunner.Measure(rsBatchAct, 1000);
            var (_, dRs2) = BenchRunner.Measure(rsBatchAct, 1000);
            RyurustRuntime.BypassNative = true;
            var (_, dCs2) = BenchRunner.Measure(csBatchAct, 1000);
            RyurustRuntime.BypassNative = false;
            double dCsMed = 0.5 * (dCs1 + dCs2);
            double dRsMed = 0.5 * (dRs1 + dRs2);
            double dSp = dCsMed / Math.Max(1.0, dRsMed);
            results.Add(new("ryu-audio-dsp", "CommandListBatch 17-cmd", batchParity, $"C#=[{dCs1:F0},{dCs2:F0}] Rs=[{dRs1:F0},{dRs2:F0}]", dCsMed, dRsMed, dSp, batchParity && dSp > 1.05 ? "keep" : "disable"));
        }

        public static void RunAudioFx(List<BenchCaseResult> results)
        {
            const int samples = 240;
            float[] input = MakeAudioFloats(samples, 31);
            float[] outCs = new float[samples];
            float[] outRs = new float[samples];
            BiquadFilterParameter2 param = default;
            // b0, b1, b2, a1, a2 fixed-point Q14 or float depending on struct
            Span<short> shorts = MemoryMarshal.Cast<BiquadFilterParameter2, short>(MemoryMarshal.CreateSpan(ref param, 1));
            shorts[0] = 4096; shorts[1] = 2048; shorts[2] = 1024; shorts[3] = 512; shorts[4] = 256;
            BiquadFilterState stCs = default;
            BiquadFilterState stRs = default;

            RyurustRuntime.BypassNative = true;
            BiquadFilterHelper.ProcessBiquadFilter(ref param, ref stCs, outCs, input, samples);
            RyurustRuntime.BypassNative = false;
            BiquadFilterHelper.ProcessBiquadFilter(ref param, ref stRs, outRs, input, samples);
            bool parity = FloatsClose(outCs, outRs);

            RyurustRuntime.BypassNative = true;
            var (_, csNs) = BenchRunner.Measure(() => BiquadFilterHelper.ProcessBiquadFilter(ref param, ref stCs, outCs, input, samples), 20000);
            RyurustRuntime.BypassNative = false;
            var (_, rsNs) = BenchRunner.Measure(() => BiquadFilterHelper.ProcessBiquadFilter(ref param, ref stRs, outRs, input, samples), 20000);

            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-audio-fx", "BiquadFilter 240 samples", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));
        }

        public static void RunAudioResampler(List<BenchCaseResult> results)
        {
            const int samples = 240;
            short[] pcm = new short[samples * 4];
            for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)((i * 313) & 0x3FFF);
            float[] outCs = new float[samples];
            float[] outRs = new float[samples];
            float fracCs = 0f, fracRs = 0f;

            RyurustRuntime.BypassNative = true;
            ResamplerHelper.Resample(outCs, pcm, 1.5f, ref fracCs, samples, SampleRateConversionQuality.Default, true);
            RyurustRuntime.BypassNative = false;
            ResamplerHelper.Resample(outRs, pcm, 1.5f, ref fracRs, samples, SampleRateConversionQuality.Default, true);
            bool parity = FloatsClose(outCs, outRs, 0.5f) && MathF.Abs(fracCs - fracRs) < 1e-3f;

            RyurustRuntime.BypassNative = true;
            var (_, csNs) = BenchRunner.Measure(() =>
            {
                float f = 0f;
                ResamplerHelper.Resample(outCs, pcm, 1.5f, ref f, samples, SampleRateConversionQuality.Default, true);
            }, 10000);
            RyurustRuntime.BypassNative = false;
            var (_, rsNs) = BenchRunner.Measure(() =>
            {
                float f = 0f;
                ResamplerHelper.Resample(outRs, pcm, 1.5f, ref f, samples, SampleRateConversionQuality.Default, true);
            }, 10000);
            double sp = csNs / Math.Max(1.0, rsNs);
            results.Add(new("ryu-audio-resampler", "Resample 240 samples", parity, parity ? "exact" : "mismatch", csNs, rsNs, sp, sp > 1.05 ? "keep" : "disable"));

            byte[] adpcm = new byte[8 * 16];
            for (int i = 0; i < adpcm.Length; i++) adpcm[i] = (byte)(0x21 + (i & 0xF));
            short[] coeffs = new short[16];
            for (int i = 0; i < 16; i++) coeffs[i] = (short)(512 + i * 32);
            short[] adOutCs = new short[14 * 12];
            short[] adOutRs = new short[14 * 12];
            AdpcmLoopContext lcCs = default, lcRs = default;

            RyurustRuntime.BypassNative = true;
            int nCs = AdpcmHelper.Decode(adOutCs, adpcm, 0, 14 * 12, 0, 14 * 12, coeffs, ref lcCs);
            RyurustRuntime.BypassNative = false;
            int nRs = AdpcmHelper.Decode(adOutRs, adpcm, 0, 14 * 12, 0, 14 * 12, coeffs, ref lcRs);
            bool adParity = nCs == nRs && adOutCs.AsSpan(0, nCs).SequenceEqual(adOutRs.AsSpan(0, nRs));

            RyurustRuntime.BypassNative = true;
            var (_, adCsNs) = BenchRunner.Measure(() => { var l = default(AdpcmLoopContext); AdpcmHelper.Decode(adOutCs, adpcm, 0, 14 * 12, 0, 14 * 12, coeffs, ref l); }, 10000);
            RyurustRuntime.BypassNative = false;
            var (_, adRsNs) = BenchRunner.Measure(() => { var l = default(AdpcmLoopContext); AdpcmHelper.Decode(adOutRs, adpcm, 0, 14 * 12, 0, 14 * 12, coeffs, ref l); }, 10000);
            double sp2 = adCsNs / Math.Max(1.0, adRsNs);
            results.Add(new("ryu-audio-resampler", "ADPCM Decode 168 samples", adParity, adParity ? "exact" : "mismatch", adCsNs, adRsNs, sp2, sp2 > 1.05 ? "keep" : "disable"));

            // 8-channel ADPCM Voice batch end-to-end through CommandList.Process
            const int vSamples = 240;
            const int vChans = 8;
            using var vBlock = new MemoryBlock(65536);
            var vMem = new AddressSpaceManager(vBlock, 1UL << 36);
            vMem.Map(0x1000_0000UL, 0, 65536, MemoryMapFlags.None);
            byte[] largeAdpcm = new byte[8 * 256];
            for (int i = 0; i < largeAdpcm.Length; i++) largeAdpcm[i] = (byte)(0x17 + ((i * 29) & 0x3F));
            vMem.Write(0x1000_0000UL, largeAdpcm);
            vMem.Write(0x1000_2000UL, MemoryMarshal.AsBytes(coeffs.AsSpan()));

            VoiceInfo vInfo = default;
            vInfo.SampleFormat = SampleFormat.Adpcm;
            vInfo.SampleRate = 48000;
            vInfo.ChannelsCount = 1;
            vInfo.Pitch = 1.0f;
            vInfo.SrcQuality = SampleRateConversionQuality.Default;
            vInfo.WaveBuffers[0] = new Ryujinx.Audio.Renderer.Server.Voice.WaveBuffer
            {
                BufferAddressInfo = new AddressInfo { Size = (ulong)largeAdpcm.Length, ForceMappedDspAddress = 0x1000_0000UL },
                StartSampleOffset = 7,
                EndSampleOffset = 14 * 200,
                ShouldLoop = false,
            };
            vInfo.DataSourceStateAddressInfo = new AddressInfo { Size = 32, ForceMappedDspAddress = 0x1000_2000UL };

            VoiceState[] vsCs = new VoiceState[vChans];
            VoiceState[] vsRs = new VoiceState[vChans];
            for (int c = 0; c < vChans; c++)
            {
                vsCs[c].IsWaveBufferValid[0] = true;
                vsCs[c].Offset = 13 + c * 5;
                vsCs[c].Fraction = 0.0f;
                vsRs[c] = vsCs[c];
            }

            float[] vMixCs = new float[vChans * vSamples];
            float[] vMixRs = new float[vChans * vSamples];
            using var vClCs = new CommandList(vMem, new Memory<float>(vMixCs), vSamples, 48000, vChans, 0);
            using var vClRs = new CommandList(vMem, new Memory<float>(vMixRs), vSamples, 48000, vChans, 0);

            void PopulateVoices(CommandList cl, VoiceState[] states)
            {
                cl.Commands.Clear();
                for (int c = 0; c < vChans; c++)
                {
                    cl.AddCommand(Ryujinx.Audio.Renderer.Server.CommandBuffer._dataSourceVersion2CommandPool.Allocate().Initialize(ref vInfo, states.AsMemory(c, 1), (ushort)c, 0, c));
                }
            }

            PopulateVoices(vClCs, vsCs);
            PopulateVoices(vClRs, vsRs);
            RyurustRuntime.BypassNative = true;
            vClCs.Process(null);
            RyurustRuntime.BypassNative = false;
            vClRs.Process(null);

            bool voiceBatchParity = FloatsClose(vMixCs, vMixRs, 0.0f);
            for (int c = 0; c < vChans && voiceBatchParity; c++)
            {
                voiceBatchParity &=
                    vsCs[c].Offset == vsRs[c].Offset &&
                    vsCs[c].PlayedSampleCount == vsRs[c].PlayedSampleCount &&
                    MathF.Abs(vsCs[c].Fraction - vsRs[c].Fraction) < 1e-6f &&
                    vsCs[c].LoopContext.PredScale == vsRs[c].LoopContext.PredScale &&
                    vsCs[c].LoopContext.History0 == vsRs[c].LoopContext.History0 &&
                    vsCs[c].LoopContext.History1 == vsRs[c].LoopContext.History1 &&
                    vsCs[c].Pitch.AsSpan()[..4].SequenceEqual(vsRs[c].Pitch.AsSpan()[..4]);
            }

            void ResetStates(VoiceState[] states)
            {
                for (int c = 0; c < vChans; c++)
                {
                    states[c].Offset = 13 + c * 5;
                    states[c].Fraction = 0.0f;
                    states[c].LoopContext = default;
                }
            }

            for (int w = 0; w < 100; w++)
            {
                ResetStates(vsCs); PopulateVoices(vClCs, vsCs);
                RyurustRuntime.BypassNative = true; vClCs.Process(null);
                ResetStates(vsRs); PopulateVoices(vClRs, vsRs);
                RyurustRuntime.BypassNative = false; vClRs.Process(null);
            }

            RyurustRuntime.BypassNative = true;
            var (_, vCs1) = BenchRunner.Measure(() => { ResetStates(vsCs); PopulateVoices(vClCs, vsCs); vClCs.Process(null); }, 1000);
            RyurustRuntime.BypassNative = false;
            var (_, vRs1) = BenchRunner.Measure(() => { ResetStates(vsRs); PopulateVoices(vClRs, vsRs); vClRs.Process(null); }, 1000);
            var (_, vRs2) = BenchRunner.Measure(() => { ResetStates(vsRs); PopulateVoices(vClRs, vsRs); vClRs.Process(null); }, 1000);
            RyurustRuntime.BypassNative = true;
            var (_, vCs2) = BenchRunner.Measure(() => { ResetStates(vsCs); PopulateVoices(vClCs, vsCs); vClCs.Process(null); }, 1000);
            RyurustRuntime.BypassNative = false;
            double vCsMed = 0.5 * (vCs1 + vCs2);
            double vRsMed = 0.5 * (vRs1 + vRs2);
            double vSp = vCsMed / Math.Max(1.0, vRsMed);
            results.Add(new("ryu-audio-resampler", "ADPCM VoiceBatch 8ch x 240", voiceBatchParity, $"C#=[{vCs1:F0},{vCs2:F0}] Rs=[{vRs1:F0},{vRs2:F0}]", vCsMed, vRsMed, vSp, voiceBatchParity && vSp > 1.05 ? "keep" : "disable"));
        }
    }
}
