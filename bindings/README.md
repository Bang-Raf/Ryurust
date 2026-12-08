# Bindings

## C# (`csharp/`)

P/Invoke wrappers and runtime control for all **32 crates**, synced verbatim
with the Ryubing integration patch (`integration/ryubing/ryurust-integration.patch`).
Each file belongs at the path shown below under `src/` in a Ryubing checkout:

| Wrapper | Path in Ryubing `src/` | Crate | Default Optimal |
| :--- | :--- | :--- | :---: |
| `RyurustRuntime.cs` | `Ryujinx.Common/` | runtime mode/ablation/stats controller | core |
| `NativeAudioDsp.cs` | `Ryujinx.Audio/Renderer/Dsp/` | `ryu-audio-dsp` | **on** |
| `NativeAudioFx.cs` | `Ryujinx.Audio/Renderer/Dsp/` | `ryu-audio-fx` | off |
| `NativeAudioMixer.cs` | `Ryujinx.Audio/Renderer/Dsp/` | `ryu-audio-mixer` | off |
| `NativeAudioResampler.cs` | `Ryujinx.Audio/Renderer/Dsp/` | `ryu-audio-resampler` | **on** (ADPCM / resample >= 2048) |
| `NativeBufferDiff.cs` | `Ryujinx.Graphics.Gpu/Memory/` | `ryu-buffer-diff` | **on** (>= 4 KiB) |
| `NativeCommonHash.cs` | `Ryujinx.Common/` | `ryu-common-hash` | **on** |
| `NativeGalQueue.cs` | `Ryujinx.Graphics.GAL/Multithreading/` | `ryu-gal-queue` | off |
| `NativeGpuGpFifo.cs` | `Ryujinx.Graphics.Gpu/Engine/GPFifo/` | `ryu-gpu-gpfifo` | off |
| `NativeHost1xSyncpoint.cs` | `Ryujinx.Graphics.Host1x/` | `ryu-host1x-syncpoint` | off |
| `NativeIntervalTree.cs` | `Ryujinx.Common/Collections/` | `ryu-interval-tree` | **on** |
| `NativeIpcParser.cs` | `Ryujinx.HLE/HOS/Ipc/` | `ryu-ipc-parser` | **on** |
| `NativeJitRegAlloc.cs` | `ARMeilleure/CodeGen/RegisterAllocators/` | `ryu-jit-regalloc` | **on** (>= 32 words) |
| `NativeKernelScheduler.cs` | `Ryujinx.HLE/HOS/Kernel/Threading/` | `ryu-kernel-scheduler` | off |
| `NativeKernelSync.cs` | `Ryujinx.HLE/HOS/Kernel/Threading/` | `ryu-kernel-sync` | off |
| `NativeMaxwellState.cs` | `Ryujinx.Common/` | `ryu-maxwell-state` | off (`Equals` wired; `GetHashCode` C#) |
| `NativeMemoryPageTable.cs` | `Ryujinx.Memory/` | `ryu-memory-pagetable` | **on** |
| `NativeMemoryTracking.cs` | `Ryujinx.Memory/Tracking/` | `ryu-memory-tracking` | **on** |
| `NativeMotionFusion.cs` | `Ryujinx.Input/Motion/` | `ryu-motion-fusion` | **on** |
| `NativePixelConverter.cs` | `Ryujinx.Graphics.Texture/` | `ryu-pixel-converter` | **on** (>= 4 KiB) |
| `NativeRomFsIndexer.cs` | `Ryujinx.HLE/FileSystem/` | `ryu-romfs-indexer` | **on** |
| `NativeShaderCache.cs` | `Ryujinx.Graphics.Gpu/Shader/DiskCache/` | `ryu-shader-cache` | **on** |
| `NativeShaderTranspiler.cs` | `Ryujinx.Graphics.Shader/` | `ryu-shader-transpiler` | off (incomplete SPIR-V prototype, not live-wired) |
| `NativeStorageFs.cs` | `Ryujinx.HLE/FileSystem/` | `ryu-storage-fs` | **on** |
| `NativeSurfaceFlingerQueue.cs` | `Ryujinx.HLE/HOS/Services/SurfaceFlinger/` | `ryu-surfaceflinger-queue` | off |
| `NativeTegraMme.cs` | `Ryujinx.Graphics.Gpu/Engine/MME/` | `ryu-tegra-mme` | **on** |
| `NativeTegraSwizzle.cs` | `Ryujinx.Graphics.Texture/` | `ryu-tegra-swizzle` | **on** |
| `NativeTextureAstc.cs` | `Ryujinx.Graphics.Texture/Astc/` | `ryu-texture-astc` | **on** |
| `NativeTextureBcn.cs` | `Ryujinx.Graphics.Texture/` | `ryu-texture-bcn` | **on** |
| `NativeTextureMatcher.cs` | `Ryujinx.Graphics.Gpu/Image/` | `ryu-texture-matcher` | off |
| `NativeVideoNvdec.cs` | `Ryujinx.Graphics.Nvdec.Vp9/` | `ryu-video-nvdec` | **on** |
| `NativeVideoVic.cs` | `Ryujinx.Graphics.Vic/` | `ryu-video-vic` | off |
| `NativeVulkanDescriptors.cs` | `Ryujinx.Graphics.Vulkan/` | `ryu-vulkan-descriptors` | off |

Also note `integration/ryubing/` ships `Ryujinx.HLE/FileSystem/NativeRomFsImage.cs`
(only in the integration patch because it depends on LibHac).

### How loading & A/B controls work

Each wrapper resolves `lib<crate_name>.so` (`.dll` / `.dylib` on other OSes)
at static-constructor time, probing the app directory, `lib/`,
`runtimes/linux-x64/native/`, then the system loader. It looks up every export
with `NativeLibrary.TryGetExport`, verifies the crate's `*_version()` export, and
computes `IsAvailable` through `RyurustRuntime`:

- **`RYURUST_MODE=optimal`** (default): enables the **19** libraries whose
  `DefaultOptimal` is `true` (matching `integration/ryubing/ACTIVE_LIBS`).
- **`RYURUST_MODE=all`**: enables all **31** live-wired libraries present in
  `lib/` (build against `integration/ryubing/ALL_LIBS` to package all 31).
- **`RYURUST_MODE=off`**: forces all native wrappers to return `IsAvailable = false`
  so Ryubing executes pure C# in-process (for A/B comparisons without
  rebuilding).
- **`RYURUST_DISABLE=<lib1,lib2,...>`**: disables individual libraries for
  per-crate ablation experiments.
- **`RYURUST_STATS=1`**: tracks per-library `RecordCall` / `RecordFallback`
  counters and prints a `Ryurust Runtime Summary` table at exit.

Every wrapper logs one line through Ryujinx's `Logger` (`LogClass.Application`)
when first touched, and callers fall back automatically to original C# whenever
`IsAvailable` is `false` or a native call declines an edge case.

### Integration status

- **31 safe crates** are wired into Ryubing call sites and passed `.NET 10`
  output-parity verification (`RyurustBench`: 31/31 parity `true`).
- **19 libraries** are active in `ACTIVE_LIBS` (`DefaultOptimal = true`) after
  microbenchmark and real-game ablation checks.
- **12 wired libraries** stay `DefaultOptimal = false`: 7 because `.NET 10`
  microbenchmarks (`ryu-texture-matcher` 0.36x, `ryu-audio-mixer` 0.26x,
  `ryu-audio-fx` 1.01x, `ryu-host1x-syncpoint` 0.26x, `ryu-kernel-sync` 0.77x),
  Switch template-path zero-call audit (`ryu-vulkan-descriptors`, `0` calls at
  `>= 8` segments), or real-game OpenGL ablations (`ryu-gal-queue`) showed no net
  gain over C#, plus 5 per-call FFI-bound libraries (`ryu-gpu-gpfifo`,
  `ryu-maxwell-state`, `ryu-video-vic`, `ryu-kernel-scheduler`,
  `ryu-surfaceflinger-queue`) disabled in `v0.3.0` after 9-game Vulkan ablations.
- **`ryu-shader-transpiler`** remains un-wired in live Vulkan (`DefaultOptimal = false`)
  because its SPIR-V emitter is an incomplete prototype (`docs/KNOWN_ISSUES.md`).

### Behavior changes

Pre-release bug fixes kept exported signatures compatible; known edge-case
differences (including `ryu-gal-queue` `try_insert` wrap behavior and
`ryu-surfaceflinger-queue` state validation) are documented in
[`docs/KNOWN_ISSUES.md`](../docs/KNOWN_ISSUES.md).
