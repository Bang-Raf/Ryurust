using Ryujinx.Audio.Backends.Common;
using Ryujinx.Audio.Backends.SDL3;
using Ryujinx.Audio.Common;
using Ryujinx.Common;
using Ryujinx.Graphics.Gpu.Shader.DiskCache;
using Ryujinx.Graphics.Vulkan;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;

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
            bool codeGenOk = DiskCacheHostStorage.CodeGenVersion >= 7355u;

            bool pass = intelBiasOk && amdBiasOk && nonBiasedOk && codeGenOk;
            results.Add(new(
                "ryu-gameplay-fixes",
                "Gather bias & shader cache codegen",
                pass,
                $"intel={intelBiasOk} amd={amdBiasOk} othersZero={nonBiasedOk} codeGen={DiskCacheHostStorage.CodeGenVersion}",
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

            int remainingAfterStall = 7200 - dropStall - readStall;
            bool planOk =
                readPartial == 240 && dropPartial == 0 &&
                readZeroBuf == 0 && dropZeroBuf == 0 &&
                readZeroReq == 0 && dropZeroReq == 0 &&
                readStall == 480 &&
                remainingAfterStall == SDL3HardwareDeviceSession.TargetBufferedFrames &&
                readAudioOut1k == 1024 && dropAudioOut1k == 0 &&
                readAudioOut4k == 1024 && dropAudioOut4k == 0;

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

            bool pass = planOk && simOk;
            results.Add(new(
                "ryu-gameplay-fixes",
                "SDL3 FIFO & latency cap",
                pass,
                $"planOk={planOk} simOk={simOk} played={playedSamples}/{totalEnqueuedSamples}",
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

                // 1. Default launch: gamemoderun must NOT run, RAYON_NUM_THREADS must be set to DefaultRayonThreads(ProcessorCount).
                int code1 = RunScriptWithEnv(testScript, testPath, removeRayon: true, gameMode: null);
                bool defaultNoGm = code1 == 0 && !File.Exists(markerFile);
                string expectedRayon = $"RAYON={RyurustRuntime.DefaultRayonThreads(Environment.ProcessorCount).ToString(CultureInfo.InvariantCulture)}";
                bool rayonPropagated = File.Exists(envOutFile) && File.ReadAllText(envOutFile).Trim() == expectedRayon;

                // 2. Opt-in launch: RYURUST_GAMEMODE=1 must invoke gamemoderun.
                int code2 = RunScriptWithEnv(testScript, testPath, removeRayon: false, gameMode: "1");
                bool optInRunsGm = code2 == 0 && File.Exists(markerFile);

                return defaultNoGm && rayonPropagated && optInRunsGm;
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        private static int RunScriptWithEnv(string scriptPath, string pathEnv, bool removeRayon, string gameMode)
        {
            var psi = new ProcessStartInfo("sh", $"\"{scriptPath}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.Environment["PATH"] = pathEnv;
            if (removeRayon)
            {
                psi.Environment.Remove("RAYON_NUM_THREADS");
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
    }
}
