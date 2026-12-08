# Known Issues

Last reviewed: 2026-12-08.

This page lists what is still wrong or unfinished, followed by the issues
fixed before the first public release (so reviewers know what changed and
why). Anything still open is a good first issue; reference the crate name in
the PR title.

## Fixed in v0.4.0 (since v0.3.0)

- **Vulkan pipeline sidecar persistence, unified-memory GPL bounding & zero-division template push**:
  - Added `VulkanPipelineDiskCache` (`.vkcache` + `.variants` sidecars with `RYPV` v3 magic/header validation) and `VulkanCompatRenderPass` with direct `LoadInitialVkCache` + `PipelineBase.ReplaceInitialPipelineCache` initialization (eliminating `tempCache` + `vkMergePipelineCaches` ~210 MiB boot spike; *TOTK* ABBA `bootSwap` fell `172.9 -> 13.1 MB` / `-92.4%`, `1% Low` rose `5.20 -> 11.97 FPS`, and *Super Mario Party* warm `boot_pipe_ms` dropped `285.34 -> 6.00 ms` / `-97.9%` with graceful corrupt `0xdeadbeef` header recovery).
  - Bounded `VulkanGplLibraryCache` (`256/256` entries on shared-memory systems vs `2048/4096` discrete, per-program `EvictProgramLibraries`, empirical `ShouldEnableGpl` opt-in gate defaulting `false`, enabled via `RYURUST_VULKAN_GPL=1` — empirically validated because GPL=1 improves *Smash* `1% Low` `22.68 -> 28.06 FPS` `+23.7%` at `0 MB` swap while regressing *TOTK* `29.44 -> 27.12 FPS` / `bootSwap 19.5 -> 174.45 MB`).
  - Added Vulkan 1.3 negotiation, `EXT_extended_dynamic_state` / `EXT_extended_dynamic_state2` (`RYURUST_VULKAN_EDS`), `PipelineUid` canonicalization, and division-free `DescriptorSetTemplateWriter.Push<T>` (`MemoryMarshal.AsBytes(values).CopyTo(_data)`).
- **SDL3 PipeWire audio crackle/desync resolution & ADPCM batching**:
  - Kept persistent `_outputStream` with locked 240-frame `SDL_HINT_AUDIO_DEVICE_SAMPLE_FRAMES`, added `ComputeDrainPlan` drift/latency capping, avoided zero-padding `additionalAmount`, fixed `SDL3AudioBuffer.SourceBuffer` aliasing (`SDL3HardwareDeviceSession.cs`, `SDL3AudioBuffer.cs`), raised `AudioDeviceSession` default `bufferRegisteredLimit` (`4 -> 16`, `MinRegisteredBytesTarget = 16384`), and fixed `AudioManager` callback event reset ordering.
  - Added `CommandListBatcher.HasBatchableAdpcmVoices` non-ADPCM bypass in `Optimal` mode, `DataSourceHelper` sliced reads, `ryu-audio-resampler` v`0x0001_0001` (`ryu_adpcm_decode_and_resample_batch`, `decode_adpcm_sliced`, SSE4.1 unit-ratio resampling), and `ryu-audio-dsp` layout/overflow hardening. Verified over 60 s PipeWire PCM captures (`0` clipped samples, `0.02–0.20/s` hard-step glitches across *Another Eden*, *Pikmin 4*, and *Super Smash Bros. Ultimate* at `47.94–48.00 kHz`).
- **`ACTIVE_LIBS` (`18 -> 19`), batch FFI paths & handle safety guards**:
  - Promoted `ryu_tegra_mme` v`0x0001_0002` (`ryu_mme_match_hle` 13-entry macro matcher, `MME_FLAG_NEEDS_FALLBACK`) into `ACTIVE_LIBS`; kept `ryu_vulkan_descriptors` v`0x0001_0001` (`ryu_vk_desc_pack_segments`, `8.75x` at 10 segments) opt-in (`DefaultOptimal = false`) after `0` calls observed in Switch template workloads (`>= 8` segments).
  - Added inline `NativeMemoryPageTable.IsRangeNonZeroInline`/`IsContiguousInline` (`<= 64` pages), `ryu_interval_tree_arena_view` (`0x0001_0001`), `ryu_gpfifo_parse_runs_v3` (`0x0001_0002`), and null-handle/fnptr guards across `NativeGalQueue`, `NativeKernelScheduler`, `NativeKernelSync`, and `NativeMaxwellState`.

## Fixed in v0.3.0 (since v0.2.0)

- **FFI hot-path overhead reduction & `ACTIVE_LIBS` refinement (`23 -> 18` crates, `-90.23%` FFI calls)**:
  - Disabled 5 per-call FFI-bound wrappers in `RYURUST_MODE=optimal` (`ryu_gpu_gpfifo`, `ryu_maxwell_state`, `ryu_video_vic`, `ryu_kernel_scheduler`, `ryu_surfaceflinger_queue`), skipped loading/logging disabled libraries at startup in `RyurustRuntime.cs`, gated `BypassNative` to `RyurustBench`, and padded `RyurustRuntime` stat counters to prevent false sharing.
  - Added lock-free inline `NativeMemoryPageTable.ReadInline` via `ryu_pagetable_l0_ptr` (bumped crate ABI `0x0001_0000 -> 0x0001_0001`) plus `PageTable<T> : IDisposable` native teardown across `MemoryManagerHostMapped`, `NativePageTable`, and `HvMemoryManager`; added lazy init (`_useNative`), `_minStart`/`_maxStart`/`_maxEnd` bounds early exits, and `_singleNativeId` fast paths to `IntervalTree.cs` (plus root/range early exits in `ryu-interval-tree`); kept low-EOB blocks (`eob <= 1/12/38/135`) on C# in `Idct.cs` while skipping zero intermediate columns in `ryu-video-nvdec`; added IPC preflight/`MaybeUninit` hardening in `ryu-ipc-parser`; raised `ryu-tegra-swizzle` Rayon parallelism threshold to `2 MiB`; and added `Hash128.IncrementalXxh3` / `> 240`-byte gating in `NativeCommonHash.cs`.
- ***Super Mario Party* (`010036b0034e4000`) `VkSampler` OOM & startup thread race (`5/5` consecutive passes)**:
  - `SamplerHolder.cs` (`VulkanSamplerCache`) now deduplicates normalized keys, maps unconstrained custom border colors to standard `BorderColor` fallbacks, and quantizes LOD/anisotropy on `ErrorOutOfDeviceMemory`/`ErrorTooManyObjects`, while `SamplerPool.cs` (`MaxHardwareSamplerId = 0x8FF`) clamps sampler pool bounds across GPU accessors.
  - `KThread.cs` applies a TitleId-scoped (`0x010036B0034E4000UL`) 5.0 s one-shot startup delay (`_startupDelayNs` armed inside `CriticalSection`, bounds-checked `AddressSpaceSize` + `try/catch (InvalidMemoryRegionException)` in `HasPendingGuestThreadName("Bezel:ScriptBGGC"u8)`) and `HleProcessDebugger.cs` serializes initialization via `_loadLock`, raising *Super Mario Party* survival to `5/5` (`59.93–60.00 FPS`, `0` OOM, `0` kernel GPF vs `0%` on Upstream `1.3.352` and `v0.2.0`).
- **Vulkan descriptor, SPIR-V helper-lane & atomic disk shader cache hardening (`CodeGenVersion = 7361`)**:
  - Guarded fragment helper-lane `OpImageQueryLod` / implicit-LOD sampling (`GenerateLod.cs`), capped fragment `do-while` loops (`MaxFragmentDoWhileIterations = 2048`), preserved null descriptors (`VK_NULL_HANDLE`) when `SupportsNullDescriptors` is enabled (`NeedsFallbackDummyImageView`), clamped attachmentless framebuffer dimensions (`GetNullFramebufferSize`), refined Intel `UpdateAfterBindBit`/`PartiallyBoundBit` array layout flags (`PipelineLayoutFactory.cs`, `VulkanInitialization.cs`, `ResourceArray.cs`), fixed formatted image load fallback ordering (`ShaderProperties.cs`), and added compute-to-renderpass `BarrierBatch` (`ComputeShaderBit` + `_computeWrittenStorages.Clear()`). Bumped `DiskCacheHostStorage.CodeGenVersion` (`7355 -> 7361`).
  - `DiskCacheHostStorage.cs` and `ParallelDiskCacheLoader.cs` now stage host rebuilds to `*.tmp` via `GetTempOutputStreams` / `CommitTempOutputStreams`, guard `ReadHostCode` against 0-byte `host.toc` EOF loops (`TryRead`), and handle `IOException | UnauthorizedAccessException`.
- **Memory retention, PTC flush & host launcher defaults**:
  - Capped `RecyclableMemoryStreamManager` free pools (`16 MiB` small / `32 MiB` large in `MemoryStreamManager.cs`), fixed `ArrayPool` growth loops, made `Ptc.PreSave()` synchronous with `volatile _ptcTranslationsLoaded` (`Translator.cs`), and enabled `gamemoderun` by default (`RYURUST_GAMEMODE=0` opt-out) with scaled `RAYON_NUM_THREADS`.

## Fixed in v0.2.0 (since v0.2.0-rc.3)

- **Vulkan `textureGather` black 64×64 shadow-tile squares on Intel & AMD Linux (`VulkanRenderer.cs`, `DiskCacheHostStorage.cs`)**: Enabled `gatherBiasPrecision` (`GetGatherBiasPrecision`) using `Capabilities.SubTexelPrecisionBits` for `Vendor.Intel` and `Vendor.Amd` on Linux as well as Windows (fixes border texel gather rounding mismatches against NVIDIA Maxwell in *Tears of the Kingdom* cascade shadow masks on Mesa ANV/RADV), and bumped `DiskCacheHostStorage.CodeGenVersion` (`7354 -> 7355`) so existing `vulkan_intel.data` SPIR-V caches re-translate automatically from preserved `guest.data`.
- **Intel Arc / Lunar Lake / Battlemage push-descriptor corruption & Linux case sensitivity (`VulkanRenderer.cs`, `ShaderCollection.cs`)**: Expanded `IsIntelArcRenderer` (`(LNL)`, `(BMG)`, `(MTL)`, `(ARL)`, `(PTL)`, `(DG2)`, `(ATS`, `Arc` case-insensitively) and disabled broken push descriptors on Intel Linux (`HasPushDescriptorsBug`).
- **ASTC -> BC7 ISA detection hoist (`ryu-texture-bcn`, `ryu-texture-astc`) & unified-memory texture recompression note**: Introduced opaque `Bc7Isa::detect()` token hoisted once per `transcode_astc_to_bc7` call (removing per-tile AVX2 checks). Verified in *Tears of the Kingdom* v1.4.3 that on non-ASTC unified-memory iGPUs (`SupportsAstcCompression = false`, e.g. Intel Lunar Lake `11.4 GiB` GPU memory with Ryujinx's `2 GiB` `AutoDeleteCache`), keeping `enable_texture_recompression: false` avoids synchronous `GPU.MainThread` CPU BC7 encode frame-time spikes (`ServiceNv Wait`) while native `ryu-texture-astc` decodes ASTC->RGBA8.
- **SDL3 audio desync / crackle (`SDL3HardwareDeviceSession.cs`)**: Preserved partial DMA packet remainders via `Slice(bufferedOffset, readBytes)` and capped buffered audio drift post-stall (`MaxBufferedFrames = 1920`, `TargetBufferedFrames = 960` / `20 ms`).
- **Controller input settings persistence (`InputViewModel.cs`)**: Switched config persistence to `InputViewModel.Save()` (`try/finally` with synchronous `Config.json` fallback in headless/custom config paths).
- **Hybrid CPU scheduling (`Ryujinx.sh`, `RyurustRuntime.cs`)**: Opt-in `gamemoderun` (`RYURUST_GAMEMODE=1` off by default so Fedora GameMode doesn't pin hybrid P+E CPUs to 4 cores) and clamped `RAYON_NUM_THREADS` (`DefaultRayonThreads`: `4` on 8-core hosts) to prevent thread oversubscription.
- **Validation session (`v0.2.0` pre-release TOTK v1.4.3 on Fedora 44, Intel Ultra 7 256V / Mesa 26.2.7 ANV)**: 0 gameplay errors during active play (only normal `SurfaceFlinger DequeueBuffer` exit lines at teardown), regression-tested in `GameplayBugfixBenches` + isolated 45-frame headless Vulkan smoke tests.

## Open

### Incomplete crates

| Crate | Problem |
| :--- | :--- |
| `ryu-video-nvdec` | **Not a VP9 decoder.** It provides VP9 inverse transforms (IDCT/IADST) and the loop filter, plus a synthetic DC-only reconstruction used for testing and benchmarking. There is no bitstream/coefficient token decoding and no intra/inter prediction. `idct32` also truncates its inputs to `i16` (fine for 8-bit content, not for high bit depth). |
| `ryu-shader-transpiler` | **Output is not valid SPIR-V.** Operands are fresh IDs that are never defined, `FFMA` is emitted as `FMul`, `BRA` ignores its target, and MOV/LDC/TEX and other opcodes emit nothing. Unknown opcodes are guessed from bits 20–23 and translation stops at the first `EXIT`. Treat it as a prototype. |

### Correctness gaps and edge cases

| Crate | Problem |
| :--- | :--- |
| `ryu-jit-regalloc` | Spill choice uses the furthest interval end (Poletto/Sarkar), not C#'s next-use position plus interval splitting: this crate's intervals carry no use lists and are never split. |
| `ryu-texture-astc` | Matching C# made decoding slower: about 3–8% per valid block, and 12–35% per invalid block, because blocks that used to be rejected early now go through the same steps as in C#. Real textures are almost all valid blocks; the Criterion benchmark uses random blocks (~94% invalid), so its numbers overstate the cost. See [BENCHMARKS.md](BENCHMARKS.md). |
| `ryu-interval-tree` | At n = 128 the balanced tree is no faster than the old sorted array, and the slice query may be 5–15% slower (within benchmark noise). From a few hundred entries up it is clearly faster. |
| `ryu-romfs-indexer` | **Only used with RomFS mods.** A game reads its own RomFS from the raw image (`OpenDataStorageByCurrentProcess`), so the emulator never looks up paths in it during play. The one place Ryubing does is `ModLoader.ApplyRomFsMods`, which locates every base-game file once when building a modded RomFS; that now uses the native index. Without RomFS mods the crate is not used. |

### Incomplete & disabled-by-default crates (2026-12-04 audit)

- **`ryu-shader-transpiler` (not live-wired, `DefaultOptimal = false`)**: Output is still an incomplete SPIR-V prototype; it is benchmarked in `RyurustBench` only and never wired into Ryubing's live Vulkan shader pipeline.
- **12 wired crates disabled in `RYURUST_MODE=optimal` (`DefaultOptimal = false`)**:
  - Measured slower, parity-neutral, or zero-call in `.NET 10` / Switch workload audits (`RyurustBench` & real-game telemetry): `ryu-texture-matcher` (0.359x), `ryu-audio-mixer` (0.23x on steady-state `.NET 10` Tier-1 JIT for both `MixRamp 240` and `MixRampGrouped 16ch x 240`), `ryu-audio-fx` (1.012x), `ryu-vulkan-descriptors` (`0` Switch calls at `>= 8`-segment template path), `ryu-host1x-syncpoint` (0.255x), `ryu-kernel-sync` (0.769x / 0.80x).
  - Measured regressive or net-neutral/high-FFI-overhead in real-game ablations: `ryu-gal-queue` (`CircularSpanPool`), plus the 5 per-call FFI-bound crates disabled in `v0.3.0` (`ryu-gpu-gpfifo`, `ryu-maxwell-state`, `ryu-video-vic`, `ryu-kernel-scheduler`, `ryu-surfaceflinger-queue`).
  - Partial call-site gating inside active crates: `ryu-audio-resampler` stays active for ADPCM (`2.238x`) and gates `Resample` to `>= 2048` samples (since 240-sample resample measured `0.698x`).

### Headless testing environment notes (2026-12-04)

- **Vulkan ANV `ErrorOutOfDeviceMemory` resolved (post-`v0.2.0-rc.1`)**: Fixed `TextureStorage..ctor` (`src/Ryujinx.Graphics.Vulkan/TextureStorage.cs`) passing `Extent3D(0, 0, 1)` to `vkCreateImage` by clamping dimensions to `>= 1`. Vulkan now boots and renders cleanly on Intel Arc LNL / Mesa 26.2.7 ANV across SMP, SMBJ, and TOTK.
- **Headless `--use-main-config` fixed (post-`v0.2.0-rc.1`)**: `HeadlessRyujinx.cs` now calls `AppDataManager.Initialize` + `ReloadConfig()` before `option.InheritMainConfig(...)` so `EnablePtc` and `EnableShaderCache` are respected in headless runs.
- **Wayland 1 Hz VSync throttling on OpenGL**: `OpenGLWindow` hardcoded `SDL_GL_SetSwapInterval(1)`, which caused GNOME Wayland / Mutter to throttle swap buffers to 1 Hz (`~999.7 ms/frame`) during unattended display blanking. The benchmark harness (`RYURUST_BENCH_SECONDS` / `RYURUST_BENCH_FRAMES`) now calls `SDL_GL_SetSwapInterval(0)` (normal interactive execution is unchanged).
- **Per-title stability notes (verified across headless runs)**: Under headless OpenGL, *SLDENODY* segfaulted during OpenGL initialization in both `RYURUST_MODE=off` and `RYURUST_MODE=optimal`, and *Another Eden Begins* hit `GpuSyncpointTimeout` / `JitCacheExhaustion` (~5.7–5.9 FPS). Under Vulkan (`TextureStorage.cs` fix applied), *Super Mario Party*, *Super Mario Bros Jambore*, and *Zelda: Tears of the Kingdom* completed Warm (25 s Switch VSync & 15 s Unbounded) and Cold runs with zero crashes, zero teardown segfaults, and zero native fallbacks (`fallbacks=0`).
- **TOTK large multi-layer ASTC decode & texture-recompression mitigation (`v0.2.0-rc.2` -> `v0.2.0-rc.3`)**: TOTK's `1024x1024x1 blk=8x8 lvl=11 lay=121` texture (`676.8 MiB` decoded RGBA8) still runs on native ASTC decode (`829.66 ms`) when `--enable-texture-recompression` is disabled, while enabling `--enable-texture-recompression` now uses Stage 4 fused `ryu_astc_transcode_bc7` without allocating intermediate full-image RGBA8 LOH buffers (`-10.81%` MAX_RSS / `-683 MiB` and `-75.41%` p99 frame time vs `v0.2.0-rc.2+Stage3`).
- **.NET 10 compression codecs excluded (Stage 2 L1 rejection)**: Pure-Rust Brotli decompression (`0.03x–0.04x` vs `libbrotlidec`) and `libdeflater` level-1 compression (`0.57x` vs `zlib-ng`) are slower than `.NET 10`'s native compression libraries; only `ryu-storage-fs` Deflate block decompression (`ryu_storage_deflate_decompress_block`) stays active.
- **Wave 2 multi-surface & NSO loader upgrades (`v0.2.0-rc.3`)**: `ryu-texture-bcn` now supports full multi-mip/multi-layer/3D parallel surface decode (`ryu_bcn_decode_surface`, exact parity including signed and cropped `BC6H`), `ryu-tegra-swizzle` batches multi-mip/layer/`gobX` block-linear conversions (`ryu_swizzle_surface_bl_to_linear` / `_linear_to_bl`), and `ryu-storage-fs` accelerates NSO0 boot loading (`ryu_storage_nso_load` with hardware SHA-NI + Rayon + zero-LOH `.rodata` info scan).

### Code-quality debt

- Inside `pub unsafe extern "C" fn` bodies (edition 2021) unsafe operations
  aren't in their own blocks, so they're covered by the function's
  `# Safety` doc rather than a per-operation `// SAFETY:` comment. Moving to
  edition 2024 (`unsafe_op_in_unsafe_fn`) would make that explicit.
- The wrappers log once whether their library loaded (see "Fixed in v0.1.2"),
  but not how often the native path is taken afterwards: several call sites
  fall back to C# per call (for example on small inputs).

## Gameplay testing

All sessions so far ran on one machine: Fedora 44, Intel Core Ultra 7 256V
with integrated Arc graphics (Mesa 26.2.5, Vulkan), firmware 22.5.0.

### v0.1.1 (2026-11-13)

The package was installed from `ghcr.io/bang-raf/ryurust:0.1.1`. Both games
were played in one emulator session (9.5 minutes).

| Game | Session length | Result |
| :--- | :--- | :--- |
| NARUTO X BORUTO Ultimate Ninja STORM CONNECTIONS v1.7.0 | 6 min | No crash, clean stop |
| The Legend of Zelda: Tears of the Kingdom v1.4.3 | 3 min | No crash, clean stop |

What the log showed:

- The only error lines are the same `SurfaceFlinger DequeueBuffer` pair as in
  v0.1.0, once per game at the moment it is stopped. Nothing is logged as an
  error while a game runs.
- Warnings: `GPU processing thread is too slow` 6 times (the NARUTO shader
  cache started empty), JIT cache growth twice in TOTK, and the
  `TerminationRequested` lines of guest threads exiting at stop. The same
  kinds of warning appear in the v0.1.0 log, and no new kind.
- NARUTO logs `ServiceAcc CheckAvailability` and `GetAccountId` stubs about
  30 times a second (about 20,000 lines in 6 minutes). This is upstream
  Ryubing's stub for the online account service, which Ryurust doesn't touch.

Limits: this build doesn't log which wrappers loaded their library. Found
afterwards: the native RomFS index was built but nothing queried it, and no
RomFS mods were installed, so these sessions don't test it (see "Correctness
gaps"). No frame-rate
measurements were taken.

### v0.1.0 (2026-11-11)

The package was installed from `ghcr.io/bang-raf/ryurust:0.1.0`.

| Game | Session length | Result |
| :--- | :--- | :--- |
| The Legend of Zelda: Tears of the Kingdom v1.4.3 | 4.5 min | No crash, clean stop |
| The Legend of Zelda: Tears of the Kingdom v1.4.3 | 22 min | No crash, clean stop |
| Super Mario Odyssey v1.4.1 | 8 min | No crash, clean stop |

What the logs showed:

- The only error lines are
  `SurfaceFlinger DequeueBuffer: No available buffer slots` followed by
  `OnTransact: ... DequeueBuffer: Busy`, once per session at the moment the
  game is stopped. A Ryubing build without Ryurust logs the same pair at
  shutdown on the same machine, so this is not caused by the Ryurust
  SurfaceFlinger queue.
- `ServiceNv Wait: GPU processing thread is too slow` appeared 18 times
  across the three sessions, all with a cold shader cache.

Limits of this test:

- One machine, two games, 35 minutes in total. No frame-rate or frame-time
  measurements were taken, and there is no comparison against a build without
  Ryurust.
- The C# wrappers don't log whether a native library was loaded, so the logs
  don't prove that the wired subsystems ran the Rust code rather than the
  C# fallback. The libraries were present in `lib/`, one of the paths the
  wrappers probe.
- Found afterwards: in this build the native RomFS index could never be
  created (see "Fixed in v0.1.1"), so RomFS lookups in these sessions all
  used the C# path.

## Since v0.1.2 (unreleased)

From measuring every native call site against the C# it replaced (details and
numbers in [PERFORMANCE_RESEARCH.md](PERFORMANCE_RESEARCH.md)):

- **ASTC decoding now uses `ryu-texture-astc`** (new `NativeTextureAstc`
  wrapper, called from `AstcDecoder.TryDecodeToRgba8P`). That is the path
  Ryubing takes when the GPU can't sample ASTC. Output is byte-identical to the
  C# decoder, including invalid blocks, mip levels, array layers and 3D
  textures, and is 1.6-2.1x faster. Short or malformed input falls back to
  the C# decoder.
- **Native calls that were slower than C# are removed.** One call into a
  Rust library costs about 7-8 ns before doing any work. These sites did 1-4
  ns of work, or their result was ignored:
  - `PipelineUid` hash and equality (Maxwell state): 5.7-6.2x slower.
  - `TextureCompatibility` checks: 5.7x slower, plus two more native calls per
    check to pack the keys.
  - `PhysicalMemory` buffer equality: 3-6x slower below 4 KiB, never faster.
  - `LinearScanAllocator.GetHighestValueIndex`: the C# loop stops at the first
    free register.
  - Audio `MixCommand` and `MixRampCommand`: the ramp was 3.3x slower at real
    frame sizes (160-240 samples).
  - `DescriptorSetUpdater`: result unused.
  - `KPriorityQueue`: state kept twice. Its thread dictionary never dropped
    entries, so it kept every thread object alive.
  - `StateUpdateTracker`: register map filled, but never read.
- **JIT bitmaps** call the native bitset helpers only from 32 words up, where
  they are faster.
- **Still native (7 wrappers):**
  - `ryu-texture-astc`: ASTC decoding in `AstcDecoder.TryDecodeToRgba8P` (1.6–2.1x faster, byte-identical).
  - `ryu-tegra-swizzle`: `LayoutConverter` block-linear <-> linear conversion (new `NativeTegraSwizzle` wrapper; sequential for slices ≥ 4 KiB, parallel for ≥ 512 KiB; ~3.0–3.7x faster at 1024×1024 and 1920×1080 RGBA8). Excludes `bpp == 12`, where upstream `BlockLinearLayout` uses `x << TrailingZeroCount(12)` (`<< 2`) and bitmask `AlignUp(width, 5)` rather than true `12`-byte alignment; `ryu-tegra-swizzle`'s `align_up` also now handles non-power-of-two alignments cleanly for its own callers.
  - `ryu-pixel-converter`: `PixelConverter` 16→32 bpp transcoding (`R5G6B5`, `R5G5B5`, `A1B5G5R5`, `R4G4B4A4`) gated at ≥ 4 KiB (new `NativePixelConverter` wrapper; ~4.0–4.8x faster than C#, byte-identical). `ConvertR4G4ToR4G4B4A4` stays in C# (SSE4.1 already at parity). Fixed `ryu-pixel-converter` rejecting tight `height * out_stride` buffers on odd widths (`dst.len() < src.len() * 2` when `out_stride < 2 * in_stride`).
  - `ryu-buffer-diff`: `ConstantBufferUpdater`, now gated to `data.Length >= 4096` (avoids 4–8x slowdown on 64–256 B unchanged UBOs while keeping the ~1.5–1.8x CPU win and partial `BufferCache.ForceDirty` invalidation on large UBOs).
  - `ryu-motion-fusion`: `MotionInput`, upgraded from `Marshal.GetDelegateForFunctionPointer` to `delegate* unmanaged[Cdecl]` (~3.6x faster than C#, up from ~1.9x).
  - `ryu-jit-regalloc`: large JIT bitmaps (≥ 32 words).
  - `ryu-romfs-indexer`: RomFS mod path lookup in `ModLoader.ApplyRomFsMods`.
- **Unwired after measurement:** `ryu-surfaceflinger-queue` was removed from `BufferQueueCore`/`BufferQueueProducer`/`BufferQueueConsumer` after head-to-head testing showed 5 P/Invoke sync calls + the remaining C# count loop made it **5.0–8.1x slower** than upstream's single-pass C# loop (136–148 ns vs 18.4 ns at `maxBufferCount = 3`).
- **`ryu-texture-bcn` (not yet wired):** 1.3–2.8x faster on `BC1`/`BC2`/`BC3`/`BC6Hu`/`BC7` at 1080p, but head-to-head byte-identity checks found mismatches vs `BCnDecoder` on non-multiple-of-4 dimensions (`13x17` for `BC4`/`BC5`/`BC6H`) and signed `BC6Hs` (`256x256`). Also exports 2D-only `(w, h)` rather than multi-mip/layer/3D `(depth, levels, layers)`. Keep unwired until fixed.

## Fixed in v0.1.2

- New Windows x64 package (`ryurust-<version>-ryubing-<version>-win_x64.zip`),
  built and checked by CI; the Rust test suite now also runs on Windows. On
  GitHub's runners the app can only be started as Administrator, which
  Ryubing refuses, so the Windows build has not yet run the emulator itself.
- Each C# wrapper logs one line the first time it is used (at `Application`
  level): `Ryurust: using native <library> <version> from <path>`, or
  `<library> not found, using the C# implementation` (Info), or
  `<library> found at <path> but not usable (<reason>)` (Warning, with the
  exception message or the missing exports). A wrapper that a game never
  touches logs nothing.
- The native RomFS index is now used where Ryubing actually looks up RomFS
  paths: `ModLoader.ApplyRomFsMods`, when building a modded RomFS. Each
  base-game file found by the index is added as a slice of the base image;
  paths it can't resolve still go through LibHac. On a LibHac-built image
  (314 files) every file is found, file contents match LibHac's, and the
  rebuilt RomFS is byte-identical. The mod loader logs
  `Ryurust: native RomFS index located N of M base file(s)`, or a warning
  with the reason the index wasn't built.
- The per-process index that v0.1.1 built at game load (and never queried)
  is removed, so loading a game no longer copies the RomFS tables.

Fixed, with regression tests:

| Crate | Fix |
| :--- | :--- |
| `ryu-video-nvdec` | Plane and block sizes (`stride * n`, `height * y_stride`) are checked for overflow and for the `isize::MAX` slice limit; an overflowing size returns `-2` (invalid argument) instead of building a too-short slice and panicking. `ryu_nvdec_decode_vp9_frame` also rejects a stride narrower than the frame, which made rows overlap and could index past the plane. |
| `ryu-memory-pagetable` | `unmap_range` skips subtrees with nothing mapped, so its cost follows what is mapped rather than `size`: `unmap_range(0, u64::MAX)` used to loop over 2^52 pages and now returns at once. Both range functions are clipped to the 48-bit address space; a range running past the top used to wrap round and map or unmap low pages. `map_range` still writes one entry per page. |
| `ryu-texture-astc` | Illegal blocks are written as zeros, as the C# decoder leaves them, instead of opaque magenta. `ASTC_ERROR_COLOR` is now `0`. The golden tests now require every output byte to match C#. |
| `ryu-jit-regalloc` | A fixed interval whose `fixed_reg` is outside `0..32` (the register masks are 32 bits) used to be given that number unchecked. It is now rejected like an overlap: `run_pass` returns `RUN_PASS_FIXED_CONFLICT` and the conflict names that interval twice (`first_id == second_id`). `NativeJitRegAlloc.cs` gains `GetFixedConflict`, the binding for `ryu_regalloc_get_fixed_conflict`. |
| integration | `Parcel` no longer calls `NativeSurfaceFlingerQueue.ParseHeader`, whose result was discarded. The SurfaceFlinger queue is still used: dequeue picks its free slot through `FindFreeSlot`. |

## Fixed in v0.1.1

Found while closing the issues listed as open in v0.1.0. All fixes come with
regression tests. No exported function was removed or changed its signature
(checked against the symbols in the v0.1.0 libraries: all 252 still present,
21 added).

### Crashes and undefined behavior

| Crate | Fix |
| :--- | :--- |
| `ryu-tegra-swizzle` | All four `convert_*` functions wrote past the end of the destination for 3-, 6- and 12-byte pixels (the row-tail loop restarted from a rounded-down pixel index). The tail is now copied as one block; output for 1/2/4/8/16-byte pixels is unchanged. |
| `ryu-gal-queue` | `ryu_spsc_create`: `capacity * element_size` could overflow and allocate a buffer smaller than the slots it hands out; now returns null. `ryu_span_pool_get`: `offset + size` could wrap past the bounds check; now uses `checked_add`. |
| `ryu-jit-regalloc` | `ryu_regalloc_bitset_or` / `_and_not` created overlapping `&mut` and `&` slices when C# passes the same buffer as `dst` and `src`. That case is now handled explicitly (same results). |
| `ryu-audio-dsp` | `ryu_dsp_process_command_batch` used `saturating_mul` for `buffer_count * sample_count`, so an overflow built a `usize::MAX`-length slice. Now returns `DSP_STATUS_INVALID_ARGUMENT`. |
| `ryu-texture-astc` | Panicked on 3D textures whose height isn't a multiple of the block height (integer underflow), on block sizes above 12x12, and on a too-short output buffer. The first now writes nothing for those blocks, like C#; the others return failure. |
| `ryu-romfs-indexer` | A corrupted image with a cyclic hash chain looped forever. Chain walks are now bounded by the table size. |
| `ryu-surfaceflinger-queue` | `ryu_sf_parcel_write_header` overflowed `u32` for huge sizes (panic in debug, wrong size in release). Now returns `0`. |
| `ryu-memory-pagetable` | `map_range` / `unmap_range` overflowed computing the page count for `size` near `u64::MAX`. |
| `ryu-vulkan-descriptors`, `ryu-texture-bcn`, `ryu-pixel-converter` (tests) | Tests reinterpreted a `Vec<u8>` as a slice of 8-byte-aligned structs, or passed one buffer as both source and destination. Fixed. |

### Incorrect results

| Crate | Fix |
| :--- | :--- |
| `ryu-romfs-indexer` | Rejected every image built by LibHac: it assumed the tables come before the file data, but LibHac (and real games) put them after. Found by a new test against an image built with LibHac's `RomFsBuilder` (synthetic content, `tests/fixtures/`). The C# side in Ryubing only passed the bytes before the data, so in v0.1.0 the native RomFS index was never used and lookups always fell back to C#. Both sides are fixed; the C# change is in `integration/ryubing/ryurust-integration.patch`. |
| `ryu-texture-astc` | Checked byte for byte against the C# `AstcDecoder` with new golden fixtures (`tests/golden/`, plus a 280,000-block run). That found: dual-plane blocks applied the second weight plane to the wrong channel; blocks whose weights use more bits than are left were rejected (C# decodes their colours as zero); two edge cases in the colour-precision search. All fixed. |
| `ryu-texture-astc` | `decode_astc_to_rgba8` returned success when some blocks were invalid. It now returns failure, like C# `TryDecodeToRgba8` (FFI: `1`). |
| `ryu-jit-regalloc` | Two overlapping fixed intervals demanding the same register both got it. This is now detected before allocation: `run_pass` returns `usize::MAX`, nothing is allocated, and `ryu_regalloc_get_fixed_conflict` reports the pair. Spilling now picks the non-fixed interval that ends furthest away instead of always the current one. |
| `ryu-ipc-parser` | `serialize_tipc` silently dropped pointer (X) buffers. TIPC has none (C# asserts there are none), so such a message is now rejected. |

### Performance

| Crate | Fix |
| :--- | :--- |
| `ryu-interval-tree` | Was a sorted `Vec` with linear queries and O(n) insert/remove. Now an AVL interval tree in an index arena: O(log n) insert/remove, O(log n + k) typical queries. Checked against a naive model over 50,000 random operations. See [BENCHMARKS.md](BENCHMARKS.md). |
| `ryu-jit-regalloc` | Sorting unsorted input no longer allocates. |

### FFI and code quality

- Every crate exports `ryu_<crate>_version()`. The older names
  `ryu_ipc_version`, `ryu_scheduler_version`, `ryu_surfaceflinger_version`
  and `ryu_nvdec_get_version` stay as aliases.
- Every pointer-taking export is `unsafe extern "C"`, has a `# Safety` doc,
  and is tested with null pointers. (All of them already null-checked; the
  tests now pin that.)
- `unsafe` blocks have `// SAFETY:` comments.
- The 26 clippy lints allowed workspace-wide are gone. Two intentional
  exceptions are allowed locally with a reason: `excessive_precision` in the
  resampler's coefficient table, and `too_many_arguments` on functions whose
  arguments mirror a C# or C ABI signature.

### Behavior changes visible to C#

- `ryu_astc_decode_to_rgba8[_parallel]`: returns `1` (was `0`) when any block
  is invalid. Not called from Ryubing yet.
- `ryu_regalloc_run_pass`: returns `usize::MAX` (`-1` after the wrapper's
  `int` cast) on a fixed-register conflict, and spill choices differ. The
  wrapped `RunPass` has no callers in Ryubing.
- `ryu_ipc_serialize_tipc`: returns `-2` for a message with pointer buffers.
- `ryu_romfs_create`: needs the header and all four tables. Passing only the
  bytes before `data_offset` no longer works for LibHac-layout images (it never
  did in practice; see above).
- `ryu_interval_tree_find_overlaps`: entries with the same start come out
  ordered by end, then value (was unspecified).

## Fixed before v0.1.0

All fixes come with regression tests. No exported `extern "C"` signature
changed (checked: 253 signatures identical before and after).

### Crashes and undefined behavior

| Crate | Fix |
| :--- | :--- |
| `ryu-texture-astc` | Malformed blocks could panic (out-of-bounds write in `decode_color_values`, plus a shift overflow in `select_partition` and an integer underflow in `read_bits`). Invalid blocks now decode to the ASTC error colour (`0xFFFF00FF`, magenta). Tested with 100,000 random blocks each for 4×4 and 8×8, and a one-off 4.2 M-block fuzz across all 14 block sizes. `select_partition` and `hash52` were also re-ported from C# (they decoded partitioned blocks incorrectly). |
| `ryu-gal-queue` | Writes through `&self` without `UnsafeCell` (undefined behavior). Storage is now `Box<[UnsafeCell<u8>]>`. |
| `ryu-audio-dsp` | In-place commands created aliasing `&` / `&mut` slices. In-place commands now run on a single `&mut` slice; the batch processor has no `unsafe`, and the FFI handles `input == output`. |
| `ryu-pixel-converter`, `ryu-texture-bcn` | Unaligned `&[u8]` → `&[u16/u32/u64]` casts. Replaced with little-endian byte reads/writes; tested with deliberately misaligned buffers. |
| `ryu-video-vic` | The parallel blend path wrote through raw pointers without length checks. `blend_surface` now validates buffer sizes (with overflow checks) and the parallel path uses safe `par_chunks_mut`. |
| `ryu-jit-regalloc` | `BumpArena::alloc_slice` returned `&'static mut` (dangling after `reset`); allocation wasn't null-checked. Slices now borrow the arena, `reset` takes `&mut self`, allocation failure calls `handle_alloc_error`. |
| `ryu-surfaceflinger-queue` | On a full ring the producer advanced the consumer's `tail` (data race) and leaked the dropped slot. A full ring is now rejected without touching consumer state; `queue_buffer` / `release_buffer` / `cancel_buffer` reject invalid state transitions. Two-thread stress test (200k frames) checks no slot leaks. |
| `ryu-tegra-mme` | Infinite-loop macros never terminated. Execution now stops after 2²⁴ instructions (`MME_MAX_STEPS`); `last_run_hit_step_limit()` reports it. |

### Incorrect results

| Crate | Fix |
| :--- | :--- |
| `ryu-jit-regalloc` | `run_pass` gave the same register to simultaneously live intervals when fixed intervals were present. Now looks ahead at fixed intervals per register and spills instead. Randomized test (16 seeds, 512 and 2048 intervals, ~3% fixed) asserts zero conflicts; the old code produced 67 on the first case. |
| `ryu-vulkan-descriptors` | Dirty bindings beyond the output capacity were cleared and lost. Unemitted bindings now stay dirty; callers drain by calling again. |
| `ryu-kernel-sync` | `wake_waiters` removed more waiters than it could report. It now removes at most `out_woken.len()`; the rest stay queued. |
| `ryu-ipc-parser` | Serializers wrote send/receive/exchange descriptor counts without the descriptors. They now write them (same layout as the parser and C# `IpcBuffDesc`) and reject counts above 15. TIPC raw data is padded to the advertised word count. |
| `ryu-romfs-indexer` | Hash seed was `12345678`; LibHac (`RomFsEntries.GetRomHashCode`) uses `123456789`. Fixed and cited in the code. Lookups on real RomFS images would have failed. |
| `ryu-audio-mixer` | Rounding didn't match C#. It now reproduces `MixCommand` exactly: `ceil` on full SIMD-width chunks (8 with AVX, 4 with SSE4.1/NEON), round-half-to-even on the tail and in `MixRamp`. Tests compare bit-for-bit with a port of the C# code. |
| `ryu-video-nvdec` | `idct32` used `step2[1] + step2[13]` where libvpx uses `step2[2]`; fixed (caught by a new float-reference test). The zero-row test truncated with `as i16`. `decode_frame` used one DC value for both U and V. |
| `ryu-host1x-syncpoint` | Untracked increments used id 0, colliding with handle 0 after wrap; they now use a reserved sentinel the handle counter skips. |
| `ryu-gal-queue` | `GalSpanPool::try_insert` wrapped an exactly fitting payload to offset 0. Fixed. (The C# `CircularSpanPool` has the same off-by-one; this crate now deliberately differs.) |
| `ryu-shader-cache` | `parse_toc_entries` didn't validate the header (now checks magic `TOCS`/`TOCH` and version); truncated LZ4 literals were reported as `OutputBufferTooSmall` instead of `CorruptedInput`. |
| `ryu-pixel-converter` | `convert_bgra8_to_rgba8` silently ignored trailing bytes; it now returns an error (FFI: `-3`). |

### Performance

| Crate | Fix |
| :--- | :--- |
| `ryu-host1x-syncpoint` | `signal_done` was O(n) per call (O(n²) per frame in reverse order); now O(1) via a handle index. |
| `ryu-romfs-indexer` | `find_file` re-parsed the header on every lookup; table layout is now validated once and cached. |
| `ryu-storage-fs` | zstd context is reused per thread instead of created per call; PFS0 lookup parses the header once instead of twice per entry. |
| `ryu-shader-cache` | CRC32 is slicing-by-8 instead of byte-at-a-time; LZ4 match copies use `copy_within`/`fill` instead of byte loops. Both checked against the old implementations on random input. |
| `ryu-audio-mixer` | CPU feature detection cached once instead of per call. |

### Behavior changes visible to C#

- `ryu_audio_mix` / `ryu_audio_mix_ramp`: output now matches the managed C#
  fallback bit for bit (previously differed in rounding on some samples).
- `ryu_sf_queue_queue_buffer`, `_release_buffer`, `_cancel_buffer`: return `0`
  (failure) for invalid state transitions or a full ring.
- `ryu_vulkan_*` redundancy filters: may leave bindings dirty when the output
  buffer is full; call again to drain.
- `ryu_shader_cache_parse_entries`: returns `-2` (bad magic) / `-3` (bad
  version) instead of parsing anything.
- `ryu_romfs_*`: hashes differ (now correct), so lookups built against the old
  hash won't match.

### Documentation corrections

- `ryu-audio-fx` described Delay and Reverb effects that don't exist; docs now
  say biquad filters only.
- Biquad feedback coefficients (`a1`, `a2`) must be stored negated; now
  documented in `ryu-audio-dsp`.
- `ryu-maxwell-state::scan_changes` accumulates into the dirty mask; now
  documented (call `clear_dirty`).
- Crate descriptions no longer claim SIMD or features that aren't
  implemented.
