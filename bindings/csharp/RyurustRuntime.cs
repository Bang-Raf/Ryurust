using Ryujinx.Common.Logging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Ryujinx.Common
{
    /// <summary>
    /// Central runtime toggle and lightweight telemetry registry for Ryurust native libraries.
    /// Environment variables (read once at startup):
    ///   RYURUST_MODE=optimal|all|off (default: optimal)
    ///   RYURUST_ONLY=lib1,lib2 (enables ONLY the listed libraries, overrides RYURUST_MODE)
    ///   RYURUST_ENABLE=lib1,lib2 (force-enables listed libraries)
    ///   RYURUST_DISABLE=lib1,lib2 (force-disables listed libraries)
    ///   RYURUST_STATS=1 (tracks per-library native calls and fallback counts)
    /// </summary>
    public static class RyurustRuntime
    {
        public enum RuntimeMode
        {
            Optimal,
            All,
            Off,
        }

        private const int MaxLibraries = 64;
        private const int CounterStride = 8;

        public static readonly RuntimeMode Mode;
        public static readonly bool StatsEnabled;
        public static readonly bool BootProfileEnabled;
        public static readonly bool AllowBypass = string.Equals(
            Assembly.GetEntryAssembly()?.GetName().Name,
            "RyurustBench",
            StringComparison.Ordinal);
        public static volatile bool BypassNative;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsActive(bool isAvailable) => isAvailable && (!AllowBypass || !BypassNative);

        private static readonly HashSet<string> _onlySet;
        private static readonly HashSet<string> _enableSet;
        private static readonly HashSet<string> _disableSet;

        private static readonly object _regLock = new();
        private static readonly string[] _names = new string[MaxLibraries];
        private static readonly bool[] _available = new bool[MaxLibraries];
        private static readonly bool[] _optimal = new bool[MaxLibraries];
        private static readonly string[] _status = new string[MaxLibraries];
        private static readonly long[] _callCounts = new long[MaxLibraries * CounterStride];
        private static readonly long[] _fallbackCounts = new long[MaxLibraries * CounterStride];
        private static int _registeredCount;

        public static int DefaultRayonThreads(int logicalCores) => Math.Clamp(logicalCores / 2, 2, 6);

        static RyurustRuntime()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RAYON_NUM_THREADS")))
            {
                Environment.SetEnvironmentVariable("RAYON_NUM_THREADS", DefaultRayonThreads(Environment.ProcessorCount).ToString(CultureInfo.InvariantCulture));
            }

            string modeStr = Environment.GetEnvironmentVariable("RYURUST_MODE")?.Trim().ToLowerInvariant();
            Mode = modeStr switch
            {
                "all" => RuntimeMode.All,
                "off" or "none" or "0" => RuntimeMode.Off,
                _ => RuntimeMode.Optimal,
            };

            string statsStr = Environment.GetEnvironmentVariable("RYURUST_STATS")?.Trim().ToLowerInvariant();
            StatsEnabled = statsStr is "1" or "true" or "yes";

            string bootStr = Environment.GetEnvironmentVariable("RYURUST_BOOT_PROFILE")?.Trim().ToLowerInvariant();
            BootProfileEnabled = bootStr is "1" or "true" or "yes";

            _onlySet = ParseList(Environment.GetEnvironmentVariable("RYURUST_ONLY"));
            _enableSet = ParseList(Environment.GetEnvironmentVariable("RYURUST_ENABLE"));
            _disableSet = ParseList(Environment.GetEnvironmentVariable("RYURUST_DISABLE"));
        }

        private static string Normalize(string name)
        {
            return name.Trim().ToLowerInvariant().Replace('-', '_');
        }

        private static HashSet<string> ParseList(string raw)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return set;
            }

            foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                set.Add(Normalize(part));
            }
            return set;
        }

        private static readonly HashSet<string> _defaultOptimalSet = new(StringComparer.Ordinal)
        {
            "ryu_audio_dsp",
            "ryu_audio_resampler",
            "ryu_buffer_diff",
            "ryu_common_hash",
            "ryu_interval_tree",
            "ryu_ipc_parser",
            "ryu_jit_regalloc",
            "ryu_memory_pagetable",
            "ryu_memory_tracking",
            "ryu_motion_fusion",
            "ryu_pixel_converter",
            "ryu_romfs_indexer",
            "ryu_shader_cache",
            "ryu_storage_fs",
            "ryu_tegra_mme",
            "ryu_tegra_swizzle",
            "ryu_texture_astc",
            "ryu_texture_bcn",
            "ryu_video_nvdec",
        };

        public static bool IsDefaultOptimal(string libraryName) => _defaultOptimalSet.Contains(Normalize(libraryName));

        public static bool IsEnabled(string libraryName, bool defaultOptimal)
        {
            string key = Normalize(libraryName);

            if (_disableSet.Contains(key))
            {
                return false;
            }

            if (_enableSet.Contains(key))
            {
                return true;
            }

            if (_onlySet.Count > 0)
            {
                return _onlySet.Contains(key);
            }

            return Mode switch
            {
                RuntimeMode.Off => false,
                RuntimeMode.All => true,
                _ => defaultOptimal,
            };
        }

        public static int RegisterLibrary(string libraryName, bool isAvailable, bool defaultOptimal, string status)
        {
            if (!isAvailable && !IsEnabled(libraryName, defaultOptimal))
            {
                return -1;
            }

            lock (_regLock)
            {
                for (int i = 0; i < _registeredCount; i++)
                {
                    if (string.Equals(_names[i], libraryName, StringComparison.Ordinal))
                    {
                        _available[i] = isAvailable;
                        _optimal[i] = defaultOptimal;
                        _status[i] = status;
                        return i;
                    }
                }

                if (_registeredCount >= MaxLibraries)
                {
                    return -1;
                }

                int id = _registeredCount++;
                _names[id] = libraryName;
                _available[id] = isAvailable;
                _optimal[id] = defaultOptimal;
                _status[id] = status;
                return id;
            }
        }

        public static void RecordCall(int id)
        {
            if (StatsEnabled && (uint)id < (uint)MaxLibraries)
            {
                Interlocked.Increment(ref _callCounts[id * CounterStride]);
            }
        }

        public static void RecordFallback(int id)
        {
            if (StatsEnabled && (uint)id < (uint)MaxLibraries)
            {
                Interlocked.Increment(ref _fallbackCounts[id * CounterStride]);
            }
        }

        public static string GetSummaryString()
        {
            lock (_regLock)
            {
                var sb = new StringBuilder();
                sb.AppendLine($"=== Ryurust Runtime Summary (Mode={Mode}, Stats={StatsEnabled}, Registered={_registeredCount}) ===");
                for (int i = 0; i < _registeredCount; i++)
                {
                    long calls = Interlocked.Read(ref _callCounts[i * CounterStride]);
                    long fallbacks = Interlocked.Read(ref _fallbackCounts[i * CounterStride]);
                    sb.AppendLine($"  - {_names[i],-26} avail={_available[i],-5} opt={_optimal[i],-5} calls={calls,10} fallbacks={fallbacks,10} ({_status[i]})");
                }
                return sb.ToString();
            }
        }

        public static void DumpSummary()
        {
            Logger.Notice.Print(LogClass.Application, GetSummaryString());
        }

        public static IntPtr LoadNativeLibrary(string libraryName, Assembly callingAssembly, out string loadedFrom)
        {
            loadedFrom = null;
            if (!IsEnabled(libraryName, IsDefaultOptimal(libraryName)))
            {
                return IntPtr.Zero;
            }

            string ext = OperatingSystem.IsWindows() ? ".dll" : (OperatingSystem.IsMacOS() ? ".dylib" : ".so");
            string prefix = OperatingSystem.IsWindows() ? string.Empty : "lib";
            string fileName = $"{prefix}{libraryName}{ext}";

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] probePaths = [
                Path.Combine(baseDir, fileName),
                Path.Combine(baseDir, "lib", fileName),
                Path.Combine(baseDir, "runtimes", "linux-x64", "native", fileName),
                Path.Combine(baseDir, "..", "linux_test_suite", "lib", fileName),
                Path.Combine(baseDir, "..", "crates", "target", "release", fileName),
                Path.Combine(baseDir, "..", "..", "..", "..", "target", "release", fileName),
                Path.Combine(baseDir, "..", "..", "..", "..", "..", "target", "release", fileName),
                fileName
            ];

            foreach (string path in probePaths)
            {
                if (File.Exists(path) && NativeLibrary.TryLoad(path, out IntPtr h))
                {
                    loadedFrom = path;
                    return h;
                }
            }

            if (NativeLibrary.TryLoad(libraryName, callingAssembly, null, out IntPtr defaultHandle))
            {
                loadedFrom = $"{libraryName} (system library path)";
                return defaultHandle;
            }

            return IntPtr.Zero;
        }

        public static IntPtr GetExportPtr(IntPtr handle, string name, List<string> missingExports)
        {
            if (NativeLibrary.TryGetExport(handle, name, out IntPtr address))
            {
                return address;
            }
            missingExports.Add(name);
            return IntPtr.Zero;
        }

        public static void LogLoadResult(
            string libraryName,
            uint? version,
            string loadedFrom,
            string loadFailure,
            List<string> missingExports,
            bool isLoaded,
            bool isEnabled)
        {
            if (isLoaded && isEnabled)
            {
                uint ver = version ?? 0;
                string missing = missingExports.Count == 0 ? string.Empty : $" (missing exports: {string.Join(", ", missingExports)})";
                Logger.Info?.Print(LogClass.Application, $"Ryurust: using native {libraryName} {ver >> 16}.{ver & 0xFFFF} from {loadedFrom}{missing}");
            }
            else if (isLoaded && !isEnabled)
            {
                Logger.Info?.Print(LogClass.Application, $"Ryurust: loaded {libraryName} from {loadedFrom}, disabled by runtime policy (Mode={Mode}), using C#");
            }
            else if (!isLoaded && !IsEnabled(libraryName, IsDefaultOptimal(libraryName)))
            {
                return;
            }
            else if (loadedFrom == null && loadFailure == null)
            {
                Logger.Info?.Print(LogClass.Application, $"Ryurust: {libraryName} not found, using the C# implementation");
            }
            else
            {
                string reason = loadFailure
                    ?? (missingExports.Count != 0 ? $"missing exports: {string.Join(", ", missingExports)}" : "version too old");
                Logger.Warning?.Print(LogClass.Application, $"Ryurust: {libraryName} found at {loadedFrom ?? "an unknown path"} but not usable ({reason}), using the C# implementation");
            }
        }

        private static readonly List<(string Phase, double Ms, string Detail)> _bootPhases = new();

        public static void RecordBootPhase(string phase, double ms, string detail = null)
        {
            if (!BootProfileEnabled)
            {
                return;
            }

            lock (_regLock)
            {
                _bootPhases.Add((phase, ms, detail));
            }
        }

        public static void RecordBootElapsed(string phase, long startTimestamp, string detail = null)
        {
            if (!BootProfileEnabled)
            {
                return;
            }

            double ms = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            RecordBootPhase(phase, ms, detail);
        }

        public static string GetBootProfileString()
        {
            var sb = new StringBuilder();
            lock (_regLock)
            {
                sb.AppendLine($"=== Ryurust Boot Profile ({_bootPhases.Count} phases) ===");
                foreach (var (phase, ms, detail) in _bootPhases)
                {
                    string extra = string.IsNullOrEmpty(detail) ? string.Empty : $" ({detail})";
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  - {0,-24} {1,9:F2} ms{2}", phase, ms, extra));
                }
            }
            return sb.ToString();
        }
    }
}
