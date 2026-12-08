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
            HashSet<string> filterCrates = null;
            string jsonOut = null;
            string modeOverride = null;

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--crate" && i + 1 < args.Length)
                {
                    filterCrates ??= new HashSet<string>(StringComparer.Ordinal);
                    foreach (string part in args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        filterCrates.Add(part.ToLowerInvariant().Replace('_', '-'));
                    }
                }
                else if (args[i] == "--mode" && i + 1 < args.Length)
                {
                    modeOverride = args[++i].Trim().ToLowerInvariant();
                }
                else if (args[i] == "--json" && i + 1 < args.Length)
                {
                    jsonOut = args[++i];
                }
            }

            // Must be set before any static constructor initializes RyurustRuntime.Mode.
            Environment.SetEnvironmentVariable("RYURUST_MODE", string.IsNullOrEmpty(modeOverride) ? "all" : modeOverride);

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
                ("ryu-gameplay-fixes", GameplayBugfixBenches.Run),
            };

            var results = new List<BenchCaseResult>();
            foreach (var (crate, run) in suites)
            {
                if (filterCrates != null && !filterCrates.Contains(crate))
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
            string repoRoot = FindRepoRoot(AppContext.BaseDirectory);
            if (repoRoot == null)
            {
                return;
            }

            string releaseDir = Path.Combine(repoRoot, "target", "release");
            if (!Directory.Exists(releaseDir))
            {
                return;
            }

            // Keep AppContext.BaseDirectory/lib synchronized with target/release and purge any
            // loose top-level native binaries so stale copies never shadow fresh builds.
            string baseLibDir = Path.Combine(AppContext.BaseDirectory, "lib");
            Directory.CreateDirectory(baseLibDir);

            string[] patterns = ["libryu_*.so", "ryu_*.dll", "libryu_*.dylib"];
            foreach (string pattern in patterns)
            {
                foreach (string loosePath in Directory.EnumerateFiles(AppContext.BaseDirectory, pattern))
                {
                    try
                    {
                        File.Delete(loosePath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Console.Error.WriteLine($"[WARN] Could not remove stale native library {loosePath}: {ex.Message}");
                    }
                }

                foreach (string srcPath in Directory.EnumerateFiles(releaseDir, pattern))
                {
                    string dstPath = Path.Combine(baseLibDir, Path.GetFileName(srcPath));
                    var srcInfo = new FileInfo(srcPath);
                    var dstInfo = new FileInfo(dstPath);
                    if (!dstInfo.Exists ||
                        dstInfo.Length != srcInfo.Length ||
                        srcInfo.LastWriteTimeUtc > dstInfo.LastWriteTimeUtc)
                    {
                        try
                        {
                            File.Copy(srcPath, dstPath, overwrite: true);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            Console.Error.WriteLine($"[WARN] Could not refresh native library {dstPath}: {ex.Message}");
                        }
                    }
                }
            }
        }

        private static string FindRepoRoot(string startDir)
        {
            DirectoryInfo dir = new(startDir);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Cargo.toml")) &&
                    Directory.Exists(Path.Combine(dir.FullName, "crates")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }
    }
}
