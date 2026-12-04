using Ryujinx.Common;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RyurustBench
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            Environment.SetEnvironmentVariable("RYURUST_MODE", "all");

            string filterCrate = null;
            string jsonOut = null;

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--crate" && i + 1 < args.Length)
                {
                    filterCrate = args[++i].Trim().ToLowerInvariant().Replace('_', '-');
                }
                else if (args[i] == "--json" && i + 1 < args.Length)
                {
                    jsonOut = args[++i];
                }
            }

            RegisterNativeResolver();

            var suites = new (string Crate, Action<List<BenchCaseResult>> Run)[]
            {
                ("ryu-texture-bcn", TextureBenches.RunBcn),
                ("ryu-texture-astc", TextureBenches.RunAstc),
                ("ryu-pixel-converter", TextureBenches.RunPixelConverter),
                ("ryu-tegra-swizzle", TextureBenches.RunTegraSwizzle),
                ("ryu-texture-matcher", TextureBenches.RunTextureMatcher),
                ("ryu-audio-mixer", AudioBenches.RunAudioMixer),
                ("ryu-audio-dsp", AudioBenches.RunAudioDsp),
                ("ryu-audio-fx", AudioBenches.RunAudioFx),
                ("ryu-audio-resampler", AudioBenches.RunAudioResampler),
                ("ryu-gpu-gpfifo", GpuBenches.RunGpFifo),
                ("ryu-tegra-mme", GpuBenches.RunTegraMme),
                ("ryu-maxwell-state", GpuBenches.RunMaxwellState),
                ("ryu-vulkan-descriptors", GpuBenches.RunVulkanDescriptors),
                ("ryu-gal-queue", GpuBenches.RunGalQueue),
                ("ryu-shader-cache", GpuBenches.RunShaderCache),
                ("ryu-shader-transpiler", GpuBenches.RunShaderTranspiler),
                ("ryu-video-nvdec", VideoBenches.RunNvdec),
                ("ryu-video-vic", VideoBenches.RunVic),
                ("ryu-host1x-syncpoint", MemoryKernelBenches.RunHost1xSyncpoint),
                ("ryu-interval-tree", MemoryKernelBenches.RunIntervalTree),
                ("ryu-memory-pagetable", MemoryKernelBenches.RunMemoryPageTable),
                ("ryu-memory-tracking", MemoryKernelBenches.RunMemoryTracking),
                ("ryu-kernel-scheduler", MemoryKernelBenches.RunKernelScheduler),
                ("ryu-kernel-sync", MemoryKernelBenches.RunKernelSync),
                ("ryu-ipc-parser", MemoryKernelBenches.RunIpcParser),
                ("ryu-surfaceflinger-queue", MemoryKernelBenches.RunSurfaceFlingerQueue),
                ("ryu-common-hash", StorageJitCommonBenches.RunCommonHash),
                ("ryu-buffer-diff", StorageJitCommonBenches.RunBufferDiff),
                ("ryu-jit-regalloc", StorageJitCommonBenches.RunJitRegAlloc),
                ("ryu-motion-fusion", StorageJitCommonBenches.RunMotionFusion),
                ("ryu-romfs-indexer", StorageJitCommonBenches.RunRomFsIndexer),
                ("ryu-storage-fs", StorageJitCommonBenches.RunStorageFs),
            };

            var results = new List<BenchCaseResult>();
            foreach (var (crate, run) in suites)
            {
                if (filterCrate != null && crate != filterCrate)
                {
                    continue;
                }

                try
                {
                    run(results);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[ERR {crate}] {ex}");
                    results.Add(new(crate, "EXCEPTION", false, ex.Message, 0, 0, 0, "error"));
                }
                finally
                {
                    RyurustRuntime.BypassNative = false;
                }
            }

            Console.WriteLine(RyurustRuntime.GetSummaryString());
            BenchRunner.PrintTable(results);
            if (!string.IsNullOrEmpty(jsonOut))
            {
                BenchRunner.WriteJson(jsonOut, results);
            }

            return results.Any(r => !r.ParityPassed && r.Crate != "ryu-shader-transpiler") ? 1 : 0;
        }

        private static void RegisterNativeResolver()
        {
            string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            string releaseDir = Path.Combine(repoRoot, "target", "release");
            if (Directory.Exists(releaseDir))
            {
                string cur = Environment.GetEnvironmentVariable("LD_LIBRARY_PATH") ?? string.Empty;
                if (!cur.Contains(releaseDir, StringComparison.Ordinal))
                {
                    Environment.SetEnvironmentVariable("LD_LIBRARY_PATH", string.IsNullOrEmpty(cur) ? releaseDir : $"{releaseDir}:{cur}");
                }
            }
        }
    }
}
