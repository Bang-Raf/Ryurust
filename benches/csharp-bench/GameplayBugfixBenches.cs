using Ryujinx.Audio.Backends.Common;
using Ryujinx.Audio.Backends.SDL3;
using Ryujinx.Audio.Common;
using Ryujinx.Common;
using Ryujinx.Graphics.GAL;
using Ryujinx.Graphics.Gpu.Image;
using Ryujinx.Graphics.Gpu.Shader;
using Ryujinx.Graphics.Gpu.Shader.DiskCache;
using Ryujinx.Graphics.Shader;
using Ryujinx.Graphics.Shader.CodeGen;
using Ryujinx.Graphics.Shader.CodeGen.Spirv;
using Ryujinx.Graphics.Shader.IntermediateRepresentation;
using Ryujinx.Graphics.Shader.StructuredIr;
using Ryujinx.Graphics.Shader.Translation;
using Ryujinx.Graphics.Vulkan;
using ShaderInstruction = Ryujinx.Graphics.Shader.IntermediateRepresentation.Instruction;
using SpvOp = Spv.Specification.Op;
using SpvBuiltIn = Spv.Specification.BuiltIn;
using SpvDecoration = Spv.Specification.Decoration;
using GpuTextureDescriptor = Ryujinx.Graphics.Gpu.Image.TextureDescriptor;
using ShaderTextureDescriptor = Ryujinx.Graphics.Shader.TextureDescriptor;
using ShaderTextureFormat = Ryujinx.Graphics.Shader.TextureFormat;
using ThreedClassState = Ryujinx.Graphics.Gpu.Engine.Threed.ThreedClassState;
using VkPipelineStageFlags = Silk.NET.Vulkan.PipelineStageFlags;
using VulkanBarrierBatch = Ryujinx.Graphics.Vulkan.BarrierBatch;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace RyurustBench
{
    public static class GameplayBugfixBenches
    {
        public static void Run(List<BenchCaseResult> results)
        {
            RunIntelPushDescriptorChecks(results);
            RunGatherBiasAndShaderCacheChecks(results);
            RunSdl3AudioSyncChecks(results);
            RunRayonAndLauncherChecks(results);
            RunOptimalPolicyConsistencyCheck(results);
            RunSamplerCacheChecks(results);
            RunAttachmentlessFramebufferChecks(results);
            RunFormattedImageFormatChecks(results);
            RunFragmentNonUniformHelperGuardChecks(results);
            RunNullDescriptorImageViewFallbackChecks(results);
            RunStorageImageBarrierAndMaxwellCacheChecks(results);
            RunFragmentDoWhileWatchdogChecks(results);
            RunVulkanEdsAndPipelineSidecarChecks(results);
            RunRc2PipelineAndDescriptorChecks(results);
        }

        private static void RunIntelPushDescriptorChecks(List<BenchCaseResult> results)
        {
            (string Renderer, bool ExpectedArc)[] rendererCases =
            [
                ("Intel(R) Graphics (LNL)", true),
                ("Intel(R) Arc(TM) A770 Graphics", true),
                ("Intel(R) Arc(TM) 140V GPU (LNL)", true),
                ("Intel(R) Graphics (BMG)", true),
                ("Intel(R) Graphics (MTL)", true),
                ("Intel(R) Graphics (ARL)", true),
                ("Intel(R) Graphics (DG2)", true),
                ("Intel(R) Data Center GPU (ATS-M)", true),
                ("Intel(R) Graphics (PTL)", true),
                ("AMD Radeon RX 7900 XTX", false),
                ("NVIDIA GeForce RTX 4070", false),
                ("Apple M3 Max", false),
                (string.Empty, false),
                (null, false),
            ];

            int mismatches = 0;
            foreach (var (renderer, expected) in rendererCases)
            {
                if (VulkanRenderer.IsIntelArcRenderer(renderer) != expected)
                {
                    mismatches++;
                }
            }

            bool lnlLinuxBug = ShaderCollection.HasPushDescriptorsBug(isNvidiaPreTuring: false, isIntelArc: true, isIntelWindows: false, isIntelLinux: true);
            bool lnlWinBug = ShaderCollection.HasPushDescriptorsBug(isNvidiaPreTuring: false, isIntelArc: true, isIntelWindows: true, isIntelLinux: false);
            bool anyIntelLinuxBug = ShaderCollection.HasPushDescriptorsBug(isNvidiaPreTuring: false, isIntelArc: false, isIntelWindows: false, isIntelLinux: true);
            bool cleanGpuBug = ShaderCollection.HasPushDescriptorsBug(isNvidiaPreTuring: false, isIntelArc: false, isIntelWindows: false, isIntelLinux: false);

            bool bugMatrixOk = lnlLinuxBug && lnlWinBug && anyIntelLinuxBug && !cleanGpuBug;
            bool pass = mismatches == 0 && bugMatrixOk;
            results.Add(new(
                "ryu-gameplay-fixes",
                "Intel LNL push descriptor fix",
                pass,
                $"rendererMismatches={mismatches} bugMatrixOk={bugMatrixOk}",
                0,
                0,
                0,
                pass ? "keep" : "fail"));
        }

        private static void RunGatherBiasAndShaderCacheChecks(List<BenchCaseResult> results)
        {
            bool intelBiasOk = VulkanRenderer.GetGatherBiasPrecision(Vendor.Intel, 8u) == 8 &&
                               VulkanRenderer.GetGatherBiasPrecision(Vendor.Intel, 4u) == 4;
            bool amdBiasOk = VulkanRenderer.GetGatherBiasPrecision(Vendor.Amd, 8u) == 8;
            bool nonBiasedOk = VulkanRenderer.GetGatherBiasPrecision(Vendor.Nvidia, 8u) == 0 &&
                               VulkanRenderer.GetGatherBiasPrecision(Vendor.Apple, 8u) == 0 &&
                               VulkanRenderer.GetGatherBiasPrecision(Vendor.Qualcomm, 8u) == 0;
            bool codeGenOk = DiskCacheHostStorage.CodeGenVersion >= 7361u;

            byte[] incBytes = new byte[4099];
            for (int i = 0; i < incBytes.Length; i++)
            {
                incBytes[i] = (byte)(i * 37 + 11);
            }

            bool incrementalHashOk = true;
            foreach (int len in new[] { 0, 1, 8, 63, 64, 65, 128, 240, 241, 1023, 1024, 1025, 2048, 4099 })
            {
                ReadOnlySpan<byte> slice = incBytes.AsSpan(0, len);
                Hash128 expected = Hash128.ComputeHash(slice);

                var hasher = new Hash128.IncrementalXxh3();
                int pos = 0;
                int step = 17;
                while (pos < slice.Length)
                {
                    int chunk = Math.Min(step, slice.Length - pos);
                    hasher.Update(slice.Slice(pos, chunk));
                    pos += chunk;
                    step = (step * 3) % 300 + 7;
                }

                incrementalHashOk &= hasher.Finish() == expected;
            }

            bool pass = intelBiasOk && amdBiasOk && nonBiasedOk && codeGenOk && incrementalHashOk;
            results.Add(new(
                "ryu-gameplay-fixes",
                "Gather bias & shader cache codegen",
                pass,
                $"intel={intelBiasOk} amd={amdBiasOk} othersZero={nonBiasedOk} incHash={incrementalHashOk} codeGen={DiskCacheHostStorage.CodeGenVersion}",
                0,
                0,
                0,
                pass ? "keep" : "fail"));
        }

        private static void RunSdl3AudioSyncChecks(List<BenchCaseResult> results)
        {
            var (readPartial, dropPartial) = SDL3HardwareDeviceSession.ComputeDrainPlan(240, 1024);
            var (readZeroBuf, dropZeroBuf) = SDL3HardwareDeviceSession.ComputeDrainPlan(0, 1024);
            var (readZeroReq, dropZeroReq) = SDL3HardwareDeviceSession.ComputeDrainPlan(240, 0);
            var (readStall, dropStall) = SDL3HardwareDeviceSession.ComputeDrainPlan(7200, 480);
            var (readAudioOut1k, dropAudioOut1k) = SDL3HardwareDeviceSession.ComputeDrainPlan(4096, 1024, 1024);
            var (readAudioOut4k, dropAudioOut4k) = SDL3HardwareDeviceSession.ComputeDrainPlan(19200, 1024, 4800);
            var (readMulti240, dropMulti240) = SDL3HardwareDeviceSession.ComputeDrainPlan(3840, 240, 240);

            int remainingAfterStall = 7200 - dropStall - readStall;
            bool planOk =
                readPartial == 240 && dropPartial == 0 &&
                readZeroBuf == 0 && dropZeroBuf == 0 &&
                readZeroReq == 0 && dropZeroReq == 0 &&
                readStall == 480 &&
                remainingAfterStall == SDL3HardwareDeviceSession.TargetBufferedFrames &&
                readAudioOut1k == 1024 && dropAudioOut1k == 0 &&
                readAudioOut4k == 1024 && dropAudioOut4k == 0 &&
                readMulti240 == 240 && dropMulti240 == 0;

            // Verify AudioDeviceSession frame-aware flush cap:
            // - 1024-frame stereo streams (4096 B/buf) stop after 4 buffers (16384 B).
            // - 240-frame stereo streams (960 B/buf) continue up to 16 buffers (15360 B) so PipeWire cannot starve them.
            bool flushBudgetOk =
                !AudioDeviceSession.ShouldFlushNextBuffer(1, 4, 16, 4UL * 4096UL) &&
                AudioDeviceSession.ShouldFlushNextBuffer(1, 4, 16, 4UL * 960UL) &&
                !AudioDeviceSession.ShouldFlushNextBuffer(1, 16, 16, 15UL * 960UL);

            // Verify duplicate DataPointer aliasing resistance via SourceBuffer reference identity.
            var aliasQueue = new ConcurrentQueue<SDL3AudioBuffer>();
            var aliasBuf0 = new AudioBuffer { DataPointer = 0x8100_0000UL, DataSize = 960 };
            var aliasBuf1 = new AudioBuffer { DataPointer = 0x8100_0000UL, DataSize = 960 };
            aliasQueue.Enqueue(new SDL3AudioBuffer(aliasBuf0, aliasBuf0.DataPointer, 240));
            aliasQueue.Enqueue(new SDL3AudioBuffer(aliasBuf1, aliasBuf1.DataPointer, 240));
            ulong aliasPlayed = 0;
            bool aliasNeedsUpdate = SDL3HardwareDeviceSession.AdvancePlayedBuffers(aliasQueue, 240, ref aliasPlayed);
            bool aliasOk = aliasNeedsUpdate &&
                aliasPlayed == 240 &&
                aliasQueue.TryPeek(out SDL3AudioBuffer nextBuf) &&
                !ReferenceEquals(nextBuf.SourceBuffer, aliasBuf0) &&
                ReferenceEquals(nextBuf.SourceBuffer, aliasBuf1);

            // Verify Optimal descriptor pack threshold rejects small 4-seg/4-buf updates while enabling large ones.
            bool vkDescGateOk =
                !DescriptorSetUpdater.ShouldUseNativeBufferPack(PipelineBase.UniformSetIndex, 4, 96, RyurustRuntime.RuntimeMode.Optimal) &&
                !DescriptorSetUpdater.ShouldUseNativeBufferPack(PipelineBase.UniformSetIndex, 8, 192, RyurustRuntime.RuntimeMode.Optimal) &&
                DescriptorSetUpdater.ShouldUseNativeBufferPack(PipelineBase.UniformSetIndex, 8, 384, RyurustRuntime.RuntimeMode.Optimal) &&
                DescriptorSetUpdater.ShouldUseNativeBufferPack(PipelineBase.UniformSetIndex, 4, 96, RyurustRuntime.RuntimeMode.All) &&
                !DescriptorSetUpdater.ShouldUseNativeBufferPack(PipelineBase.TextureSetIndex, 10, 512, RyurustRuntime.RuntimeMode.Optimal);

            const int bytesPerFrame = 4;
            const int packetFrames = (int)Ryujinx.Audio.Constants.TargetSampleCount; // 240 frames (5 ms)
            byte[] packetBytes = new byte[packetFrames * bytesPerFrame];
            var ring = new DynamicRingBuffer();
            var queue = new ConcurrentQueue<SDL3AudioBuffer>();
            ulong playedSamples = 0;
            ulong totalEnqueuedSamples = 0;
            bool simOk = true;
            int drainTicks = 0;

            for (int i = 0; i < 1000; i++)
            {
                ring.Write(packetBytes, 0, packetBytes.Length);
                queue.Enqueue(new SDL3AudioBuffer((ulong)(i % 4), (ulong)packetFrames));
                totalEnqueuedSamples += (ulong)packetFrames;

                // Periodically simulate a shader stall where callbacks skip several packets before draining.
                if (i % 100 >= 25 && i % 100 <= 26)
                {
                    int reqFrames = (i % 3) switch
                    {
                        0 => 480,
                        1 => 1024,
                        _ => 128,
                    };
                    DrainSimulatedTick(ring, queue, bytesPerFrame, reqFrames, ref playedSamples, ref simOk);
                    drainTicks++;
                }
                else if (i % 100 >= 27)
                {
                    DrainSimulatedTick(ring, queue, bytesPerFrame, 480, ref playedSamples, ref simOk);
                    drainTicks++;
                }
            }

            // Final drain in 480-frame callbacks.
            int safety = 0;
            while (ring.Length > 0 && safety++ < 100)
            {
                DrainSimulatedTick(ring, queue, bytesPerFrame, 480, ref playedSamples, ref simOk);
            }

            simOk &= ring.Length == 0 && queue.IsEmpty && playedSamples == totalEnqueuedSamples && drainTicks > 0;

            bool pass = planOk && flushBudgetOk && aliasOk && vkDescGateOk && simOk;
            results.Add(new(
                "ryu-gameplay-fixes",
                "SDL3 FIFO & latency cap",
                pass,
                $"planOk={planOk} flushOk={flushBudgetOk} aliasOk={aliasOk} vkGate={vkDescGateOk} simOk={simOk} played={playedSamples}/{totalEnqueuedSamples}",
                0,
                0,
                0,
                pass ? "keep" : "fail"));
        }

        private static void DrainSimulatedTick(
            DynamicRingBuffer ring,
            ConcurrentQueue<SDL3AudioBuffer> queue,
            int bytesPerFrame,
            int maxRequestFrames,
            ref ulong playedSamples,
            ref bool ok)
        {
            int bufferedFrames = ring.Length / bytesPerFrame;
            var (readFrames, droppedFrames) = SDL3HardwareDeviceSession.ComputeDrainPlan(bufferedFrames, maxRequestFrames);
            if (droppedFrames > 0)
            {
                ring.Clear(droppedFrames * bytesPerFrame);
            }

            if (readFrames > 0)
            {
                byte[] tmp = new byte[readFrames * bytesPerFrame];
                int readBytes = ring.Read(tmp, 0, tmp.Length);
                if (readBytes != tmp.Length)
                {
                    ok = false;
                }
            }

            ulong consumed = (ulong)(droppedFrames + readFrames);
            SDL3HardwareDeviceSession.AdvancePlayedBuffers(queue, consumed, ref playedSamples);

            int remainingFrames = ring.Length / bytesPerFrame;
            if (droppedFrames > 0 && remainingFrames > SDL3HardwareDeviceSession.TargetBufferedFrames)
            {
                ok = false;
            }
        }

        private static void RunRayonAndLauncherChecks(List<BenchCaseResult> results)
        {
            bool rayonOk =
                RyurustRuntime.DefaultRayonThreads(8) == 4 &&
                RyurustRuntime.DefaultRayonThreads(4) == 2 &&
                RyurustRuntime.DefaultRayonThreads(2) == 2 &&
                RyurustRuntime.DefaultRayonThreads(16) == 6 &&
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RAYON_NUM_THREADS"));

            string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            string scriptPath = Path.Combine(repoRoot, "build", "ryubing-src", "distribution", "linux", "Ryujinx.sh");

            bool syntaxOk = true;
            bool behaviorOk = true;
            if (!OperatingSystem.IsWindows())
            {
                syntaxOk = File.Exists(scriptPath) && RunShellCheck(scriptPath);
                behaviorOk = syntaxOk && TestLauncherBehavior(scriptPath);
            }

            bool pass = rayonOk && syntaxOk && behaviorOk;
            results.Add(new(
                "ryu-gameplay-fixes",
                "Rayon cap & Ryujinx.sh guard",
                pass,
                $"rayonOk={rayonOk} syntaxOk={syntaxOk} behaviorOk={behaviorOk}",
                0,
                0,
                0,
                pass ? "keep" : "fail"));
        }

        private static void RunSamplerCacheChecks(List<BenchCaseResult> results)
        {
            SamplerCreateInfo nonBorderCustomColorA = new(
                MinFilter.Linear,
                MagFilter.Linear,
                false,
                Ryujinx.Graphics.GAL.AddressMode.Clamp,
                Ryujinx.Graphics.GAL.AddressMode.Repeat,
                Ryujinx.Graphics.GAL.AddressMode.ClampToEdge,
                CompareMode.None,
                CompareOp.Less,
                new ColorF(0.12f, 0.34f, 0.56f, 0.78f),
                0f,
                15f,
                -0.0f,
                1f);

            SamplerCreateInfo nonBorderCustomColorB = new(
                MinFilter.Linear,
                MagFilter.Linear,
                true,
                Ryujinx.Graphics.GAL.AddressMode.ClampToEdge,
                Ryujinx.Graphics.GAL.AddressMode.Repeat,
                Ryujinx.Graphics.GAL.AddressMode.ClampToEdge,
                CompareMode.None,
                CompareOp.Greater,
                new ColorF(0.9f, 0.2f, 0.1f, 0.5f),
                3f,
                9f,
                0.0f,
                1f);

            var keyA = SamplerHolder.BuildKey(nonBorderCustomColorA, supportsCustomBorderColor: true);
            var keyB = SamplerHolder.BuildKey(nonBorderCustomColorB, supportsCustomBorderColor: true);
            bool nonBorderSkipOk = keyA.Equals(keyB) && !keyA.UseCustomBorderColor;

            SamplerCreateInfo invalidLodInfo = new(
                MinFilter.LinearMipmapLinear,
                MagFilter.Linear,
                false,
                Ryujinx.Graphics.GAL.AddressMode.ClampToEdge,
                Ryujinx.Graphics.GAL.AddressMode.ClampToEdge,
                Ryujinx.Graphics.GAL.AddressMode.ClampToEdge,
                CompareMode.None,
                CompareOp.Always,
                new ColorF(0f, 0f, 0f, 0f),
                12f,
                3f,
                float.NaN,
                1f);

            var sanitizedKey = SamplerHolder.BuildKey(invalidLodInfo, supportsCustomBorderColor: true);
            bool sanitizeOk =
                BitConverter.Int32BitsToSingle(sanitizedKey.MinLodBits) == 12f &&
                BitConverter.Int32BitsToSingle(sanitizedKey.MaxLodBits) == 12f &&
                BitConverter.Int32BitsToSingle(sanitizedKey.MipLodBiasBits) == 0f;

            SamplerCreateInfo borderMipA = new(
                MinFilter.LinearMipmapLinear,
                MagFilter.Linear,
                false,
                Ryujinx.Graphics.GAL.AddressMode.ClampToBorder,
                Ryujinx.Graphics.GAL.AddressMode.ClampToEdge,
                Ryujinx.Graphics.GAL.AddressMode.ClampToEdge,
                CompareMode.None,
                CompareOp.Always,
                new ColorF(0.2f, 0.3f, 0.4f, 1f),
                0.01f,
                8.02f,
                -0.01f,
                4.1f);

            SamplerCreateInfo borderMipB = new(
                MinFilter.LinearMipmapLinear,
                MagFilter.Linear,
                false,
                Ryujinx.Graphics.GAL.AddressMode.ClampToBorder,
                Ryujinx.Graphics.GAL.AddressMode.ClampToEdge,
                Ryujinx.Graphics.GAL.AddressMode.ClampToEdge,
                CompareMode.None,
                CompareOp.Always,
                new ColorF(0.2f, 0.3f, 0.4f, 1f),
                0.04f,
                8.04f,
                0.02f,
                4.2f);

            var qA = SamplerHolder.BuildKey(borderMipA, supportsCustomBorderColor: false, quantizeLod: true);
            var qB = SamplerHolder.BuildKey(borderMipB, supportsCustomBorderColor: false, quantizeLod: true);
            var exactA = SamplerHolder.BuildKey(borderMipA, supportsCustomBorderColor: true, quantizeLod: false);
            var exactB = SamplerHolder.BuildKey(borderMipB, supportsCustomBorderColor: true, quantizeLod: false);

            bool poolCapOk = SamplerPool.MaxHardwareSamplerId == 0x8FF;
            bool quantizeOk =
                !exactA.Equals(exactB) &&
                exactA.UseCustomBorderColor &&
                qA.Equals(qB) &&
                !qA.UseCustomBorderColor &&
                poolCapOk;
            bool pass = nonBorderSkipOk && sanitizeOk && quantizeOk;

            results.Add(new(
                "ryu-gameplay-fixes",
                "VulkanSamplerCache key dedup & OOM quantize",
                pass,
                $"nonBorderSkipOk={nonBorderSkipOk} sanitizeOk={sanitizeOk} quantizeOk={quantizeOk} poolCapOk={poolCapOk}",
                0,
                0,
                0,
                pass ? "keep" : "fail"));
        }

        private static void RunAttachmentlessFramebufferChecks(List<BenchCaseResult> results)
        {
            var emptyColors = ReadOnlySpan<ITexture>.Empty;
            var fb = new FramebufferParams(default(Silk.NET.Vulkan.Device), emptyColors, null, 16384, 16384);
            bool initOk = fb.Width == 16384 && fb.Height == 16384 && fb.AttachmentsCount == 0 && fb.Layers == 1;

            fb = fb.Update(emptyColors, null, 8192, 4096);
            bool updateOk = fb.Width == 8192 && fb.Height == 4096 && fb.AttachmentsCount == 0 && fb.Layers == 1;

            var clamped = new FramebufferParams(default(Silk.NET.Vulkan.Device), emptyColors, null, 0, 0);
            bool clampOk = clamped.Width == 1 && clamped.Height == 1 && clamped.AttachmentsCount == 0 && clamped.Layers == 1;

            var fallback = new FramebufferParams(default(Silk.NET.Vulkan.Device), emptyColors, null);
            bool fallbackOk = fallback.Width == 1 && fallback.Height == 1 && fallback.AttachmentsCount == 0 && fallback.Layers == 1;

            bool pass = initOk && updateOk && clampOk && fallbackOk;
            results.Add(new(
                "ryu-gameplay-fixes",
                "Attachmentless framebuffer null size",
                pass,
                $"initOk={initOk} updateOk={updateOk} clampOk={clampOk} fallbackOk={fallbackOk}",
                0,
                0,
                0,
                pass ? "keep" : "fail"));
        }

        private static void RunOptimalPolicyConsistencyCheck(List<BenchCaseResult> results)
        {
            string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            string activeLibsPath = Path.Combine(repoRoot, "integration", "ryubing", "ACTIVE_LIBS");
            string bindingsDir = Path.Combine(repoRoot, "bindings", "csharp");

            var activeLibs = new HashSet<string>(StringComparer.Ordinal);
            foreach (string rawLine in File.ReadAllLines(activeLibsPath))
            {
                string cleaned = rawLine.Split('#', 2)[0].Trim();
                if (!string.IsNullOrEmpty(cleaned))
                {
                    activeLibs.Add(cleaned);
                }
            }

            var bindingOptimal = new HashSet<string>(StringComparer.Ordinal);
            var runtimeOptimal = new HashSet<string>(StringComparer.Ordinal);
            int parsedBindings = 0;

            foreach (string path in Directory.EnumerateFiles(bindingsDir, "Native*.cs"))
            {
                string src = File.ReadAllText(path);
                var libMatch = Regex.Match(src, @"LibraryName\s*=\s*""([a-z0-9_]+)""");
                var optMatch = Regex.Match(src, @"DefaultOptimal\s*=\s*(true|false)");
                if (!libMatch.Success || !optMatch.Success)
                {
                    continue;
                }

                parsedBindings++;
                string lib = libMatch.Groups[1].Value;
                if (optMatch.Groups[1].Value == "true")
                {
                    bindingOptimal.Add(lib);
                }
                if (RyurustRuntime.IsDefaultOptimal(lib))
                {
                    runtimeOptimal.Add(lib);
                }
            }

            bool exactMatch = parsedBindings >= 30 && activeLibs.SetEquals(bindingOptimal) && activeLibs.SetEquals(runtimeOptimal);
            results.Add(new(
                "ryu-gameplay-fixes",
                "Optimal policy sync check",
                exactMatch,
                $"active={activeLibs.Count} bindings={bindingOptimal.Count} runtime={runtimeOptimal.Count}",
                0,
                0,
                0,
                exactMatch ? "keep" : "fail"));
        }

        private static bool RunShellCheck(string scriptPath)
        {
            var psi = new ProcessStartInfo("sh", $"-n \"{scriptPath}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return false;
            }
            if (!proc.WaitForExit(5000))
            {
                proc.Kill(true);
                return false;
            }
            return proc.ExitCode == 0;
        }

        private static bool TestLauncherBehavior(string realScriptPath)
        {
            if (OperatingSystem.IsWindows())
            {
                return true;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), $"ryurust_sh_test_{Environment.ProcessId}_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string testScript = Path.Combine(tempDir, "Ryujinx.sh");
                File.Copy(realScriptPath, testScript);

                string mockBinDir = Path.Combine(tempDir, "bin");
                Directory.CreateDirectory(mockBinDir);

                string markerFile = Path.Combine(tempDir, "gamemode.called");
                string mockGamemode = Path.Combine(mockBinDir, "gamemoderun");
                File.WriteAllText(mockGamemode, $"#!/usr/bin/env sh\ntouch \"{markerFile}\"\nexec \"$@\"\n");

                string envOutFile = Path.Combine(tempDir, "env.out");
                string mockRyujinx = Path.Combine(tempDir, "Ryujinx");
                File.WriteAllText(mockRyujinx, $"#!/usr/bin/env sh\nprintf 'RAYON=%s\\n' \"$RAYON_NUM_THREADS\" > \"{envOutFile}\"\n");

                File.SetUnixFileMode(testScript, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(mockGamemode, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(mockRyujinx, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

                string basePath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
                string testPath = $"{mockBinDir}:{basePath}";

                // 1. Default launch: gamemoderun runs by default and clamps RAYON_NUM_THREADS for pinned P-cores.
                int code1 = RunScriptWithEnv(testScript, testPath, rayonOverride: null, gameMode: null);
                bool defaultRunsGm = code1 == 0 && File.Exists(markerFile);
                int expectedGmRayonVal = Math.Clamp(Environment.ProcessorCount / 4, 2, 6);
                string expectedGmRayon = $"RAYON={expectedGmRayonVal.ToString(CultureInfo.InvariantCulture)}";
                bool gmRayonPropagated = File.Exists(envOutFile) && File.ReadAllText(envOutFile).Trim() == expectedGmRayon;

                // 2. Opt-out launch: RYURUST_GAMEMODE=0 must skip gamemoderun and use full DefaultRayonThreads(ProcessorCount).
                if (File.Exists(markerFile))
                {
                    File.Delete(markerFile);
                }
                if (File.Exists(envOutFile))
                {
                    File.Delete(envOutFile);
                }
                int code2 = RunScriptWithEnv(testScript, testPath, rayonOverride: null, gameMode: "0");
                bool optOutNoGm = code2 == 0 && !File.Exists(markerFile);
                string expectedRayon = $"RAYON={RyurustRuntime.DefaultRayonThreads(Environment.ProcessorCount).ToString(CultureInfo.InvariantCulture)}";
                bool rayonPropagated = File.Exists(envOutFile) && File.ReadAllText(envOutFile).Trim() == expectedRayon;

                // 3. Explicit RAYON_NUM_THREADS override with RYURUST_GAMEMODE=1.
                if (File.Exists(markerFile))
                {
                    File.Delete(markerFile);
                }
                int code3 = RunScriptWithEnv(testScript, testPath, rayonOverride: "3", gameMode: "1");
                bool overrideOk = code3 == 0 && File.Exists(markerFile) && File.Exists(envOutFile) && File.ReadAllText(envOutFile).Trim() == "RAYON=3";

                // 4. Malformed RAYON_NUM_THREADS (whitespace / metacharacters / zero) must fall back safely without word splitting.
                if (File.Exists(markerFile))
                {
                    File.Delete(markerFile);
                }
                if (File.Exists(envOutFile))
                {
                    File.Delete(envOutFile);
                }
                int code4 = RunScriptWithEnv(testScript, testPath, rayonOverride: " 4 /bin/sh", gameMode: "1");
                bool malformedSpaceOk = code4 == 0 && File.Exists(markerFile) && File.Exists(envOutFile) && File.ReadAllText(envOutFile).Trim() == expectedGmRayon;

                if (File.Exists(envOutFile))
                {
                    File.Delete(envOutFile);
                }
                int code5 = RunScriptWithEnv(testScript, testPath, rayonOverride: "0", gameMode: "0");
                bool zeroFallbackOk = code5 == 0 && File.Exists(envOutFile) && File.ReadAllText(envOutFile).Trim() == expectedRayon;

                return defaultRunsGm && gmRayonPropagated && optOutNoGm && rayonPropagated && overrideOk && malformedSpaceOk && zeroFallbackOk;
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        private static int RunScriptWithEnv(string scriptPath, string pathEnv, string rayonOverride, string gameMode)
        {
            var psi = new ProcessStartInfo("sh", $"\"{scriptPath}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.Environment["PATH"] = pathEnv;
            if (rayonOverride == null)
            {
                psi.Environment.Remove("RAYON_NUM_THREADS");
            }
            else
            {
                psi.Environment["RAYON_NUM_THREADS"] = rayonOverride;
            }
            if (gameMode == null)
            {
                psi.Environment.Remove("RYURUST_GAMEMODE");
            }
            else
            {
                psi.Environment["RYURUST_GAMEMODE"] = gameMode;
            }

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return -1;
            }
            if (!proc.WaitForExit(5000))
            {
                proc.Kill(true);
                return -1;
            }
            return proc.ExitCode;
        }

        private sealed class StubGpuAccessor : IGpuAccessor
        {
            private readonly bool _supportsImageLoadFormatted;
            private readonly ShaderTextureFormat _queriedFormat;

            public int LogCount { get; private set; }

            public StubGpuAccessor(bool supportsImageLoadFormatted, ShaderTextureFormat queriedFormat)
            {
                _supportsImageLoadFormatted = supportsImageLoadFormatted;
                _queriedFormat = queriedFormat;
            }

            public void Log(string message) => LogCount++;
            public ReadOnlySpan<ulong> GetCode(ulong address, int minimumSize) => ReadOnlySpan<ulong>.Empty;
            public SetBindingPair CreateConstantBufferBinding(int index) => new(0, index);
            public SetBindingPair CreateImageBinding(int count, bool isBuffer) => new(3, 0);
            public SetBindingPair CreateStorageBufferBinding(int index) => new(1, index);
            public SetBindingPair CreateTextureBinding(int count, bool isBuffer) => new(2, 0);
            public int QuerySamplerArrayLengthFromPool() => 1;
            public int QueryTextureArrayLengthFromBuffer(int slot) => 1;
            public int QueryTextureArrayLengthFromPool() => 1;
            public bool QueryHostSupportsImageLoadFormatted() => _supportsImageLoadFormatted;
            public ShaderTextureFormat QueryTextureFormat(int handle, int cbufSlot = -1) => _queriedFormat;
        }

        private static void RunFormattedImageFormatChecks(List<BenchCaseResult> results)
        {
            var uintAccessor = new StubGpuAccessor(supportsImageLoadFormatted: true, ShaderTextureFormat.R32G32B32A32Uint);
            ShaderTextureFormat uintFmt = ShaderProperties.GetTextureFormat(uintAccessor, 0);
            bool uintOk = uintFmt == ShaderTextureFormat.R32G32B32A32Uint &&
                          uintFmt.GetComponentType() == AggregateType.U32;

            var sintAccessor = new StubGpuAccessor(supportsImageLoadFormatted: true, ShaderTextureFormat.R32Sint);
            ShaderTextureFormat sintFmt = ShaderProperties.GetTextureFormat(sintAccessor, 0);
            bool sintOk = sintFmt == ShaderTextureFormat.R32Sint &&
                          sintFmt.GetComponentType() == AggregateType.S32;

            var fpAccessor = new StubGpuAccessor(supportsImageLoadFormatted: true, ShaderTextureFormat.R16G16B16A16Float);
            ShaderTextureFormat fpFmt = ShaderProperties.GetTextureFormat(fpAccessor, 0);
            bool fpOk = fpFmt == ShaderTextureFormat.R16G16B16A16Float &&
                        fpFmt.GetComponentType() == AggregateType.FP32;

            var unknownFormatted = new StubGpuAccessor(supportsImageLoadFormatted: true, ShaderTextureFormat.Unknown);
            bool unknownFormattedOk = ShaderProperties.GetTextureFormat(unknownFormatted, 0) == ShaderTextureFormat.Unknown &&
                                      unknownFormatted.LogCount == 0;

            var unknownFallback = new StubGpuAccessor(supportsImageLoadFormatted: false, ShaderTextureFormat.Unknown);
            bool unknownFallbackOk = ShaderProperties.GetTextureFormat(unknownFallback, 0) == ShaderTextureFormat.R8G8B8A8Unorm &&
                                     unknownFallback.LogCount == 1;

            var computeState = new GpuChannelComputeState(1, 1, 1, 0, 0, hasUnalignedStorageBuffer: false);
            var specState = new ShaderSpecializationState(ref computeState);

            var rgba32uiDesc = new GpuTextureDescriptor { Word0 = 0x49201u, Word4 = 0u };
            var rgba8UnormDesc = new GpuTextureDescriptor { Word0 = 0x24908u, Word4 = 0u };
            var rgba8SrgbDesc = new GpuTextureDescriptor { Word0 = 0x24908u, Word4 = 1u << 22 };

            specState.RegisterTexture(stageIndex: 0, handle: 0x10, cbufSlot: -1, rgba32uiDesc);
            specState.RecordTextureFormat(stageIndex: 0, handle: 0x10, cbufSlot: -1);

            var info = new ShaderProgramInfo(
                cBuffers: Array.Empty<BufferDescriptor>(),
                sBuffers: Array.Empty<BufferDescriptor>(),
                textures: Array.Empty<ShaderTextureDescriptor>(),
                images: [new ShaderTextureDescriptor(3, 32, SamplerType.Texture2D, ShaderTextureFormat.R32G32B32A32Uint, -1, 0x10, 1, false, TextureUsageFlags.ImageStore)],
                stage: ShaderStage.Compute,
                geometryVerticesPerPrimitive: 0,
                geometryMaxOutputVertices: 0,
                threadsPerInputPrimitive: 0,
                usesFragCoord: false,
                usesInstanceId: false,
                usesDrawParameters: false,
                usesRtLayer: false,
                clipDistancesWritten: 0,
                fragmentOutputMap: 0);
            specState.Prepare([new CachedShaderStage(info, Array.Empty<byte>(), Array.Empty<byte>())]);

            bool specMatchSame = specState.MatchesImage(ShaderStage.Compute, 0, in rgba32uiDesc);
            bool specMismatchFmt = !specState.MatchesImage(ShaderStage.Compute, 0, in rgba8UnormDesc);

            // Also verify sRGB bit differences invalidate TextureFormat specialization.
            var specSrgb = new ShaderSpecializationState(ref computeState);
            specSrgb.RegisterTexture(stageIndex: 0, handle: 0x12, cbufSlot: -1, rgba8UnormDesc);
            specSrgb.RecordTextureFormat(stageIndex: 0, handle: 0x12, cbufSlot: -1);
            var srgbInfo = new ShaderProgramInfo(
                cBuffers: Array.Empty<BufferDescriptor>(),
                sBuffers: Array.Empty<BufferDescriptor>(),
                textures: Array.Empty<ShaderTextureDescriptor>(),
                images: [new ShaderTextureDescriptor(3, 32, SamplerType.Texture2D, ShaderTextureFormat.R8G8B8A8Unorm, -1, 0x12, 1, false, TextureUsageFlags.ImageStore)],
                stage: ShaderStage.Compute,
                geometryVerticesPerPrimitive: 0,
                geometryMaxOutputVertices: 0,
                threadsPerInputPrimitive: 0,
                usesFragCoord: false,
                usesInstanceId: false,
                usesDrawParameters: false,
                usesRtLayer: false,
                clipDistancesWritten: 0,
                fragmentOutputMap: 0);
            specSrgb.Prepare([new CachedShaderStage(srgbInfo, Array.Empty<byte>(), Array.Empty<byte>())]);
            bool specMismatchSrgb = !specSrgb.MatchesImage(ShaderStage.Compute, 0, in rgba8SrgbDesc);

            bool pass = uintOk && sintOk && fpOk && unknownFormattedOk && unknownFallbackOk && specMatchSame && specMismatchFmt && specMismatchSrgb;
            results.Add(new(
                "ryu-gameplay-fixes",
                "Formatted image format & specialization",
                pass,
                $"uintOk={uintOk} sintOk={sintOk} fpOk={fpOk} unknownFmtOk={unknownFormattedOk} fallbackOk={unknownFallbackOk} specSame={specMatchSame} specFmtMismatch={specMismatchFmt} specSrgbMismatch={specMismatchSrgb}",
                0,
                0,
                0,
                pass ? "keep" : "fail"));
        }

        private sealed class NullShaderLogger : Ryujinx.Graphics.Shader.CodeGen.ILogger
        {
        }

        private static byte[] CompileTestFragmentSpirv(bool indexedTextures, bool supportsNonUniform)
        {
            int arrayLen = indexedTextures ? 16 : 1;
            int samplerArrayLen = indexedTextures ? 8 : 1;

            ShaderProperties properties = new();
            properties.AddOrUpdateTexture(new TextureDefinition(
                set: 2,
                binding: 0,
                arrayLength: arrayLen,
                separate: indexedTextures,
                name: "tex2d",
                type: SamplerType.Texture2D,
                format: ShaderTextureFormat.Unknown,
                flags: TextureUsageFlags.None));
            properties.AddOrUpdateTexture(new TextureDefinition(
                set: 2,
                binding: 2,
                arrayLength: arrayLen,
                separate: indexedTextures,
                name: "tex2d_shadow",
                type: SamplerType.Texture2D | SamplerType.Shadow,
                format: ShaderTextureFormat.Unknown,
                flags: TextureUsageFlags.None));
            properties.AddOrUpdateTexture(new TextureDefinition(
                set: 2,
                binding: 3,
                arrayLength: arrayLen,
                separate: indexedTextures,
                name: "texcube_shadow",
                type: SamplerType.TextureCube | SamplerType.Shadow,
                format: ShaderTextureFormat.Unknown,
                flags: TextureUsageFlags.None));

            if (indexedTextures)
            {
                properties.AddOrUpdateTexture(new TextureDefinition(
                    set: 2,
                    binding: 1,
                    arrayLength: samplerArrayLen,
                    separate: false,
                    name: "samplers",
                    type: SamplerType.None,
                    format: ShaderTextureFormat.Unknown,
                    flags: TextureUsageFlags.None));
            }

            AstOperand FConst(float val) => new(OperandType.Constant, BitConverter.SingleToInt32Bits(val));
            AstOperand IConst(int val) => new(OperandType.Constant, val);

            AstBlock mainBlock = new(AstBlockType.Main);
            AstOperand localColor = new(OperandType.LocalVariable, 0) { VarType = AggregateType.Vector4 | AggregateType.FP32 };
            AstOperand localShadowLod = new(OperandType.LocalVariable, 1) { VarType = AggregateType.FP32 };
            AstOperand localShadowImplicit = new(OperandType.LocalVariable, 2) { VarType = AggregateType.FP32 };
            AstOperand localQueryLod = new(OperandType.LocalVariable, 3) { VarType = AggregateType.FP32 };

            IAstNode[] colorSources = indexedTextures
                ? [IConst(0), IConst(0), FConst(0.5f), FConst(0.25f), FConst(1.0f)]
                : [FConst(0.5f), FConst(0.25f), FConst(1.0f)];

            IAstNode[] shadowLodSources = indexedTextures
                ? [IConst(1), IConst(2), FConst(0.25f), FConst(0.5f), FConst(0.5f), FConst(0f)]
                : [FConst(0.25f), FConst(0.5f), FConst(0.5f), FConst(0f)];

            IAstNode[] shadowImplicitSources = indexedTextures
                ? [IConst(2), IConst(3), FConst(0.75f), FConst(0.5f), FConst(0.25f), FConst(0.5f)]
                : [FConst(0.75f), FConst(0.5f), FConst(0.25f), FConst(0.5f)];

            IAstNode[] queryLodSources = indexedTextures
                ? [IConst(1), IConst(2), FConst(0.5f), FConst(0.5f)]
                : [FConst(0.5f), FConst(0.5f)];

            mainBlock.Add(new AstAssignment(localColor, new AstTextureOperation(
                ShaderInstruction.TextureSample,
                SamplerType.Texture2D,
                ShaderTextureFormat.Unknown,
                TextureFlags.LodBias,
                set: 2,
                binding: 0,
                samplerSet: indexedTextures ? 2 : -1,
                samplerBinding: indexedTextures ? 1 : -1,
                index: 0xF,
                colorSources)));

            mainBlock.Add(new AstAssignment(localShadowLod, new AstTextureOperation(
                ShaderInstruction.TextureSample,
                SamplerType.Texture2D | SamplerType.Shadow,
                ShaderTextureFormat.Unknown,
                TextureFlags.LodLevel,
                set: 2,
                binding: 2,
                samplerSet: indexedTextures ? 2 : -1,
                samplerBinding: indexedTextures ? 1 : -1,
                index: 0x1,
                shadowLodSources)));

            mainBlock.Add(new AstAssignment(localShadowImplicit, new AstTextureOperation(
                ShaderInstruction.TextureSample,
                SamplerType.TextureCube | SamplerType.Shadow,
                ShaderTextureFormat.Unknown,
                TextureFlags.None,
                set: 2,
                binding: 3,
                samplerSet: indexedTextures ? 2 : -1,
                samplerBinding: indexedTextures ? 1 : -1,
                index: 0x1,
                shadowImplicitSources)));

            mainBlock.Add(new AstAssignment(localQueryLod, new AstTextureOperation(
                ShaderInstruction.Lod,
                SamplerType.Texture2D,
                ShaderTextureFormat.Unknown,
                TextureFlags.None,
                set: 2,
                binding: 0,
                samplerSet: indexedTextures ? 2 : -1,
                samplerBinding: indexedTextures ? 1 : -1,
                index: 0,
                queryLodSources)));

            mainBlock.Add(new AstOperation(ShaderInstruction.Return));

            StructuredFunction mainFunc = new(
                mainBlock,
                "main",
                AggregateType.Void,
                Array.Empty<AggregateType>(),
                Array.Empty<AggregateType>());
            mainFunc.Locals.Add(localColor);
            mainFunc.Locals.Add(localShadowLod);
            mainFunc.Locals.Add(localShadowImplicit);
            mainFunc.Locals.Add(localQueryLod);

            StructuredProgramInfo info = new();
            info.Functions.Add(mainFunc);

            ShaderDefinitions definitions = new(
                ShaderStage.Fragment,
                default(GpuGraphicsState),
                gpPassthrough: false,
                threadsPerInputPrimitive: 1,
                outputTopology: OutputTopology.PointList,
                maxOutputVertices: 0);

            HostCapabilities caps = new(
                reducedPrecision: false,
                supportsFragmentShaderInterlock: false,
                supportsFragmentShaderOrderingIntel: false,
                supportsGeometryShaderPassthrough: false,
                supportsShaderBallot: true,
                supportsShaderBarrierDivergence: false,
                supportsShaderFloat64: false,
                supportsShaderNonUniformIndexing: supportsNonUniform,
                supportsTextureShadowLod: false,
                supportsViewportMask: false);

            CodeGenParameters parameters = new(
                new AttributeUsage(new StubGpuAccessor(true, ShaderTextureFormat.R8G8B8A8Unorm)),
                definitions,
                properties,
                caps,
                new NullShaderLogger(),
                TargetApi.Vulkan);

            return SpirvGenerator.Generate(info, parameters);
        }

        private readonly record struct SpirvStats(
            bool HasHelperBuiltIn,
            bool EntryPointListsHelper,
            bool HasSubgroupLaneBuiltIn,
            bool EntryPointListsSubgroupLane,
            int SelectionMergeCount,
            int GroupNonUniformAnyCount,
            int GroupNonUniformBallotCount,
            int GroupNonUniformShuffleCount,
            int DpdxCount,
            int DpdyCount,
            int ImageQueryLodCount,
            int ImplicitSampleCount,
            int ExplicitSampleCount,
            int ImplicitDrefCount,
            int ExplicitDrefCount,
            int ValidPhiCount);

        private static SpirvStats InspectSpirv(byte[] spirvBytes)
        {
            uint[] words = new uint[spirvBytes.Length / 4];
            Buffer.BlockCopy(spirvBytes, 0, words, 0, spirvBytes.Length);

            HashSet<uint> helperVarIds = [];
            HashSet<uint> subgroupLaneVarIds = [];
            HashSet<uint> entryPointIds = [];
            HashSet<uint> labelIds = [];
            List<uint[]> phis = [];

            int selectionMergeCount = 0;
            int groupAnyCount = 0;
            int groupBallotCount = 0;
            int groupShuffleCount = 0;
            int dpdxCount = 0;
            int dpdyCount = 0;
            int queryLodCount = 0;
            int implicitSampleCount = 0;
            int explicitSampleCount = 0;
            int implicitDrefCount = 0;
            int explicitDrefCount = 0;

            int offset = 5;
            while (offset < words.Length)
            {
                uint word0 = words[offset];
                int wordCount = (int)(word0 >> 16);
                SpvOp op = (SpvOp)(word0 & 0xFFFF);

                if (wordCount <= 0 || offset + wordCount > words.Length)
                {
                    break;
                }

                switch (op)
                {
                    case SpvOp.OpDecorate when wordCount >= 4:
                        if ((SpvDecoration)words[offset + 2] == SpvDecoration.BuiltIn)
                        {
                            var builtIn = (SpvBuiltIn)words[offset + 3];
                            if (builtIn == SpvBuiltIn.HelperInvocation)
                            {
                                helperVarIds.Add(words[offset + 1]);
                            }
                            else if (builtIn == SpvBuiltIn.SubgroupLocalInvocationId)
                            {
                                subgroupLaneVarIds.Add(words[offset + 1]);
                            }
                        }
                        break;
                    case SpvOp.OpEntryPoint when wordCount >= 4:
                        // Walk past literal string name to interface IDs.
                        int nameIdx = offset + 3;
                        while (nameIdx < offset + wordCount && (words[nameIdx] & 0xFF000000u) != 0 && (words[nameIdx] & 0x00FF0000u) != 0 && (words[nameIdx] & 0x0000FF00u) != 0 && (words[nameIdx] & 0x000000FFu) != 0)
                        {
                            nameIdx++;
                        }
                        nameIdx++;
                        for (int i = nameIdx; i < offset + wordCount; i++)
                        {
                            entryPointIds.Add(words[i]);
                        }
                        break;
                    case SpvOp.OpLabel when wordCount >= 2:
                        labelIds.Add(words[offset + 1]);
                        break;
                    case SpvOp.OpSelectionMerge:
                        selectionMergeCount++;
                        break;
                    case SpvOp.OpGroupNonUniformAny:
                        groupAnyCount++;
                        break;
                    case SpvOp.OpGroupNonUniformBallot:
                        groupBallotCount++;
                        break;
                    case SpvOp.OpGroupNonUniformShuffle:
                        groupShuffleCount++;
                        break;
                    case SpvOp.OpDPdx:
                        dpdxCount++;
                        break;
                    case SpvOp.OpDPdy:
                        dpdyCount++;
                        break;
                    case SpvOp.OpImageQueryLod:
                        queryLodCount++;
                        break;
                    case SpvOp.OpImageSampleImplicitLod:
                        implicitSampleCount++;
                        break;
                    case SpvOp.OpImageSampleExplicitLod:
                        explicitSampleCount++;
                        break;
                    case SpvOp.OpImageSampleDrefImplicitLod:
                        implicitDrefCount++;
                        break;
                    case SpvOp.OpImageSampleDrefExplicitLod:
                        explicitDrefCount++;
                        break;
                    case SpvOp.OpPhi when wordCount >= 7:
                        phis.Add([words[offset + 4], words[offset + 6]]);
                        break;
                }

                offset += wordCount;
            }

            int validPhiCount = 0;
            foreach (uint[] blockIds in phis)
            {
                if (blockIds[0] != blockIds[1] && labelIds.Contains(blockIds[0]) && labelIds.Contains(blockIds[1]))
                {
                    validPhiCount++;
                }
            }

            bool hasHelper = helperVarIds.Count > 0;
            bool entryHasHelper = helperVarIds.Any(entryPointIds.Contains);
            bool hasSubgroupLane = subgroupLaneVarIds.Count > 0;
            bool entryHasSubgroupLane = subgroupLaneVarIds.Any(entryPointIds.Contains);

            return new SpirvStats(
                HasHelperBuiltIn: hasHelper,
                EntryPointListsHelper: entryHasHelper,
                HasSubgroupLaneBuiltIn: hasSubgroupLane,
                EntryPointListsSubgroupLane: entryHasSubgroupLane,
                SelectionMergeCount: selectionMergeCount,
                GroupNonUniformAnyCount: groupAnyCount,
                GroupNonUniformBallotCount: groupBallotCount,
                GroupNonUniformShuffleCount: groupShuffleCount,
                DpdxCount: dpdxCount,
                DpdyCount: dpdyCount,
                ImageQueryLodCount: queryLodCount,
                ImplicitSampleCount: implicitSampleCount,
                ExplicitSampleCount: explicitSampleCount,
                ImplicitDrefCount: implicitDrefCount,
                ExplicitDrefCount: explicitDrefCount,
                ValidPhiCount: validPhiCount);
        }

        private static void RunFragmentNonUniformHelperGuardChecks(List<BenchCaseResult> results)
        {
            SpirvStats guarded = InspectSpirv(CompileTestFragmentSpirv(indexedTextures: true, supportsNonUniform: true));
            SpirvStats unindexed = InspectSpirv(CompileTestFragmentSpirv(indexedTextures: false, supportsNonUniform: true));

            bool guardedOk =
                guarded.HasHelperBuiltIn &&
                guarded.EntryPointListsHelper &&
                guarded.HasSubgroupLaneBuiltIn &&
                guarded.EntryPointListsSubgroupLane &&
                guarded.SelectionMergeCount == 4 &&
                guarded.GroupNonUniformAnyCount == 3 &&
                guarded.GroupNonUniformBallotCount == 3 &&
                guarded.GroupNonUniformShuffleCount == 6 &&
                guarded.DpdxCount == 0 &&
                guarded.DpdyCount == 0 &&
                guarded.ImageQueryLodCount == 1 &&
                guarded.ImplicitSampleCount == 1 &&
                guarded.ExplicitSampleCount == 0 &&
                guarded.ImplicitDrefCount == 1 &&
                guarded.ExplicitDrefCount == 1 &&
                guarded.ValidPhiCount == 4;

            bool unindexedOk =
                !unindexed.HasHelperBuiltIn &&
                !unindexed.EntryPointListsHelper &&
                !unindexed.HasSubgroupLaneBuiltIn &&
                unindexed.SelectionMergeCount == 0 &&
                unindexed.GroupNonUniformAnyCount == 0 &&
                unindexed.ImageQueryLodCount == 1 &&
                unindexed.ImplicitSampleCount == 1 &&
                unindexed.ImplicitDrefCount == 1 &&
                unindexed.ExplicitDrefCount == 1 &&
                unindexed.ValidPhiCount == 0;

            bool pass = guardedOk && unindexedOk;
            results.Add(new(
                "ryu-gameplay-fixes",
                "Fragment NonUniform helper guard",
                pass,
                $"guardedOk={guardedOk} (merges={guarded.SelectionMergeCount},any={guarded.GroupNonUniformAnyCount},qlod={guarded.ImageQueryLodCount},impl={guarded.ImplicitSampleCount},drefImpl={guarded.ImplicitDrefCount},phis={guarded.ValidPhiCount}) unindexedOk={unindexedOk}",
                0,
                0,
                0,
                pass ? "keep" : "fail"));
        }

        private static HardwareCapabilities CreateNullDescriptorTestCaps(bool supportsNullDescriptors) => new(
            false, false, false, false,
            false, false, false, false,
            false, false, false, false,
            false, false, false, false,
            supportsNullDescriptors: supportsNullDescriptors,
            false,
            0u,
            false, false, false, false,
            false, false, false, false,
            false, false, false, false,
            false, false, false, false,
            false, false, false,
            0u, 0u, 0u,
            default, default,
            0u, 0u, 0ul);

        private static void RunNullDescriptorImageViewFallbackChecks(List<BenchCaseResult> results)
        {
            HardwareCapabilities withNullDesc = CreateNullDescriptorTestCaps(supportsNullDescriptors: true);
            HardwareCapabilities withoutNullDesc = CreateNullDescriptorTestCaps(supportsNullDescriptors: false);

            bool nullWithExtOk = !withNullDesc.NeedsFallbackDummyImageView(0);
            bool nullWithoutExtOk = withoutNullDesc.NeedsFallbackDummyImageView(0);
            bool validWithExtOk = !withNullDesc.NeedsFallbackDummyImageView(0x1234);
            bool validWithoutExtOk = !withoutNullDesc.NeedsFallbackDummyImageView(0x1234);

            bool pass = nullWithExtOk && nullWithoutExtOk && validWithExtOk && validWithoutExtOk;
            results.Add(new(
                "ryu-gameplay-fixes",
                "NullDescriptor ImageView fallback",
                pass,
                $"nullWithExtOk={nullWithExtOk} nullWithoutExtOk={nullWithoutExtOk} validWithExtOk={validWithExtOk} validWithoutExtOk={validWithoutExtOk}",
                0,
                0,
                0,
                pass ? "keep" : "fail"));
        }

        private static void RunStorageImageBarrierAndMaxwellCacheChecks(List<BenchCaseResult> results)
        {
            int stateSize = Unsafe.SizeOf<ThreedClassState>();
            nint offInvalidateTex = Marshal.OffsetOf<ThreedClassState>(nameof(ThreedClassState.InvalidateTextures));
            nint offInvalidateTexNoWfi = Marshal.OffsetOf<ThreedClassState>(nameof(ThreedClassState.InvalidateTextureDataCacheNoWfi));
            nint offInvalidateTexData = Marshal.OffsetOf<ThreedClassState>(nameof(ThreedClassState.InvalidateTextureDataCache));
            nint offInvalidateShaderNoWfi = Marshal.OffsetOf<ThreedClassState>(nameof(ThreedClassState.InvalidateShaderCachesNoWfi));

            bool offsetsOk =
                stateSize == 0x3800 &&
                offInvalidateTex == 0x0F74 &&
                offInvalidateTexNoWfi == 0x1288 &&
                offInvalidateTexData == 0x1338 &&
                offInvalidateShaderNoWfi == 0x1698;

            var emptySet = new ResourceUsageCollection(Array.Empty<ResourceUsage>().AsReadOnly());
            var imageWriteSet = new ResourceUsageCollection(new[]
            {
                new ResourceUsage(32, 1, ResourceType.Image, ResourceStages.Fragment, write: true),
                new ResourceUsage(33, 1, ResourceType.Image, ResourceStages.Fragment, write: false),
                new ResourceUsage(4, 1, ResourceType.StorageBuffer, ResourceStages.Fragment, write: true),
            }.AsReadOnly());
            var arrayWriteSet = new ResourceUsageCollection(new[]
            {
                new ResourceUsage(0, 0, ResourceType.Image, ResourceStages.Compute, write: true),
                new ResourceUsage(2, 4, ResourceType.Image, ResourceStages.Fragment, write: true),
            }.AsReadOnly());

            var singleWritten = ShaderCollection.CollectWrittenImageBindings(new[]
            {
                emptySet,
                emptySet,
                emptySet,
                imageWriteSet,
            }.AsReadOnly());

            bool singleOk =
                singleWritten.Length == 1 &&
                singleWritten[0].SetIndex == 3 &&
                singleWritten[0].Binding == 32 &&
                !singleWritten[0].IsArray &&
                singleWritten[0].StageFlags == VkPipelineStageFlags.FragmentShaderBit;

            var arrayWritten = ShaderCollection.CollectWrittenImageBindings(new[]
            {
                emptySet,
                emptySet,
                emptySet,
                emptySet,
                arrayWriteSet,
            }.AsReadOnly());

            bool arrayOk =
                arrayWritten.Length == 2 &&
                arrayWritten[0] == new ShaderCollection.WrittenImageBinding(4, 0, true, VkPipelineStageFlags.ComputeShaderBit) &&
                arrayWritten[1] == new ShaderCollection.WrittenImageBinding(4, 2, true, VkPipelineStageFlags.FragmentShaderBit);

            var readOnlySet = new ResourceUsageCollection(new[]
            {
                new ResourceUsage(32, 1, ResourceType.Image, ResourceStages.Fragment, write: false),
                new ResourceUsage(0, 1, ResourceType.StorageBuffer, ResourceStages.Fragment, write: true),
            }.AsReadOnly());

            bool noneOk = ShaderCollection.CollectWrittenImageBindings(new[] { readOnlySet }.AsReadOnly()).Length == 0;

            bool computeSrcEndsPass = VulkanBarrierBatch.RequiresEndRenderPass(
                VkPipelineStageFlags.ComputeShaderBit,
                VkPipelineStageFlags.FragmentShaderBit,
                true);
            bool combinedComputeSrcEndsPass = VulkanBarrierBatch.RequiresEndRenderPass(
                VkPipelineStageFlags.ComputeShaderBit | VkPipelineStageFlags.FragmentShaderBit,
                VkPipelineStageFlags.FragmentShaderBit,
                true);
            bool computeDstEndsPass = VulkanBarrierBatch.RequiresEndRenderPass(
                VkPipelineStageFlags.ColorAttachmentOutputBit,
                VkPipelineStageFlags.ComputeShaderBit,
                true);
            bool drawIndirectEndsPass = VulkanBarrierBatch.RequiresEndRenderPass(
                VkPipelineStageFlags.FragmentShaderBit,
                VkPipelineStageFlags.DrawIndirectBit,
                true);
            bool unsupportedPassBarrierEndsPass = VulkanBarrierBatch.RequiresEndRenderPass(
                VkPipelineStageFlags.FragmentShaderBit,
                VkPipelineStageFlags.FragmentShaderBit,
                false);
            bool pureGraphicsStaysInPass = !VulkanBarrierBatch.RequiresEndRenderPass(
                VkPipelineStageFlags.FragmentShaderBit,
                VkPipelineStageFlags.FragmentShaderBit,
                true);
            bool barrierOk = computeSrcEndsPass && combinedComputeSrcEndsPass && computeDstEndsPass &&
                drawIndirectEndsPass && unsupportedPassBarrierEndsPass && pureGraphicsStaysInPass;

            bool pass = offsetsOk && singleOk && arrayOk && noneOk && barrierOk;
            results.Add(new(
                "ryu-gameplay-fixes",
                "Storage image barrier & Maxwell cache",
                pass,
                $"offsetsOk={offsetsOk} (size=0x{stateSize:X}) singleOk={singleOk} arrayOk={arrayOk} noneOk={noneOk} barrierOk={barrierOk}",
                0,
                0,
                0,
                pass ? "keep" : "fail"));
        }

        private static byte[] CompileDoWhileStageSpirv(ShaderStage stage, bool nestedLoop = false)
        {
            ShaderProperties properties = new();
            AstBlock mainBlock = new(AstBlockType.Main);
            AstOperand counter = new(OperandType.LocalVariable, 0) { VarType = AggregateType.S32 };

            mainBlock.Add(new AstAssignment(counter, new AstOperand(OperandType.Constant, 0)));

            AstBlock loopBlock = new(AstBlockType.DoWhile, new AstOperand(OperandType.Constant, IrConsts.True));
            loopBlock.Add(new AstAssignment(
                counter,
                new AstOperation(ShaderInstruction.Add, counter, new AstOperand(OperandType.Constant, 1))));
            if (nestedLoop)
            {
                AstBlock innerLoop = new(AstBlockType.DoWhile, new AstOperand(OperandType.Constant, IrConsts.True));
                innerLoop.Add(new AstAssignment(
                    counter,
                    new AstOperation(ShaderInstruction.Add, counter, new AstOperand(OperandType.Constant, 1))));
                loopBlock.Add(innerLoop);
            }
            mainBlock.Add(loopBlock);
            mainBlock.Add(new AstOperation(ShaderInstruction.Return));

            StructuredFunction mainFunc = new(
                mainBlock,
                "main",
                AggregateType.Void,
                Array.Empty<AggregateType>(),
                Array.Empty<AggregateType>());
            mainFunc.Locals.Add(counter);

            StructuredProgramInfo info = new();
            info.Functions.Add(mainFunc);

            ShaderDefinitions definitions = new(
                stage,
                default(GpuGraphicsState),
                gpPassthrough: false,
                threadsPerInputPrimitive: 1,
                outputTopology: OutputTopology.PointList,
                maxOutputVertices: 0);

            HostCapabilities caps = new(
                reducedPrecision: false,
                supportsFragmentShaderInterlock: false,
                supportsFragmentShaderOrderingIntel: false,
                supportsGeometryShaderPassthrough: false,
                supportsShaderBallot: true,
                supportsShaderBarrierDivergence: false,
                supportsShaderFloat64: false,
                supportsShaderNonUniformIndexing: false,
                supportsTextureShadowLod: true,
                supportsViewportMask: false);

            CodeGenParameters parameters = new(
                new AttributeUsage(new StubGpuAccessor(true, ShaderTextureFormat.R8G8B8A8Unorm)),
                definitions,
                properties,
                caps,
                new NullShaderLogger(),
                TargetApi.Vulkan);

            return SpirvGenerator.Generate(info, parameters);
        }

        private static (bool EntryVarsBeforeCf, int FuncVarCount, int LoopMerges, int IAdds, int WatchdogCmps, int LogicalAnds) InspectDoWhileSpirv(byte[] spirvBytes)
        {
            uint[] words = new uint[spirvBytes.Length / 4];
            Buffer.BlockCopy(spirvBytes, 0, words, 0, spirvBytes.Length);

            HashSet<uint> uintCapConstIds = [];
            bool inFunction = false;
            bool sawNonVarInEntry = false;
            bool entryVarsBeforeCf = true;
            int funcVarCount = 0;
            int loopMerges = 0;
            int iAdds = 0;
            int watchdogCmps = 0;
            int logicalAnds = 0;

            int offset = 5;
            while (offset < words.Length)
            {
                uint word0 = words[offset];
                int wordCount = (int)(word0 >> 16);
                SpvOp op = (SpvOp)(word0 & 0xFFFF);

                if (wordCount <= 0 || offset + wordCount > words.Length)
                {
                    break;
                }

                switch (op)
                {
                    case SpvOp.OpConstant when wordCount == 4:
                        if (words[offset + 3] == SpirvGenerator.MaxFragmentDoWhileIterations)
                        {
                            uintCapConstIds.Add(words[offset + 2]);
                        }
                        break;
                    case SpvOp.OpFunction:
                        inFunction = true;
                        sawNonVarInEntry = false;
                        break;
                    case SpvOp.OpFunctionEnd:
                        inFunction = false;
                        break;
                    case SpvOp.OpVariable when inFunction && wordCount >= 4 && words[offset + 3] == (uint)Spv.Specification.StorageClass.Function:
                        funcVarCount++;
                        if (sawNonVarInEntry)
                        {
                            entryVarsBeforeCf = false;
                        }
                        break;
                    case SpvOp.OpBranch:
                    case SpvOp.OpBranchConditional:
                    case SpvOp.OpLoopMerge:
                    case SpvOp.OpSelectionMerge:
                        if (inFunction)
                        {
                            sawNonVarInEntry = true;
                        }
                        if (op == SpvOp.OpLoopMerge)
                        {
                            loopMerges++;
                        }
                        break;
                    case SpvOp.OpIAdd:
                        iAdds++;
                        break;
                    case SpvOp.OpULessThan when wordCount == 5:
                        if (uintCapConstIds.Contains(words[offset + 4]))
                        {
                            watchdogCmps++;
                        }
                        break;
                    case SpvOp.OpLogicalAnd:
                        logicalAnds++;
                        break;
                }

                offset += wordCount;
            }

            return (entryVarsBeforeCf, funcVarCount, loopMerges, iAdds, watchdogCmps, logicalAnds);
        }

        private static void RunFragmentDoWhileWatchdogChecks(List<BenchCaseResult> results)
        {
            var frag = InspectDoWhileSpirv(CompileDoWhileStageSpirv(ShaderStage.Fragment));
            var nestedFrag = InspectDoWhileSpirv(CompileDoWhileStageSpirv(ShaderStage.Fragment, nestedLoop: true));
            var comp = InspectDoWhileSpirv(CompileDoWhileStageSpirv(ShaderStage.Compute));

            bool fragOk =
                SpirvGenerator.MaxFragmentDoWhileIterations == 2048u &&
                frag.EntryVarsBeforeCf &&
                frag.LoopMerges == 1 &&
                frag.IAdds == 2 &&
                frag.WatchdogCmps == 1 &&
                frag.LogicalAnds == 1 &&
                nestedFrag.EntryVarsBeforeCf &&
                nestedFrag.FuncVarCount == frag.FuncVarCount &&
                nestedFrag.LoopMerges == 2 &&
                nestedFrag.WatchdogCmps == 2 &&
                nestedFrag.LogicalAnds == 2;

            bool compOk =
                comp.EntryVarsBeforeCf &&
                comp.LoopMerges == 1 &&
                comp.IAdds == 1 &&
                comp.WatchdogCmps == 0 &&
                comp.LogicalAnds == 0;

            bool pass = fragOk && compOk;
            results.Add(new(
                "ryu-gameplay-fixes",
                "Fragment DoWhile watchdog",
                pass,
                $"fragOk={fragOk} (cap={SpirvGenerator.MaxFragmentDoWhileIterations},varsOk={frag.EntryVarsBeforeCf},nestedLoops={nestedFrag.LoopMerges},nestedCmps={nestedFrag.WatchdogCmps}) compOk={compOk} (cmp={comp.WatchdogCmps})",
                0,
                0,
                0,
                pass ? "keep" : "fail"));
        }

        private static void RunVulkanEdsAndPipelineSidecarChecks(List<BenchCaseResult> results)
        {
            PipelineState baseState = default;
            baseState.Initialize();
            baseState.Topology = Silk.NET.Vulkan.PrimitiveTopology.TriangleList;
            baseState.ColorAttachmentMask = 0b0000_0101;
            baseState.HasDepthStencil = true;
            baseState.ColorBlendAttachmentStateCount = 3;
            baseState.Internal.AttachmentFormats[0] = Silk.NET.Vulkan.Format.R8G8B8A8Unorm;
            baseState.Internal.AttachmentFormats[1] = Silk.NET.Vulkan.Format.R16G16B16A16Sfloat;
            baseState.Internal.AttachmentFormats[2] = Silk.NET.Vulkan.Format.D24UnormS8Uint;

            PipelineState mutatedEds = baseState;
            mutatedEds.CullMode = Silk.NET.Vulkan.CullModeFlags.BackBit;
            mutatedEds.FrontFace = Silk.NET.Vulkan.FrontFace.Clockwise;
            mutatedEds.DepthTestEnable = true;
            mutatedEds.DepthWriteEnable = true;
            mutatedEds.DepthCompareOp = Silk.NET.Vulkan.CompareOp.LessOrEqual;
            mutatedEds.StencilTestEnable = true;
            mutatedEds.StencilFrontFailOp = Silk.NET.Vulkan.StencilOp.Replace;
            mutatedEds.StencilFrontPassOp = Silk.NET.Vulkan.StencilOp.IncrementAndClamp;
            mutatedEds.StencilFrontDepthFailOp = Silk.NET.Vulkan.StencilOp.DecrementAndWrap;
            mutatedEds.StencilFrontCompareOp = Silk.NET.Vulkan.CompareOp.NotEqual;
            mutatedEds.StencilBackFailOp = Silk.NET.Vulkan.StencilOp.Invert;
            mutatedEds.StencilBackPassOp = Silk.NET.Vulkan.StencilOp.Zero;
            mutatedEds.StencilBackDepthFailOp = Silk.NET.Vulkan.StencilOp.DecrementAndClamp;
            mutatedEds.StencilBackCompareOp = Silk.NET.Vulkan.CompareOp.Greater;
            mutatedEds.DepthBiasEnable = true;
            mutatedEds.RasterizerDiscardEnable = true;

            PipelineUid baseCanon = baseState.GetCanonicalUid(useEds1: true, useEds2: true);
            PipelineUid mutatedCanon = mutatedEds.GetCanonicalUid(useEds1: true, useEds2: true);
            bool eds12CollapsedOk = baseCanon.Equals(ref mutatedCanon) && baseCanon.GetHashCode() == mutatedCanon.GetHashCode();

            PipelineState mutatedBias = baseState;
            mutatedBias.DepthBiasEnable = true;
            PipelineState mutatedDiscard = baseState;
            mutatedDiscard.RasterizerDiscardEnable = true;
            PipelineUid baseNoEds2 = baseState.GetCanonicalUid(useEds1: true, useEds2: false);
            PipelineUid biasNoEds2 = mutatedBias.GetCanonicalUid(useEds1: true, useEds2: false);
            PipelineUid discardNoEds2 = mutatedDiscard.GetCanonicalUid(useEds1: true, useEds2: false);
            bool eds2GateOk = !baseNoEds2.Equals(ref biasNoEds2) && !baseNoEds2.Equals(ref discardNoEds2);

            PipelineState diffTopo = baseState;
            diffTopo.Topology = Silk.NET.Vulkan.PrimitiveTopology.TriangleStrip;
            PipelineState diffRestart = baseState;
            diffRestart.PrimitiveRestartEnable = true;
            PipelineState diffClamp = baseState;
            diffClamp.DepthClampEnable = true;
            PipelineState diffLogicOp = baseState;
            diffLogicOp.LogicOpEnable = true;
            PipelineState diffHasDs = baseState;
            diffHasDs.HasDepthStencil = false;
            PipelineState diffColorMask = baseState;
            diffColorMask.ColorAttachmentMask = 0b0000_0011;
            PipelineState diffBlend = baseState;
            diffBlend.Internal.ColorBlendAttachmentState[0].BlendEnable = true;
            PipelineState diffFmt = baseState;
            diffFmt.Internal.AttachmentFormats[0] = Silk.NET.Vulkan.Format.B8G8R8A8Unorm;

            PipelineUid uTopo = diffTopo.GetCanonicalUid(true, true);
            PipelineUid uRestart = diffRestart.GetCanonicalUid(true, true);
            PipelineUid uClamp = diffClamp.GetCanonicalUid(true, true);
            PipelineUid uLogic = diffLogicOp.GetCanonicalUid(true, true);
            PipelineUid uHasDs = diffHasDs.GetCanonicalUid(true, true);
            PipelineUid uMask = diffColorMask.GetCanonicalUid(true, true);
            PipelineUid uBlend = diffBlend.GetCanonicalUid(true, true);
            PipelineUid uFmt = diffFmt.GetCanonicalUid(true, true);
            bool nonEdsDistinctOk =
                !baseCanon.Equals(ref uTopo) &&
                !baseCanon.Equals(ref uRestart) &&
                !baseCanon.Equals(ref uClamp) &&
                !baseCanon.Equals(ref uLogic) &&
                !baseCanon.Equals(ref uHasDs) &&
                !baseCanon.Equals(ref uMask) &&
                !baseCanon.Equals(ref uBlend) &&
                !baseCanon.Equals(ref uFmt);

            byte[] uuid = new byte[16];
            for (int i = 0; i < uuid.Length; i++)
            {
                uuid[i] = (byte)(0xA0 + i);
            }

            byte[] vkHeaderBlob = new byte[48];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(vkHeaderBlob.AsSpan(0, 4), 32u);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(vkHeaderBlob.AsSpan(4, 4), 1u);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(vkHeaderBlob.AsSpan(8, 4), 0x8086u);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(vkHeaderBlob.AsSpan(12, 4), 0x64A0u);
            uuid.CopyTo(vkHeaderBlob, 16);

            byte[] badVersionBlob = (byte[])vkHeaderBlob.Clone();
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(badVersionBlob.AsSpan(4, 4), 2u);
            byte[] badUuidBlob = (byte[])vkHeaderBlob.Clone();
            badUuidBlob[21] ^= 0xFF;
            byte[] badHeaderLenBlob = (byte[])vkHeaderBlob.Clone();
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(badHeaderLenBlob.AsSpan(0, 4), 64u);

            bool vkHeaderOk =
                VulkanPipelineDiskCache.IsValidVkPipelineCacheHeader(vkHeaderBlob, 0x8086u, 0x64A0u, uuid) &&
                !VulkanPipelineDiskCache.IsValidVkPipelineCacheHeader(vkHeaderBlob.AsSpan(0, 31), 0x8086u, 0x64A0u, uuid) &&
                !VulkanPipelineDiskCache.IsValidVkPipelineCacheHeader(badVersionBlob, 0x8086u, 0x64A0u, uuid) &&
                !VulkanPipelineDiskCache.IsValidVkPipelineCacheHeader(vkHeaderBlob, 0x10DEu, 0x64A0u, uuid) &&
                !VulkanPipelineDiskCache.IsValidVkPipelineCacheHeader(vkHeaderBlob, 0x8086u, 0x6400u, uuid) &&
                !VulkanPipelineDiskCache.IsValidVkPipelineCacheHeader(badUuidBlob, 0x8086u, 0x64A0u, uuid) &&
                !VulkanPipelineDiskCache.IsValidVkPipelineCacheHeader(badHeaderLenBlob, 0x8086u, 0x64A0u, uuid);

            byte[] emptyVariantsBlob = VulkanPipelineDiskCache.SerializeVariants(ReadOnlySpan<PipelineVariantRecord>.Empty, 3u, 0x8086u, 0x64A0u);
            bool emptyRoundTripOk =
                VulkanPipelineDiskCache.TryDeserializeVariants(emptyVariantsBlob, 3u, 0x8086u, 0x64A0u, out PipelineVariantRecord[] emptyOut) &&
                emptyOut.Length == 0;

            PipelineVariantRecord[] recs =
            [
                new PipelineVariantRecord { ProgramHash = new Hash128(0x1122334455667788UL, 0x99AABBCCDDEEFF00UL), CanonicalUid = baseCanon },
                new PipelineVariantRecord { ProgramHash = new Hash128(0x0102030405060708UL, 0x1020304050607080UL), CanonicalUid = uTopo },
                new PipelineVariantRecord { ProgramHash = new Hash128(0xFFEEDDCCBBAA9988UL, 0x7766554433221100UL), CanonicalUid = uBlend },
            ];

            byte[] variantsBlob = VulkanPipelineDiskCache.SerializeVariants(recs, 3u, 0x8086u, 0x64A0u);
            bool roundTripOk =
                VulkanPipelineDiskCache.TryDeserializeVariants(variantsBlob, 3u, 0x8086u, 0x64A0u, out PipelineVariantRecord[] decoded) &&
                decoded.Length == recs.Length;

            if (roundTripOk)
            {
                for (int i = 0; i < recs.Length; i++)
                {
                    PipelineUid expectedUid = recs[i].CanonicalUid;
                    if (decoded[i].ProgramHash != recs[i].ProgramHash || !decoded[i].CanonicalUid.Equals(ref expectedUid))
                    {
                        roundTripOk = false;
                        break;
                    }
                }
            }

            byte[] corruptedVariants = (byte[])variantsBlob.Clone();
            corruptedVariants[corruptedVariants.Length - 1] ^= 0x01;
            PipelineState badAttrCountState = baseState;
            badAttrCountState.VertexAttributeDescriptionsCount = 40;
            byte[] badAttrBlob = VulkanPipelineDiskCache.SerializeVariants(
                [new PipelineVariantRecord { ProgramHash = new Hash128(1UL, 2UL), CanonicalUid = badAttrCountState.GetCanonicalUid(true, true) }],
                3u,
                0x8086u,
                0x64A0u);

            bool rejectCorruptOrMismatchOk =
                !VulkanPipelineDiskCache.TryDeserializeVariants(corruptedVariants, 3u, 0x8086u, 0x64A0u, out _) &&
                !VulkanPipelineDiskCache.TryDeserializeVariants(variantsBlob, 1u, 0x8086u, 0x64A0u, out _) &&
                !VulkanPipelineDiskCache.TryDeserializeVariants(variantsBlob, 3u, 0x1002u, 0x64A0u, out _) &&
                !VulkanPipelineDiskCache.TryDeserializeVariants(variantsBlob.AsSpan(0, variantsBlob.Length - 8), 3u, 0x8086u, 0x64A0u, out _) &&
                !VulkanPipelineDiskCache.TryDeserializeVariants(badAttrBlob, 3u, 0x8086u, 0x64A0u, out _);

            CompatRenderPassKey rpBase = new(in baseCanon);
            CompatRenderPassKey rpMutated = new(in mutatedCanon);
            CompatRenderPassKey rpDiffMask = new(in uMask);
            bool compatRpKeyOk =
                rpBase.Equals(rpMutated) &&
                rpBase.GetHashCode() == rpMutated.GetHashCode() &&
                !rpBase.Equals(rpDiffMask);

            Hash128 glslHashA = VulkanPipelineDiskCache.ComputeProgramHash([new ShaderSource("void main(){gl_FragColor=vec4(1);}", ShaderStage.Fragment, TargetLanguage.Glsl)]);
            Hash128 glslHashB = VulkanPipelineDiskCache.ComputeProgramHash([new ShaderSource("void main(){gl_FragColor=vec4(0);}", ShaderStage.Fragment, TargetLanguage.Glsl)]);
            Hash128 spirvHashA = VulkanPipelineDiskCache.ComputeProgramHash([new ShaderSource([1, 2, 3, 4], ShaderStage.Fragment, TargetLanguage.Spirv)]);
            bool progHashOk = glslHashA != default && glslHashA != glslHashB && glslHashA != spirvHashA;

            PipelineState strideA = baseState;
            strideA.Internal.VertexBindingDescriptions[0] = new(0, 0, Silk.NET.Vulkan.VertexInputRate.Vertex);
            strideA.Internal.VertexBindingDescriptions[1] = new(1, 16, Silk.NET.Vulkan.VertexInputRate.Vertex);
            strideA.VertexBindingDescriptionsCount = 2;
            PipelineState strideB = strideA;
            strideB.Internal.VertexBindingDescriptions[1] = new(1, 32, Silk.NET.Vulkan.VertexInputRate.Vertex);
            PipelineUid uStrideDynA = strideA.GetCanonicalUid(true, true, useDynamicStride: true);
            PipelineUid uStrideDynB = strideB.GetCanonicalUid(true, true, useDynamicStride: true);
            PipelineUid uStrideStaticA = strideA.GetCanonicalUid(true, true, useDynamicStride: false);
            PipelineUid uStrideStaticB = strideB.GetCanonicalUid(true, true, useDynamicStride: false);
            bool dynStrideOk =
                uStrideDynA.Equals(ref uStrideDynB) &&
                uStrideDynA.GetHashCode() == uStrideDynB.GetHashCode() &&
                !uStrideStaticA.Equals(ref uStrideStaticB) &&
                VulkanPipelineDiskCache.GetEdsFlags(true, true, true) == 7u;

            bool pass = eds12CollapsedOk && eds2GateOk && nonEdsDistinctOk && vkHeaderOk && emptyRoundTripOk && roundTripOk && rejectCorruptOrMismatchOk && compatRpKeyOk && progHashOk && dynStrideOk;
            results.Add(new(
                "ryu-gameplay-fixes",
                "Vulkan EDS & pipeline sidecar",
                pass,
                $"eds12={eds12CollapsedOk} eds2Gate={eds2GateOk} nonEds={nonEdsDistinctOk} vkHdr={vkHeaderOk} emptyRT={emptyRoundTripOk} rt={roundTripOk} reject={rejectCorruptOrMismatchOk} rpKey={compatRpKeyOk} progHash={progHashOk} dynStride={dynStrideOk}",
                0,
                0,
                0,
                pass ? "keep" : "fail"));
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TriUint12
        {
            public uint A;
            public uint B;
            public uint C;
        }

        private static void RunRc2PipelineAndDescriptorChecks(List<BenchCaseResult> results)
        {
            // 1. Verify division-free DescriptorSetTemplateWriter.Push<T> across 24B, 8B, and 12B element sizes.
            NativeVulkanDescriptors.NativeDescriptorBufferInfo[] bufs =
            [
                new() { BufferHandle = 0x1111_2222_3333_4444UL, Offset = 256UL, Range = 1024UL },
                new() { BufferHandle = 0x5555_6666_7777_8888UL, Offset = 512UL, Range = 2048UL },
            ];
            ulong[] scalars = [0x0102_0304_0506_0708UL, 0x1112_1314_1516_1718UL, 0x2122_2324_2526_2728UL];
            TriUint12[] oddStructs =
            [
                new() { A = 0x10203040u, B = 0x50607080u, C = 0x90A0B0C0u },
                new() { A = 0xCAFEBABEu, B = 0xDEADBEEFu, C = 0x13572468u },
            ];

            byte[] packed = new byte[(bufs.Length * 24) + (scalars.Length * 8) + (oddStructs.Length * 12)];
            var writer = new DescriptorSetTemplateWriter(packed);
            writer.Push<NativeVulkanDescriptors.NativeDescriptorBufferInfo>(bufs);
            writer.Push<ulong>(scalars);
            writer.Push<TriUint12>(oddStructs);

            byte[] expected = new byte[packed.Length];
            int off = 0;
            MemoryMarshal.AsBytes(bufs.AsSpan()).CopyTo(expected.AsSpan(off));
            off += bufs.Length * 24;
            MemoryMarshal.AsBytes(scalars.AsSpan()).CopyTo(expected.AsSpan(off));
            off += scalars.Length * 8;
            MemoryMarshal.AsBytes(oddStructs.AsSpan()).CopyTo(expected.AsSpan(off));
            bool pushExactOk = packed.AsSpan().SequenceEqual(expected);

            // 2. Verify GPL unified-memory caps and ShouldEnableGpl env parsing.
            var (sharedSimple, sharedShader) = VulkanGplLibraryCache.GetLibraryCaps(isSharedMemory: true);
            var (dedSimple, dedShader) = VulkanGplLibraryCache.GetLibraryCaps(isSharedMemory: false);
            bool gplCapsOk = sharedSimple == 256 && sharedShader == 256 && dedSimple == 2048 && dedShader == 4096;
            bool gplEnvOk =
                VulkanGplLibraryCache.ShouldEnableGpl("1", supportsGpl: true, isMoltenVk: false, defaultEnabled: false) &&
                !VulkanGplLibraryCache.ShouldEnableGpl("0", supportsGpl: true, isMoltenVk: false, defaultEnabled: true) &&
                !VulkanGplLibraryCache.ShouldEnableGpl(null, supportsGpl: true, isMoltenVk: false, defaultEnabled: false) &&
                VulkanGplLibraryCache.ShouldEnableGpl(null, supportsGpl: true, isMoltenVk: false, defaultEnabled: true) &&
                !VulkanGplLibraryCache.ShouldEnableGpl("1", supportsGpl: true, isMoltenVk: true, defaultEnabled: true) &&
                !VulkanGplLibraryCache.ShouldEnableGpl("1", supportsGpl: false, isMoltenVk: false, defaultEnabled: true);

            // 3. Verify null-handle / disabled-mode guards never dereference null unmanaged function pointers.
            NativeMaxwellState.MapRegister(IntPtr.Zero, 0x100, 1);
            NativeMaxwellState.MapRange(IntPtr.Zero, 0, 64, 1);
            NativeMaxwellState.SetDirty(IntPtr.Zero, 0x100);
            NativeMaxwellState.ForceDirty(IntPtr.Zero, 1);
            NativeMaxwellState.SetAllDirty(IntPtr.Zero);
            NativeMaxwellState.ClearDirty(IntPtr.Zero, ulong.MaxValue);
            Span<uint> dirtyOut = stackalloc uint[4];
            bool nullGuardOk =
                NativeMaxwellState.GetDirtyMask(IntPtr.Zero) == 0 &&
                NativeMaxwellState.ScanChanges(IntPtr.Zero, expected, packed) == 0 &&
                NativeMaxwellState.CollectDirty(IntPtr.Zero, ulong.MaxValue, dirtyOut) == 0;

            Ryujinx.HLE.HOS.Kernel.Threading.NativeKernelScheduler.Schedule(IntPtr.Zero, 32, 0, 1);
            nullGuardOk &= !Ryujinx.HLE.HOS.Kernel.Threading.NativeKernelScheduler.HasScheduled(IntPtr.Zero, 0) &&
                           Ryujinx.HLE.HOS.Kernel.Threading.NativeKernelScheduler.FirstScheduled(IntPtr.Zero, 0) == 0;
            Ryujinx.HLE.HOS.Kernel.Threading.NativeKernelSync.UnsyncClear(IntPtr.Zero);
            nullGuardOk &= !Ryujinx.HLE.HOS.Kernel.Threading.NativeKernelSync.UnsyncRemoveWaiter(IntPtr.Zero, 0x1000, 1) &&
                           Ryujinx.HLE.HOS.Kernel.Threading.NativeKernelSync.UnsyncGetWaiterCount(IntPtr.Zero, 0x1000) == 0;
            nullGuardOk &= Ryujinx.Graphics.GAL.Multithreading.NativeGalQueue.SpscPendingCount(IntPtr.Zero) == 0 &&
                           Ryujinx.Graphics.GAL.Multithreading.NativeGalQueue.SpscRelease(IntPtr.Zero) == -1;

            // 4. Simulate 3 concurrent audio sessions (1024 + 240 + 1024 frames, matching Pikmin 4 / Another Eden)
            // across periodic 150ms host callback stalls with 0 lost or aliased buffers.
            int[] streamFrames = [1024, 240, 1024];
            bool multiAudioOk = true;
            for (int sIdx = 0; sIdx < streamFrames.Length; sIdx++)
            {
                int pktFrames = streamFrames[sIdx];
                byte[] pktBytes = new byte[pktFrames * 4];
                var ring = new DynamicRingBuffer();
                var q = new ConcurrentQueue<SDL3AudioBuffer>();
                ulong played = 0;
                ulong produced = 0;

                for (int tick = 0; tick < 300; tick++)
                {
                    uint queuedCount = (uint)q.Count;
                    ulong queuedBytes = (ulong)ring.Length;
                    if (AudioDeviceSession.ShouldFlushNextBuffer(1, queuedCount, 16, queuedBytes))
                    {
                        var buf = new AudioBuffer { DataPointer = 0x9000_0000UL + (ulong)(tick & 1) * 0x1000UL, DataSize = (ulong)pktBytes.Length };
                        ring.Write(pktBytes, 0, pktBytes.Length);
                        q.Enqueue(new SDL3AudioBuffer(buf, buf.DataPointer, (ulong)pktFrames));
                        produced += (ulong)pktFrames;
                    }

                    // 150ms stall window around tick 100..129, otherwise drain 480-frame Quantum
                    if (tick < 100 || tick >= 130)
                    {
                        int bufferedFrames = ring.Length / 4;
                        var (readF, dropF) = SDL3HardwareDeviceSession.ComputeDrainPlan(bufferedFrames, 480, pktFrames);
                        if (dropF > 0)
                        {
                            ring.Clear(dropF * 4);
                        }
                        if (readF > 0)
                        {
                            byte[] tmp = new byte[readF * 4];
                            multiAudioOk &= ring.Read(tmp, 0, tmp.Length) == tmp.Length;
                        }
                        SDL3HardwareDeviceSession.AdvancePlayedBuffers(q, (ulong)(readF + dropF), ref played);
                    }
                }

                int tailGuard = 0;
                while (ring.Length > 0 && tailGuard++ < 100)
                {
                    var (readF, dropF) = SDL3HardwareDeviceSession.ComputeDrainPlan(ring.Length / 4, 480, pktFrames);
                    if (dropF > 0) ring.Clear(dropF * 4);
                    if (readF > 0)
                    {
                        byte[] tmp = new byte[readF * 4];
                        multiAudioOk &= ring.Read(tmp, 0, tmp.Length) == tmp.Length;
                    }
                    SDL3HardwareDeviceSession.AdvancePlayedBuffers(q, (ulong)(readF + dropF), ref played);
                }

                multiAudioOk &= ring.Length == 0 && q.IsEmpty && played == produced && produced > 0;
            }

            bool pass = pushExactOk && gplCapsOk && gplEnvOk && nullGuardOk && multiAudioOk;
            results.Add(new(
                "ryu-gameplay-fixes",
                "RC2 Push<T>, GPL & 3-stream audio",
                pass,
                $"push={pushExactOk} gplCaps={gplCapsOk} gplEnv={gplEnvOk} nullGuard={nullGuardOk} multiAudio={multiAudioOk}",
                0,
                0,
                0,
                pass ? "keep" : "fail"));
        }
    }
}
