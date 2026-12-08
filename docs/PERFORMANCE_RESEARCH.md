# Performance research (2026-11-14)

What actually limits speed and loading time in the Ryurust build of Ryubing
1.3.352, measured on the one test machine (Intel Core Ultra 7 256V, 4 P-cores +
4 E-cores, Fedora 44, .NET 10). Each finding says how it was measured and what
is still unverified. Nothing here has been confirmed with in-game frame times
yet; that is the main gap (see "What is not measured").

## Status

Done after this research (unreleased, see KNOWN_ISSUES.md "Since v0.1.2"):
- ASTC decoding is wired (`1.6-2.1x` faster, byte-identical).
- The slower and unused native calls from sections 3 and 4 are removed; the JIT
  bitmap threshold is 32 words; the audio mixer was removed (3.3x slower on ramps).
- **2026-12-04 follow-up measurements** (head-to-head .NET 10.0.14 harness against
  Ryubing's actual C# code, two back-to-back runs):
  - `ryu-surfaceflinger-queue` measured **5.0–8.1x slower** than C# and was unwired.
  - `ryu-buffer-diff` was gated to `data.Length >= 4096` (avoids 4–8x slowdown on
    64–256 B unchanged UBOs).
  - `ryu-motion-fusion` measured **1.9x faster** with delegates and **3.6–3.7x
    faster** with `delegate* unmanaged[Cdecl]`, and was switched to unmanaged
    function pointers.
  - `ryu-tegra-swizzle` measured **3.0–3.7x faster** (parallel) on 1024×1024 and
    1920×1080 RGBA8 and was wired (`≥ 4 KiB` seq, `≥ 512 KiB` par, excluding `bpp=12`).
  - `ryu-pixel-converter` measured **4.0–4.8x faster** on 16→32 bpp conversions
    and was wired for inputs `≥ 4 KiB` (leaving `R4G4` in C# SSE4.1).
  - `ryu-texture-bcn` measured **1.3–2.8x faster** (`BC1`/`BC2`/`BC3`/`BC6Hu`/`BC7`),
    but stays unwired due to byte mismatches on `13x17` (`BC4`/`BC5`/`BC6H`) and
    signed `BC6Hs`.
- Still to do: see **Sections 7–10** below for the full **32-crate `.NET 10` parity/microbenchmark**, **2026-12-04 OpenGL real-game A/B + ablation audit**, and the post-`v0.2.0-rc.1` **Vulkan ANV fix, GameMode P-core vs all-core A/B (Warm + Cold), Headless PTC/ShaderCache fix, PTC flat-slab & shader-cache overlap, and `ryu-texture-astc` / LOH optimizations**.

## Summary

| # | Finding | Evidence | Action |
| :- | :--- | :--- | :--- |
| 1 | The emulator runs on 4 of 8 cores | Log: "4 logical", PTC "Thread count: 4" | Disable GameMode core pinning and compare |
| 2 | The Rust ASTC decoder is 1.6–2.0x faster than C#, output identical, and not used | Benchmark below | Wire it into `Texture.cs` |
| 3 | Most wired native calls are slower than the C# they replace | Benchmark below | Remove them or raise their size thresholds |
| 4 | Three wired subsystems only mirror state or are never called | Code reading | Remove |
| 5 | Boot time is dominated by JIT re-translation, not by the caches | Session logs | Follows from 1; shrinks as the cache matures |

## 1. GameMode pins the emulator to the P-cores

Upstream's `Ryujinx.sh` starts the emulator through `gamemoderun` when it is
installed. GameMode 1.8 enables core pinning by default and, on Intel CPUs
with P- and E-cores, pins the process to the P-cores
(`/usr/share/gamemode/gamemode.ini`, `[cpu]` section). On this machine that is
CPUs 0–3 of 8.

Seen in every session log: `CPU: Intel(R) Core(TM) Ultra 7 256V ; 4 logical`
and `Ptc MakeAndSaveTranslations: ... Thread count: 4`. With 8 cores visible
the PTC formula (`Ptc.cs:857`) gives 7 threads. The shader-compile thread
count (`ParallelDiskCacheLoader.cs:223`) and parallel ASTC decoding also
follow the visible core count.

The emulator runs several busy threads at once (three or four guest cores, the
GPU thread, the Vulkan backend thread, audio, JIT), so four cores is tight;
the logs also show `GPU processing thread is too slow`. Whether all eight
cores are faster in a game has to be measured: pinning exists because P-cores
are faster per thread.

To test, create `~/.config/gamemode.ini` with:

```ini
[cpu]
pin_cores=no
```

or run `./Ryujinx` directly instead of `./Ryujinx.sh`. The log's CPU line
should then say `8 logical`.

## 2. ASTC decoding: Rust is faster and is not wired

When the GPU has no native ASTC support (most desktop GPUs), Ryubing decodes
ASTC textures on the CPU (`Texture.cs:795`, `AstcDecoder.TryDecodeToRgba8P`).
That work happens while textures stream in, so it is a plausible source of
stutter. Whether this machine's GPU needs it was not confirmed (`vulkaninfo`
is not installed).

2048x2048 texture of valid, non-void-extent blocks, best of 5, all 8 cores:

| Block size | C# sequential | Rust sequential | C# parallel | Rust parallel | Output |
| :--- | ---: | ---: | ---: | ---: | :--- |
| 4x4 | 233.1 ms | 137.2 ms (1.70x) | 48.3 ms | 29.4 ms (1.64x) | identical |
| 6x6 | 167.8 ms | 94.0 ms (1.79x) | 35.1 ms | 17.3 ms (2.03x) | identical |
| 8x8 | 138.0 ms | 78.4 ms (1.76x) | 25.6 ms | 15.0 ms (1.71x) | identical |

`ryu-texture-astc` has no C# wrapper. This is the one place found so far where
a crate does a large amount of work per call and beats the C# code.

## 3. Small native calls cost more than they save

A call from C# into a Rust library through the current wrappers
(`Marshal.GetDelegateForFunctionPointer` delegates) costs about 7–8 ns before
any work is done. Most wired call sites do 1–4 ns of work.

Per call, best of 7 runs. The C# column is the original code where it is a
one-liner (`SequenceEqual`) and an equivalent loop otherwise:

| Call site | Data | C# | Rust via P/Invoke | Rust / C# |
| :--- | :--- | ---: | ---: | ---: |
| JIT `BitMap.Set` | 4 words | 2.4 ns | 8.1 ns | 3.4x slower |
| | 8 words | 4.3 ns | 8.2 ns | 1.9x slower |
| | 32 words | 16.3 ns | 10.0 ns | 1.6x faster |
| `PipelineUid` equality | 72 B | 1.6 ns | 9.9 ns | 6.2x slower |
| `PipelineUid` hash | 72 B | 3.6 ns | 20.6 ns | 5.7x slower |
| Buffer equality (`PhysicalMemory`) | 32 B | 1.2 ns | 7.7 ns | 6.4x slower |
| | 256 B | 3.0 ns | 9.9 ns | 3.3x slower |
| | 4 KiB | 42.7 ns | 56.6 ns | 1.3x slower |
| | 64 KiB | 1261 ns | 1275 ns | same |
| Texture sampler match | 6 fields | 1.2 ns | 6.9 ns | 5.7x slower |
| Audio mix | 240 samples | 18.5 ns | 23.9 ns | 1.3x slower |
| | 480 samples | 40.2 ns | 31.8 ns | 1.3x faster |

.NET already vectorises `SequenceEqual`, so the Rust AVX2 compare has nothing
to win even on large buffers. The native path only pays off for the JIT bitmap
from about 32 words and for audio from about 480 samples; the current
thresholds are 4 words and none.

These are nanoseconds, but several of these sites run per draw call or per
pipeline lookup. The net effect in a game is unmeasured; the direction is
that the Ryurust build is slower than upstream in these paths.

## 4. Wired subsystems that do no useful work

- **Vulkan descriptors** (`DescriptorSetUpdater.cs`): `UpdateBuffer` is called
  for every uniform and storage buffer binding, but its result is ignored and
  the C# code carries on as before. Pure overhead per binding.
- **Kernel scheduler** (`KPriorityQueue.cs`): every schedule, unschedule and
  reschedule updates both the C# lists and the Rust state, and queries go
  through the Rust state plus a dictionary lookup. The dictionary
  (`_threadsByUid`) never removes entries, so it keeps every thread object
  alive for the life of the queue.
- **Maxwell state tracker** (`StateUpdateTracker.cs`): the tracker is created
  and its register map is filled, but `ScanChanges`, the only method that uses
  it, has no caller. Only the `PipelineUid` hash and equality calls from that
  crate run, and those are slower (section 3). The docs list "Maxwell
  dirty-state scanning" as used; it is not.

Two wired sites may be real wins and need measuring before any change:
`ConstantBufferUpdater` (finds the changed byte range of a uniform buffer and
writes and invalidates only that range, where upstream rewrites the whole
buffer) and the SurfaceFlinger free-slot search.

## 5. Where boot time goes

From the session logs (Zelda: Tears of the Kingdom v1.4.3, time from load to
the first display layer):

| Phase | v0.1.1 session | Source line |
| :--- | ---: | :--- |
| Load PTC file (236 MB, 64,508 functions) | 1.2 s | `Ptc Load: Loaded Translation Cache` |
| Load 1,150 cached shaders | 0.8 s | `Gpu LoadShaders` |
| JIT-translate 46,873 functions not yet in the cache, 4 threads | 12.6 s | `Ptc MakeAndSaveTranslations` |
| Total to first layer | 18.4 s | `SurfaceFlinger CreateLayerFromId` |

The caches load fast. Two thirds of the boot is the JIT translating functions
that earlier sessions profiled but that were not yet in the cache (16.5 s for
72,574 functions in the v0.1.0 session). That cost is CPU-bound and runs on
as many threads as the emulator can see, so finding 1 applies directly. It
also shrinks on its own as the same game is played more and the cache fills.

## What is not measured

- **In-game frame rate and frame times.** There is no comparison of this
  build against upstream Ryubing, or against this build with `lib/` removed.
  Deleting `lib/` makes every wrapper fall back to C#, which is the simplest
  A/B test.
- **Whether the GPU decodes ASTC natively** on the test machine.
- **Shader-compile stutter.** It happens in the Vulkan driver and none of the
  crates touch it.
- **Not yet examined:** the file-system read path (`ryu-storage-fs`: AES-CTR,
  LZ4, zstd) against LibHac/Ryubing I/O.
- The C# sides of the hash, sampler-match, bitmap and audio rows in section 3
  are equivalent loops written for the benchmark, not the exact upstream
  functions.

## 6. Head-to-head .NET 10 measurements (2026-12-04)

Measured in-process on `.NET 10.0.14` (X64) against Ryubing's actual
`Ryujinx.Graphics.Texture` / `MotionSensorFilter` / `BufferQueueProducer` C#
implementations (best of 7 runs per measurement, repeated twice back-to-back).

### Remaining wired call sites

| Call site | Case | C# | Rust (delegate) | Rust vs C# | Notes |
| :--- | :--- | ---: | ---: | :--- | :--- |
| `SurfaceFlinger` (`maxBufferCount = 3`) | Full frame sync + find | 18.3–18.4 ns | 136.0–148.3 ns | **7.4–8.1x slower** | Unwired |
| `SurfaceFlinger` (`maxBufferCount = 64`) | Full frame sync + find | 41.0–43.8 ns | 218.4–226.3 ns | **5.0–5.5x slower** | Unwired |
| `MotionInput` (`SetSamplePeriod`+`Update`+`GetQuaternion`) | 1000-step `max \|Δq\| = 1.192e-7` | 79.7–81.9 ns | 41.6–42.2 ns | **1.9–2.0x faster** | **21.9–22.2 ns (3.6–3.7x faster)** with `delegate* unmanaged[Cdecl]` |
| `BufferDiff` (64 B, unchanged) | `SequenceEqual` vs native | 1.4 ns | 10.3–11.3 ns | **7.4–8.2x slower** | Gated out (`< 4 KiB`) |
| `BufferDiff` (256 B, unchanged) | `SequenceEqual` vs native | 2.8–2.9 ns | 11.6–11.7 ns | **4.0–4.2x slower** | Gated out (`< 4 KiB`) |
| `BufferDiff` (4 KiB, unchanged) | `SequenceEqual` vs native | 44.1–45.2 ns | 51.9–55.4 ns | ~1.2x slower | Partial `ForceDirty` still saves GPU work on dirty UBOs |
| `BufferDiff` (64 KiB, 16B mid diff + write) | Full vs dirty-slice copy | 1.51–1.76 µs | 0.999–1.02 µs | **1.5–1.8x faster** | Plus GPU `ForceDirty` savings |

### Unwired texture crates

| Subsystem | Case | C# | Rust | Rust vs C# | Action |
| :--- | :--- | ---: | ---: | :--- | :--- |
| `ryu-tegra-swizzle` | `256x256` RGBA8 deswizzle (seq / par) | 10.7–10.9 µs | 5.8 µs / 16.5–17.9 µs | **1.8x faster** (seq) | Wired (`≥ 4 KiB` seq) |
| `ryu-tegra-swizzle` | `1024x1024` RGBA8 deswizzle (par) | 225.6–227.4 µs | 60.6–65.5 µs | **3.5–3.7x faster** | Wired (`≥ 512 KiB` par) |
| `ryu-tegra-swizzle` | `1024x1024` RGBA8 swizzle (par) | 492.8–495.1 µs | 150.6–151.5 µs | **3.3x faster** | Wired (`≥ 512 KiB` par) |
| `ryu-tegra-swizzle` | `1920x1080` RGBA8 deswizzle (par) | 497.6–500.0 µs | 135.4–146.5 µs | **3.4–3.7x faster** | Wired (`≥ 512 KiB` par) |
| `ryu-tegra-swizzle` | `1920x1080` RGBA8 swizzle (par) | 884.0–900.5 µs | 279.4–300.2 µs | **3.0–3.2x faster** | Wired (`≥ 512 KiB` par) |
| `ryu-pixel-converter` | `1920x1080` `R4G4 -> R4G4B4A4` | 145.6–148.9 µs | 143.1–146.1 µs | same | Left in C# (SSE4.1) |
| `ryu-pixel-converter` | `1920x1080` `R5G6B5 -> RGBA8` | 2.04–2.08 ms | 499.1–504.5 µs | **4.0–4.2x faster** | Wired (`≥ 4 KiB`) |
| `ryu-pixel-converter` | `1920x1080` `R5G5B5 -> RGBA8` | 2.04–2.05 ms | 444.8–450.7 µs | **4.5–4.6x faster** | Wired (`≥ 4 KiB`) |
| `ryu-pixel-converter` | `1920x1080` `A1B5G5R5 -> RGBA8` | 1.86–1.96 ms | 458.3–462.4 µs | **4.1–4.3x faster** | Wired (`≥ 4 KiB`) |
| `ryu-pixel-converter` | `1920x1080` `R4G4B4A4 -> RGBA8` | 1.72–1.83 ms | 404.4–412.8 µs | **4.2–4.4x faster** | Wired (`≥ 4 KiB`) |
| `ryu-texture-bcn` | `1920x1080` `BC1` / `BC2` / `BC3` | 3.36–4.83 ms | 1.44–2.24 ms | **1.9–2.8x faster** | Unwired (non-4x4 & `BC6Hs` bugs) |
| `ryu-texture-bcn` | `1920x1080` `BC6Hu` / `BC7` | 14.3 / 18.6 ms | 9.8–9.9 / 14.0–14.4 ms | **1.3–1.5x faster** | Unwired (non-4x4 & `BC6Hs` bugs) |

### Note on signed BC6H (`BC6Hs`) mismatch in `ryu-texture-bcn`

`BCnDecoder`'s `RgbaColor32` operator `>>` in Ryubing uses `Sse2.ShiftRightLogical`
when SSE2 is supported, whereas `ryu-texture-bcn` uses arithmetic `>>` on `i32`,
producing different bytes on negative signed endpoints. Non-multiple-of-4
dimensions (`13x17`) also diverge on `BC4`/`BC5`/`BC6H` because `ryu-texture-bcn`
picks an aligned stride when `dst` is tight or leaves edge padding differing from
`BCnDecoder` (`BC4` aligns output stride to 4 bytes, `BC5` to 2 pixels).

## Proposed order of work

1. Test GameMode pinning off (no code change).
2. Add a wrapper for `ryu-texture-astc` and use it in `Texture.cs`, with the
   C# decoder as fallback.
3. Remove the native calls from `PipelineUid`, `TextureCompatibility`,
   `PhysicalMemory`, `DescriptorSetUpdater`, `KPriorityQueue` and
   `StateUpdateTracker`; raise the JIT bitmap threshold to 32 words and the
   audio threshold to 480 samples.
4. Measure frame times for upstream, this build, and this build after 2 and 3.
5. Benchmark de-swizzling and BCn decoding against C# the same way as ASTC.

---

## 7. Full 32-crate `.NET 10` microbenchmark & parity audit (2026-12-04)

All 32 crates were wrapped under `RyurustRuntime` (`bindings/csharp/` + `ryubing-src`) and benchmarked head-to-head against Ryubing's C# implementations on `.NET 10.0.14` (`Ryurust/benches/csharp-bench/`, recorded in `Ryurust/build/bench-32.json`). Every safe crate (**31/31**) passed output parity (`parity: true`); `ryu-shader-transpiler` remains an incomplete SPIR-V prototype (`parity: false`, never live-wired).

| Crate | Case | Parity | C# | Rust | Speedup | Optimal Default |
| :--- | :--- | :---: | ---: | ---: | ---: | :--- |
| `ryu-texture-bcn` | BC1 256×256 | exact | 189.72 µs | 29.94 µs | **6.34x** | **ACTIVE** |
| | BC2 256×256 | exact | 169.54 µs | 26.51 µs | **6.40x** | **ACTIVE** |
| | BC3 256×256 | exact | 151.56 µs | 28.80 µs | **5.26x** | **ACTIVE** |
| | BC4 256×256 | exact | 89.28 µs | 45.49 µs | **1.96x** | **ACTIVE** |
| | BC5 256×256 | exact | 88.94 µs | 74.02 µs | **1.20x** | **ACTIVE** |
| | BC6H 256×256 | exact | 522.45 µs | 86.61 µs | **6.03x** | **ACTIVE** |
| | BC7 256×256 | exact | 572.90 µs | 104.86 µs | **5.46x** | **ACTIVE** |
| `ryu-texture-astc` | ASTC 8×8 256×256 | exact | 785.09 µs | 29.63 µs | **26.50x** | **ACTIVE** |
| `ryu-pixel-converter` | R5G6B5→RGBA8 1024×512 | exact | 495.14 µs | 126.78 µs | **3.91x** | **ACTIVE** |
| | BGRA8→RGBA8 2 MB | exact | 552.22 µs | 91.67 µs | **6.02x** | **ACTIVE** |
| `ryu-tegra-swizzle` | BL→Linear 512×512 RGBA8 | exact | 33.87 µs | 26.18 µs | **1.29x** | **ACTIVE** |
| `ryu-texture-matcher` | ViewFormatCompatible (225 pairs) | exact | 58.4 ns | 163.0 ns | 0.36x | **DISABLED (micro regression)** |
| `ryu-audio-mixer` | MixRamp 240 samples | exact | 143.4 ns | 561.7 ns | 0.26x | **DISABLED (micro regression)** |
| `ryu-audio-dsp` | VolumeRamp 240 samples | exact | 893.0 ns | 556.3 ns | **1.61x** | **ACTIVE** |
| | ClearBuffers 16×240 | exact | 737.0 ns | 88.3 ns | **8.34x** | **ACTIVE** |
| `ryu-audio-fx` | BiquadFilter 240 samples | exact | 8.97 µs | 8.87 µs | 1.01x | **DISABLED (parity-neutral)** |
| `ryu-audio-resampler` | Resample 240 samples | exact | 1.28 µs | 1.84 µs | 0.70x | **Gated (`>= 2048` samples)** |
| | ADPCM Decode 168 samples | exact | 910.7 ns | 407.0 ns | **2.24x** | **ACTIVE** |
| `ryu-gpu-gpfifo` | ParseChunkV2 128 words | exact | 988.6 ns | 155.6 ns | **6.35x** | **ACTIVE** |
| `ryu-tegra-mme` | MME Macro Execute | exact | 81.7 ns | 205.3 ns | 0.40x | **DISABLED (micro regression)** |
| `ryu-maxwell-state` | `PipelineUid.Equals` | exact | 596.7 ns | 38.7 ns | **15.41x** | **ACTIVE (`Equals` only)** |
| | `PipelineUid.GetHashCode` | exact | 75.9 ns | 76.6 ns | 0.99x | **Left in C#** |
| `ryu-vulkan-descriptors` | 32-binding dirty check | exact | 182.7 ns | 188.6 ns | 0.97x | **DISABLED (micro regression)** |
| `ryu-gal-queue` | CircularSpanPool 256 B | exact | 54.8 ns | 50.5 ns | 1.08x | **DISABLED (real-game ablation)** |
| `ryu-shader-cache` | Parse Guest TOC 512 | exact | 3.07 µs | 350.3 ns | **8.75x** | **ACTIVE** |
| `ryu-shader-transpiler` | SPIR-V stub (bench-only) | stub | — | 87.9 ns | — | **DISABLED (incomplete stub)** |
| `ryu-video-nvdec` | VP9 Idct16x16Add | exact | 1.29 µs | 560.3 ns | **2.30x** | **ACTIVE** |
| | VP9 Idct4x4Add | exact | 179.3 ns | 35.0 ns | **5.12x** | **ACTIVE** |
| `ryu-video-vic` | BlendSurface 640×480 | exact | 779.32 µs | 69.85 µs | **11.16x** | **ACTIVE** |
| `ryu-host1x-syncpoint` | SyncptIncr ×32 | exact | 2.49 µs | 9.75 µs | 0.26x | **DISABLED (micro regression)** |
| `ryu-interval-tree` | Query 500-node tree | exact | 210.2 ns | 143.3 ns | **1.47x** | **ACTIVE** |
| `ryu-memory-pagetable` | Read 256 VAs | exact | 1.57 µs | 1.36 µs | **1.15x** | **ACTIVE** |
| `ryu-memory-tracking` | ConcurrentBitmap `IsSetRange` | exact | 106.4 ns | 12.9 ns | **8.26x** | **ACTIVE** |
| `ryu-kernel-scheduler` | Schedule+First+Unschedule | exact | 17.9 ns | 10.8 ns | **1.65x** | **ACTIVE** |
| `ryu-kernel-sync` | Insert+Wake+Remove | exact | 48.2 ns | 62.7 ns | 0.77x | **DISABLED (micro regression)** |
| `ryu-ipc-parser` | Parse CMIF `IpcMessage` | exact | 854.8 ns | 188.6 ns | **4.53x** | **ACTIVE** |
| `ryu-surfaceflinger-queue` | Parcel 16× `ReadInt32` | exact | 1.08 µs | 230.0 ns | **4.68x** | **ACTIVE** |
| `ryu-common-hash` | XXH3 256 B / 64 KiB / 1 MiB | exact | 285 ns / 3.24 µs / 52.98 µs | 21.4 ns / 1.07 µs / 14.80 µs | **13.32x / 3.04x / 3.58x** | **ACTIVE** |
| `ryu-buffer-diff` | FindDirtyRange 64 KiB | exact | 19.86 µs | 1.04 µs | **19.09x** | **ACTIVE (`>= 4 KiB`)** |
| `ryu-jit-regalloc` | `BitMap.Set` 128 words | exact | 442.3 ns | 21.1 ns | **20.96x** | **ACTIVE (`>= 32` words)** |
| `ryu-motion-fusion` | IMU Filter Update | exact | 98.8 ns | 75.6 ns | **1.31x** | **ACTIVE** |
| `ryu-romfs-indexer` | RomFS Path Hash 44 B | exact | 128.4 ns | 16.1 ns | **7.99x** | **ACTIVE** |
| `ryu-storage-fs` | PFS0 Header Verify | exact | 7.9 ns | 5.4 ns | **1.46x** | **ACTIVE** |

## 8. Real-game headless OpenGL A/B & ablation audit (2026-12-04)

Note on historical context: at the time of Section 8 (`v0.2.0-rc.1`), headless Vulkan on this test host (Intel Core Ultra 7 256V, Mesa 26.2.7 ANV) hit `ErrorOutOfDeviceMemory` at `TextureStorage..ctor` identically under both `RYURUST_MODE=off` and `RYURUST_MODE=all` (fixed in Section 10 below). All Section 8 tests below ran under `--no-gui --use-main-config --graphics-backend OpenGl` (`SDL_GL_SetSwapInterval(0)` enabled when `RYURUST_BENCH_*` is set to avoid GNOME Wayland 1 Hz blanking throttle).

### Per-library ablation audit (*Super Mario Party*, 20 s benchmark window)

Comparing each single-library disable (`RYURUST_MODE=optimal RYURUST_DISABLE=<lib>`) against baseline `optimal` (before removing `ryu_gal_queue`: mean `avgFps: 58.01`, `p99: 18.68 ms`, `1% Low: 13.38 FPS`):

| Disabled library | Calls observed (SMP 20 s) | `timeToFirstFrameMs` | `avgFps` | `p99FrameMs` | `1% Low FPS` | Verdict |
| :--- | ---: | ---: | ---: | ---: | ---: | :--- |
| `ryu_jit_regalloc` | 2,897,724 | 18016.48 | 57.92 | **22.100** | 13.16 | **Keep active** (disabling worsened p99 spike) |
| `ryu_memory_pagetable` | 1,970,914 | 18052.58 | **57.74** | 19.059 | **12.03** | **Keep active** (disabling dropped FPS & 1% Low) |
| `ryu_gal_queue` | 106,927 | 17998.72 | **58.08** | **17.838** | **13.72** | **Disabled** (confirmed across 3/3 runs; see below) |
| `ryu_kernel_scheduler` | 94,119 | 17764.92 | **57.87** | 17.709 | **12.75** | **Keep active** (disabling dropped FPS & 1% Low) |
| `ryu_gpu_gpfifo` | 61,920 | 17752.70 | 58.03 | 18.447 | 13.57 | **Keep active** (6.35x micro, neutral in capped scene) |
| `ryu_interval_tree` | 21,319 | 18054.38 | 57.97 | 18.413 | 13.21 | **Keep active** (disabling lowered 1% Low) |
| `ryu_audio_dsp` | 7,439 | 18054.07 | 58.07 | 18.198 | 13.62 | **Keep active** (zero regression) |
| `ryu_surfaceflinger_queue` | 7,009 | 18336.97 | 57.97 | 18.101 | 13.30 | **Keep active** (disabling slowed boot slightly) |
| `ryu_ipc_parser` | 6,199 | 17983.32 | 57.95 | 18.222 | 12.95 | **Keep active** (disabling lowered 1% Low) |
| `ryu_audio_resampler` | 1,370 | 17927.23 | 57.95 | 18.373 | 13.12 | **Keep active** (ADPCM 2.24x) |

Confirmation pair for `ryu_gal_queue` (2 interleaved pairs on *Super Mario Party*, 20 s):
- With `ryu_gal_queue` (`gal-opt-1/2`): `avgFps` `58.03 / 57.96`, `p99` `18.159 / 20.567 ms`, `1% Low` `13.36 / 13.08 FPS`.
- Without `ryu_gal_queue` (`gal-dis-1/2`): `avgFps` **`58.10 / 57.98`**, `p99` **`18.344 / 18.360 ms`**, `1% Low` **`13.82 / 13.24 FPS`**.
- `NativeGalQueue.DefaultOptimal` was flipped to `false`, leaving **23 active libraries** in `ACTIVE_LIBS`.

### Final interleaved A/B results (`RYURUST_MODE=off` vs `optimal` with final 23-lib binary)

| Title | Run | `timeToFirstFrameMs` | `avgFps` | `avgFrameMs` | `p99FrameMs` | `1% Low FPS` |
| :--- | :--- | ---: | ---: | ---: | ---: | ---: |
| *Super Mario Party* (20 s) | `off-1` | 18439.16 ms | 57.55 | 17.372 ms | 33.429 ms | 12.03 |
| | `off-2` | 18990.17 ms | 58.01 | 17.235 ms | 18.813 ms | 13.21 |
| | **`optimal-1`** | **18188.71 ms** | **57.90** | **17.269 ms** | **18.260 ms** | **12.91** |
| | **`optimal-2`** | **18026.33 ms** | **57.96** | **17.250 ms** | **18.775 ms** | **13.27** |
| *Super Mario Bros Jambore* (15 s) | `off-1` | 15095.22 ms | 45.82 | 21.819 ms | 66.687 ms | 2.07 |
| | `off-2` | 15092.43 ms | 48.23 | 20.731 ms | 66.662 ms | 2.54 |
| | **`optimal-1`** | **15332.60 ms** | **47.71** | **20.954 ms** | **66.692 ms** | **2.53** |
| | **`optimal-2`** | **14778.64 ms** | **47.87** | **20.886 ms** | **66.684 ms** | **2.54** |
| *Another Eden Begins* (15 s) | `off-1` | 31843.32 ms | 5.93 | 168.718 ms | 1933.316 ms | 0.44 |
| | **`optimal-1`** | **31430.61 ms** | 5.71 | 175.183 ms | 1999.989 ms | **0.45** |

All registered active libraries executed with **zero fallbacks** (`fallbacks=0`) across all tested titles (e.g. *Super Mario Bros Jambore* invoked `ryu_memory_pagetable` 2,570,607×, `ryu_jit_regalloc` 2,251,741×, `ryu_kernel_scheduler` 97,530×, `ryu_interval_tree` 78,495×, `ryu_gpu_gpfifo` 66,824×, `ryu_ipc_parser` 14,359×, `ryu_audio_dsp` 5,084×, `ryu_surfaceflinger_queue` 4,607×, `ryu_tegra_swizzle` 163×, and `ryu_video_vic` 3×). On *Super Mario Party*, final `RYURUST_MODE=optimal` beat `RYURUST_MODE=off` on mean boot time (**18,108 ms vs 18,715 ms**, -3.2%), mean `avgFps` (**57.93 vs 57.78**), mean `p99FrameMs` (**18.52 ms vs 26.12 ms**), and mean `1% Low FPS` (**13.09 vs 12.62**, +3.7%).

## 9. Vulkan ANV Fix, GameMode 4 vs 8 Cores, and PTC Boot Optimizations (post-`v0.2.0-rc.1`)

### 9.1 Vulkan ANV `ErrorOutOfDeviceMemory` root cause & fix (`TextureStorage.cs`)

Diagnostic logging showed `TextureStorage..ctor` passing a `0x0x1` extent (`Extent3D(0, 0, 1)`) for `B10G11R11UfloatPack32` into `vkCreateImage` (violating `VUID-VkImageCreateInfo-extent-00944`), which Intel ANV Mesa 26.2.7 rejects with `VK_ERROR_OUT_OF_DEVICE_MEMORY`. Clamping `Extent3D` to `max(1, width), max(1, height), max(1u, depth)` in `src/Ryujinx.Graphics.Vulkan/TextureStorage.cs` unblocked Vulkan across all three tested titles with zero crashes (`ryu_maxwell_state` active with 0 fallbacks):

- *Super Mario Party* (20 s, pre-PTC-fix): `off` `57.92 / 57.94 avgFps`, `optimal` `57.89 / 57.92 avgFps` (`17942.99–18262.07 ms` boot)
- *Super Mario Bros Jambore* (15 s, pre-PTC-fix): `off` `47.35 / 48.23 avgFps`, `optimal` `48.18 / 47.95 avgFps` (`14969.63–15981.55 ms` boot)
- *Zelda: Tears of the Kingdom* (15 s, pre-PTC-fix): `off` `21.75 / 22.19 avgFps`, `optimal` `22.25 / 21.64 avgFps` (`21765.24–22178.50 ms` boot)

### 9.2 Headless `--use-main-config` initialization order fix (`HeadlessRyujinx.cs`)

`HeadlessRyujinx.cs` previously invoked `option.InheritMainConfig(...)` *before* `AppDataManager.Initialize` and `ReloadConfig()`, reading default `false` values for `EnablePtc` and `EnableShaderCache` even when enabled in `Config.json`. Calling `AppDataManager.Initialize(option.BaseDataDir)` and `ReloadConfig()` first restored both caches (`229 MB` TOTK PTC + `1,259` cached shaders), cutting TOTK Warm Boot from `~21.8 s` to `~11.0–11.5 s` while raising TOTK Warm `avgFps` from `~21.95` to `~25–30 FPS`.

### 9.3 GameMode core pinning: 4 P-cores (`gamemoderun`) vs 8 logical cores (Vulkan, `RYURUST_MODE=optimal`)

Tested 2× interleaved under both Warm Boot (`~/.config/Ryujinx/`, 10 s) and isolated Cold Boot (`--root-data-dir /tmp/ryurust-cold-bench-*`, 10 s):

| Mode & Game | Metric | `direct` (8 logical cores) | `gamemoderun` (4 P-cores) | Verdict |
| :--- | :--- | ---: | ---: | :--- |
| **Warm TOTK** | `avgFps` | 21.89 / 20.23 (`21.06`) | **27.35 / 23.96 (`25.66`, +21.8%)** | **Keep `gamemoderun`** |
| **Warm TOTK** | `p99` / `1% Low` | 130.91 / 160.45 ms \| 1.07 / 0.88 | **41.71 / 91.27 ms \| 3.22 / 1.31** | **Keep `gamemoderun`** |
| **Warm SMBJ** | `avgFps` / `1% Low` (warm pass 2) | 58.15 \| 14.26 (`7975.71 ms`) | **58.60 / 58.64 \| 16.81 / 16.72 (`7831–7835 ms`)** | **Keep `gamemoderun`** |
| **Warm SMP** | `avgFps` / `1% Low` (warm) | 59.83 \| 40.53 (`8379.84 ms`) | **59.87 / 59.88 \| 42.50 / 41.85** | **Keep `gamemoderun`** |
| **Cold TOTK** | Boot / `1% Low` | 14846.50 / 14995.57 ms \| 5.29 / 4.74 | **14244.50 / 14505.62 ms \| 6.11 / 6.41** | **Keep `gamemoderun`** |
| **Cold SMP** | Boot / `avgFps` / `1% Low` | 12348.40 / 13777.84 ms \| 57.35 / 57.93 \| 11.83 / 13.00 | **12333.21 / 12369.28 ms \| 58.03 / 58.22 \| 14.26 / 15.04** | **Keep `gamemoderun`** |
| **Cold SMBJ** | Boot / `1% Low` | 10150.57 / 10276.33 ms \| 2.79 / 2.75 | **10152.35 / 10151.36 ms \| 2.98 / 2.98** | **Keep `gamemoderun`** |

`Ryujinx.sh` keeps `gamemoderun` enabled because single-thread P-core speed dominates both frame pacing and cold JIT/shader startup on hybrid 4P+4E CPUs.

### 9.4 PTC load & JIT mapping optimizations (`ryu-storage-fs` `libdeflater` + `JitCache.MapBulk` + span PTC decode)

Sub-phase profiling (`RYURUST_BOOT_PROFILE=1`) on TOTK Warm Boot (`228.39 MiB` `.cache` → `636.01 MiB` uncompressed, `121,344–121,347` entries, `~112,961` loaded functions) isolated two primary Warm Boot bottlenecks:

1. **PTC disk decompression (`Ptc.Load`)**: `FileStream` 4 KiB buffering + .NET `DeflateStream.CopyTo` spent `1,209.24 ms` (`1,618.08 ms` total `ptc_disk_load`). Adding `libdeflater` (`ryu_storage_deflate_decompress_block` in `ryu-storage-fs`, moved to `Ryujinx.Common/NativeStorageFs.cs`) + 1 MiB sequential `FileStream` reduced `ptc_deflate` to `832.45–874.07 ms` (`-28%`) and `ptc_codes_readfrom(ReadOnlySpan<byte>)` eliminated 242k virtual `Stream.Read` calls.
2. **Bulk JIT mapping & zero-alloc relocation/unwind decoding (`JitCache.MapBulk`, `TranslatedFunction`, `TranslatorCache.TryAddBulk`, `Ptc.LoadTranslations`)**: `JitCache.Map` performed 225k+ per-function `MapAsRwx`/`MapAsRx` `mprotect` syscalls alongside 113k unused `Marshal.GetDelegateForFunctionPointer` allocations and `BinaryReader`/`RelocEntry[]` heap churn (`939.49 ms` total). Batching page protection to once per `ReservedRegion` (`MapBulk`), materializing `GuestFunction` delegates lazily, reading relocations/unwind info from `MemoryStream` spans, and bulk-inserting into `TranslatorCache` cut `ptc_load_translations` by **40%** (`939.49 ms → 557.38 ms`):

| Test (`gamemoderun`, Vulkan, 10 s, final cleaned build) | Mode | `ptc_disk_load` | `ptc_load_translations` | `total_to_first_frame` | `avgFps` | `p99FrameMs` | `1% Low` |
| :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: |
| **Warm TOTK** *(pre-3b baseline)* | `optimal` | 1618.08 ms | 939.49 ms | 11029.67–11829.67 ms | 25.33 | 50.52 ms | 2.15 |
| **Warm TOTK** *(final cleaned)* | `off` | 1602.84 ms | 566.31 ms | 11338.11 ms | 21.35 | 233.50 ms | 1.16 |
| **Warm TOTK** *(final cleaned)* | **`optimal`** | **1307.88 ms** | **557.38 ms** | **10782.76 ms** | **23.03** | **41.21 ms** | **1.23** |
| **Warm SMP** *(final cleaned)* | `off` | 238.68 ms | 109.35 ms | 8480.31 ms | 59.62 | 17.92 ms | 31.96 |
| **Warm SMP** *(final cleaned)* | **`optimal`** | **168.29 ms** | **96.53 ms** | **8111.01 ms** | **59.74** | **16.98 ms** | **36.80** |
| **Warm SMBJ** *(final cleaned)* | `off` | 315.04 ms | 127.97 ms | 7904.34 ms | 57.83 | 21.95 ms | 12.71 |
| **Warm SMBJ** *(final cleaned)* | **`optimal`** | **237.53 ms** | **127.78 ms** | **7717.72 ms** | **58.18** | **19.53 ms** | **14.32** |
| **Cold TOTK** *(final cleaned)* | `off` \| **`optimal`** | 0.01 ms | 0.21 \| 0.20 ms | 16488.43 \| 16707.42 ms | 25.22 \| **25.82** | 100.26 \| 100.33 ms | 7.21 \| 5.98 |

### 9.5 Phase 4: PTC flat-slab & shader-cache overlap, ASTC decode & LOH allocation optimizations

A follow-up spike and boot-phase audit under Vulkan + `gamemoderun` identified two remaining bottlenecks on TOTK (which maintains `121,350` PTC entries, `112,964` loaded functions, `1,259` cached shader programs, and large multi-layer ASTC textures):

1. **Warm Boot overlap & zero-managed-array PTC storage (`Ptc.cs`, `JitCache.cs`, `Translator.cs`, `ArmProcessContext.cs`, `DiskCache*.cs`)**:
   - Replaced `PtcCodeStore`'s 121k managed `byte[]` allocations (`List<byte[]> _codesList`) with a single unmanaged `Marshal.AllocHGlobal` slab (`WireLength`, `WriteTo`, `GetLoadedCodePtr`), added unmanaged pooled `BulkCopyJob` parallel copy workers (`>= 4096` entries, zero `CS8500`) in `JitCache.MapBulk`, and started `ICpuContext.PrepareTranslations()` ahead of `Gpu.InitializeShaderCache` (`WaitUntilGpuReady`) so `ptc_load_translations` (`412.16–430.39 ms` on TOTK) overlaps with shader cache initialization (`960.45–999.38 ms`) rather than blocking sequentially afterwards.
   - Reduced `DiskCacheCommon` buffer allocation overhead via `64 KiB` `FileOptions.SequentialScan` streams, `GC.AllocateUninitializedArray<byte>` in `DiskCacheHostStorage`/`DiskCacheGuestStorage`, zero-stream span `ShaderBinarySerializer.Unpack`, and throttled `HeadlessRyujinx` progress logging (`current % 100 == 0`).
2. **ASTC multi-layer decode & LOH allocation stalls (`ryu-texture-astc`, `MemoryOwner.cs`, `AstcDecoder.cs`)**:
   - Spike tracing isolated TOTK's primary `1% Low` / `ServiceNv Wait` stall to a `1024x1024x1 blk=8x8 lvl=11 lay=121` (`40.3 MiB` input → `676.8 MiB` RGBA8 output) ASTC decode (`1,084.14–1,088.37 ms`).
   - Replaced the `O(levels × layers)` (`1,331`-entry) linear scan per block in `decode_astc_to_rgba8_parallel` with `64`-block chunking and a once-per-chunk binary search (`partition_point`), replaced per-byte bit reversal with `u128::reverse_bits()`, hoisted endpoint expansion (`replicate_8_16`) and `number_partitions == 1` fast paths out of the texel loop, and replaced inner-loop `f64` conversion with bit-exact `((255 * final_component + 32768) >> 16)` integer scaling (exhaustively verified over all `0..=65535`).
   - Switched `MemoryPool<T>.Get` in `MemoryOwner.cs` to `GC.AllocateUninitializedArray<T>` for unmanaged value types (preserving `RentCleared` zeroing) and deferred `new AstcDecoder(...)` until `NativeTextureAstc.DecodeToRgba8` returns non-zero.
   - Measured `AstcDecode(1024x1024x1 lvl=11 lay=121)` dropped from **`1,088.37 ms` → `829.66 ms` (`-23.8%`, `-258.71 ms`)** while eliminating Gen2 GC on the decode frame.

Final cleaned confirmation suite (`phase4-final`, `gamemoderun`, Vulkan, `--no-gui`, `--use-main-config`):

| Benchmark Suite | Title | Mode | `ptc_disk_load` | `ptc_load_translations` | `timeToFirstFrameMs` | `avgFps` | `p99FrameMs` | `1% Low` |
| :--- | :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: |
| **Warm 25 s Switch VSync** | **TOTK** | `off` | 1467.40 ms | 412.16 ms | 9996.79 ms | 21.84 | 316.121 ms | 1.13 |
| **Warm 25 s Switch VSync** | **TOTK** | **`optimal`** | **1159.06 ms** | 422.00 ms | **9865.49 ms** | **27.69** | **36.482 ms** | **3.17** |
| **Warm 25 s Switch VSync** | **SMP** | `off` | 213.85 ms | 94.68 ms | 8301.96 ms | 59.88 | 16.804 ms | 46.57 |
| **Warm 25 s Switch VSync** | **SMP** | **`optimal`** | **154.79 ms** | 99.40 ms | **7834.16 ms** | **59.91** | 17.098 ms | **46.59** |
| **Warm 25 s Switch VSync** | **SMBJ** | `off` | 290.34 ms | 121.72 ms | 7655.99 ms | 58.88 | 20.671 ms | 20.72 |
| **Warm 25 s Switch VSync** | **SMBJ** | **`optimal`** | **210.57 ms** | **117.06 ms** | **7429.10 ms** | **59.13** | 22.066 ms | **23.41** |
| **Warm 15 s Unbounded** | **TOTK** | `off` | 1526.47 ms | 420.46 ms | 10252.57 ms | 140.94 | 33.110 ms | 4.23 |
| **Warm 15 s Unbounded** | **TOTK** | **`optimal`** | **1197.92 ms** | 430.39 ms | **9875.28 ms** | **145.22** | **30.855 ms** | **4.36** |
| **Warm 15 s Unbounded** | **SMP** | `off` | 216.17 ms | 94.37 ms | 8162.63 ms | 659.53 | 5.192 ms | 116.18 |
| **Warm 15 s Unbounded** | **SMP** | **`optimal`** | **150.75 ms** | **93.68 ms** | **7799.39 ms** | **721.07** | **4.884 ms** | 92.67 |
| **Warm 15 s Unbounded** | **SMBJ** | `off` | 295.38 ms | 127.51 ms | 7793.53 ms | 201.31 | 19.065 ms | 17.37 |
| **Warm 15 s Unbounded** | **SMBJ** | **`optimal`** | **219.74 ms** | **119.84 ms** | **7403.58 ms** | **214.89** | **17.971 ms** | **29.05** |
| **Cold 10 s Switch VSync** | **TOTK** | `off` \| **`optimal`** | 0.01 \| 0.01 ms | 0.23 \| 0.26 ms | 16534.26 \| 17007.32 ms | 18.37 \| **19.02** | 100.746 \| 101.466 ms | 0.65 \| **0.82** |

### 9.6 Phase 5 (`v0.2.0-rc.3` Wave 1): Counterbalanced ABBA Rewrites (`ryu-memory-pagetable`, `ryu-texture-bcn`, `ryu-texture-astc`)

Four candidate Rust/FFI optimizations were evaluated strictly with two-level ABBA gates (L1 `.NET 10` parity + `C#1 -> Rs1 -> Rs2 -> C#2` non-overlapping speedup >= `1.20x`, followed by L2 Vulkan counterbalanced `A1 -> B1 -> B2 -> A2` with `gamemoderun` and `/usr/bin/time` RSS/CPU tracking):

1. **Stage 1 (`ryu-memory-pagetable` range queries & region coalescing — ACCEPTED)**:
   - Added `ryu_pagetable_is_range_nonzero`, `ryu_pagetable_is_contiguous`, and `ryu_pagetable_coalesce_runs` (`RyuContiguousRun`) in Rust and wired `PageTable<T>` / `NativeMemoryPageTable` / `AddressSpaceManager` / `MemoryManagerHostMapped` / `HostTracked/NativePageTable` / `HvMemoryManager` to collapse per-page P/Invoke loops into single contiguous FFI queries.
   - **L1 (`RyurustBench`)**: `Read 256 VAs` `1.65 us -> 1.28 us` (`1.29x`), `Map+Unmap 16MiB` `516.31 us -> 1.52 us` (`339.90x`, non-overlap), `IsRangeMapped 16MiB` `30.20 us -> 860.0 ns` (`35.12x`, non-overlap), `CoalesceRegions 16MiB` `64.42 us -> 1.61 us` (`40.03x`, non-overlap).
   - **L2 (15 s Unbounded)**: cut `ryu_memory_pagetable` P/Invoke calls by **-50.2%** on TOTK (`3,298,857 -> 1,641,582`, `MAX_RSS_KB -0.54%` non-overlap) and **-67.9%** on SMBJ (`6,611,236 -> 2,122,089`, `shaderCacheMs -1.39%` non-overlap), `fallbacks=0`.
2. **Stage 2 (`ryu-shader-cache` Brotli + `ryu-storage-fs` Deflate compress — REJECTED & REVERTED)**:
   - Pure-Rust `brotli-decompressor` measured **`0.03x–0.04x`** (`6.99–7.26 ms` vs `.NET 10` native `libbrotlidec` `184–248 us`), and `libdeflater` level-1 compression measured **`0.57x`** (`669.10 us` vs `.NET 10` native `zlib-ng` `379.99 us`). Both were rejected at L1 and cleanly reverted before touching Ryubing integration.
3. **Stage 3 (`ryu-texture-bcn` parallel `ETC2 / EAC` decoding — ACCEPTED)**:
   - Added `etc2.rs` (`ryu_bcn_decode_etc2_rgb`, `ryu_bcn_decode_etc2_pta`, `ryu_bcn_decode_etc2_rgba` with compile-time modifier LUTs and Rayon slice parallelism) and wired `ETC2Decoder.cs` for `output.Length >= 4096`.
   - **L1 (`RyurustBench`)**: exact parity with `ETC2 RGB 512x512` `2.02 ms -> 103.64 us` (**19.50x**), `ETC2 PTA 512x512` `2.03 ms -> 261.35 us` (**7.78x**), and `ETC2 RGBA 512x512` `2.67 ms -> 199.59 us` (**13.37x**), all `nonOverlap=True`.
   - **L2 (SMBJ 15 s Switch)**: `avgFps +0.32%` (`58.63 -> 58.82`, non-overlap), `1% Low +2.48%`, `shaderCacheMs -6.88%`, `fallbacks=0`.
4. **Stage 4 (`ryu-texture-bcn` AVX2 `BC7Encoder.EncodeBC7` + `ryu-texture-astc` fused zero-LOH `ASTC -> BC7` transcoding — ACCEPTED)**:
   - Initial scalar `bc7_enc.rs` failed L1 (`0.49x` vs C#'s hand-vectorized `Sse41` `BC7Encoder.cs`) due to scalar loops, per-pixel integer division (`idiv`), and missing partition early-exit. Vectorizing `bc7_enc.rs` with runtime-detected `x86_64` AVX2 (`is_x86_feature_detected!("avx2")`), zero `idiv`, partition early-exit, endpoint reuse, and 4-row Rayon chunks cleared L1, and `ryu_astc_transcode_bc7` fused ASTC decode + BC7 encode in `<=16 KiB` tile strips without full-image RGBA8 LOH allocation (`AstcDecoder.TryTranscodeToBc7` + `Texture.cs`).
   - **L1 (`RyurustBench`)**: `EncodeBC7 512x512` `3.47 ms -> 2.04 ms` (**1.70x**, PSNR `21.00 dB == 21.00 dB`, `a255=True`, non-overlap); `EncodeBC7 Array 256x256x8 mip=5` `10.78 ms -> 5.32 ms` (**2.03x**, PSNR `18.99 dB == 18.99 dB`, `a255=True`, non-overlap); `Fused ASTC 8x8->BC7 256x256x8 mip=4` (mixed void-extent + high-variance ASTC blocks) `9.84 ms -> 3.92 ms` (**2.51x**, PSNR `27.20 dB == 27.20 dB`, `nonOverlap=True`).
   - **L2 incremental (TOTK 20 s Switch `--enable-texture-recompression`, `Stage 3 -> Stage 4`)**: `MAX_RSS_KB` **`6,319,068 -> 5,636,052 KB` (`-10.81%`, `-683 MiB`, non-overlap)**, `avgFps` **`20.75 -> 23.95` (`+15.45%`, non-overlap)**, `1% Low` **`0.87 -> 1.23` (`+41.95%`, non-overlap)**, `p99FrameMs` **`207.12 -> 50.92 ms` (`-75.41%`, non-overlap)**, `USER_S -6.27%`, `SYS_S -17.91%`, `fallbacks=0`.

Cumulative counterbalanced ABBA (`v0.2.0-rc.2` baseline -> `Wave 1`, Vulkan + `gamemoderun`):

| Benchmark | Title | Baseline mean (`rc.2`) | Candidate mean (`Wave 1`) | Delta | ABBA Verdict |
| :--- | :--- | ---: | ---: | ---: | :--- |
| **20 s Switch `--recomp`** | **TOTK** | `6,285,024 KB` \| `22.75 FPS` \| `p99 90.65 ms` | **`5,628,058 KB` \| `25.14 FPS` \| `p99 40.22 ms`** | **`-10.45% RSS` \| `+10.55% FPS` \| `-55.63% p99`** | **PASS (non-overlap, `fb=0`)** |
| **15 s Switch (native ASTC)** | **TOTK** | `p95 43.12 ms` \| `22.05 FPS` | **`p95 34.64 ms` \| `24.01 FPS`** | **`-19.67% p95` \| `+8.86% FPS`** | **PASS (`p95` non-overlap, `fb=0`)** |
| **15 s Switch** | **SMP** | `59.78 FPS` \| `1% 38.91` \| `15.57u` | **`59.83 FPS` \| `1% 41.37` \| `14.88u`** | **`+0.08% FPS` \| `+6.31% 1%` \| `-4.49% CPU`** | **PASS (non-overlap, `fb=0`)** |
| **15 s Unbounded** | **SMBJ** | `190.00 FPS` \| `p99 22.97 ms` | **`207.23 FPS` \| `p99 21.44 ms`** | **`+9.07% FPS` \| `-6.65% p99`** | **PASS (non-overlap, `fb=0`)** |

### 9.7 Phase 6 (`v0.2.0-rc.3` Wave 2): Counterbalanced ABBA Rewrites (`ryu-tegra-swizzle`, `ryu-texture-bcn`, `ryu-storage-fs`, `ryu-audio-mixer`)

Wave 2 evaluated four additional Rust/FFI subsystems against the exact two-level ABBA protocol (`Wave 1` baseline):

1. **Stage 6 (`ryu-tegra-swizzle` multi-mip / multi-layer / `gobX` parallel surface deswizzle & swizzle — ACCEPTED)**:
   - Added `surface.rs` (`ryu_swizzle_surface_bl_to_linear`, `ryu_swizzle_surface_linear_to_bl` iterating all mip levels, slices/layers, `gobBlocksInX > 1`, and dispatching larger payloads via Rayon) and wired both `LayoutConverter.ConvertBlockLinearToLinear` and `ConvertLinearToBlockLinear` multi-level overloads in C#.
   - **L1 (`RyurustBench`)**: exact parity across `BL->Linear 512x512 RGBA8` (`32.43 -> 26.53 us`, `1.22x`), `BL->Linear Array 1024x1024x16 mip=6 ASTC` (`314.35 -> 85.17 us`, **3.69x**, `nonOverlap=True`), and `BL->Linear gobX=2 512x512 RGBA8` (`37.09 -> 20.41 us`, **1.82x**, `nonOverlap=True`).
   - **L2 (TOTK 20 s Switch `--enable-texture-recompression`)**: cut `ryu_tegra_swizzle` FFI calls **-78.4%** (`1,089 -> 235`), `p99FrameMs -54.85%` (`174.71 -> 78.89 ms`, non-overlap), `USER_S -2.77%` (`39.56 -> 38.47 s`, non-overlap), `MAX_RSS_KB -0.18%` (`5,668,174 -> 5,658,192 KB`, non-overlap), `avgFps +3.30%`, `fallbacks=0`.
2. **Stage 7 (`ryu-texture-bcn` multi-mip / multi-layer / 3D parallel surface decode — ACCEPTED)**:
   - Added `surface.rs` (`ryu_bcn_decode_surface` handling `BC1`–`BC7` across full `(width, height, depth, levels, layers)` block-linear surfaces plus cropped `decode_bc6h_block_cropped`) and wired `BCnDecoder.TryDecodeNativeSlices`.
   - **L1 (`RyurustBench`)**: exact byte parity with `BC7 Decode Array 256x256x16 mip=6` `12.34 ms -> 2.03 ms` (**6.09x**, `nonOverlap=True`), `BC3 Decode Array 256x256x16 mip=6` `3.27 ms -> 353.75 us` (**9.23x**, `nonOverlap=True`), and `BC6H Signed Odd 13x17 mip=5` `2.72 -> 1.47 us` (**1.85x**, `nonOverlap=True`).
   - **L2 (SMP 15 s Switch)**: `PASS`, `fallbacks=0`, 0 core regressions.
3. **Stage 8 (`ryu-storage-fs` parallel NSO0 `LZ4 + SHA-256` loader & zero-LOH `.rodata` scanner — ACCEPTED)**:
   - Added self-contained FIPS 180-4 `sha256.rs` (runtime `x86_64` SHA-NI hardware acceleration + scalar fallback) and `nso.rs` (`ryu_storage_nso_parse_header`, `ryu_storage_nso_load` padding-gap-only zeroing + Rayon 3-segment parallel `LZ4` + `SHA-256`, and `ryu_storage_nso_scan_ro_info` matching `.NET` `Encoding.ASCII` + `Regex` semantics without a 50–60 MiB UTF-16 LOH allocation), wired into `NsoExecutable.cs`.
   - **L1 (`RyurustBench`)**: exact `Program`, `BuildId`, and `FormatRoSectionInfo` parity on `NSO Load+Verify 16MiB` (`22.08 ms -> 8.00 ms`, **2.76x**, `nonOverlap=True`).
   - **L2 incremental (TOTK 15 s Switch, Stage 7 -> Stage 8)**: `timeToFirstFrameMs` **`10,536.44 -> 9,978.60 ms` (`-5.29%` / `-557.84 ms`, non-overlap)**, `SYS_S` **`7.89 -> 6.75 s` (`-14.44%`, non-overlap)**, `ryu_storage_fs` calls `1 -> 9`, identical `PrintRoSectionInfo` across `rtld`/`main`/`subsdk0`/`sdk`, `fallbacks=0`.
4. **Stage 9 (`ryu-audio-mixer` `MixRamp` & `MixRampGrouped` — REJECTED & KEPT DISABLED)**:
   - Re-benchmarking `ryu-audio-mixer` with Tiered-PGO JIT warmup and counterbalanced ABBA (`C#1 -> Rs1 -> Rs2 -> C#2`) proved the prior single-pass `2.18x` reading was a Tier-0 JIT cold-start artifact: steady-state `.NET 10` Tier-1 JIT measured **`133.2 ns` vs `571.2 ns` (`0.23x`)** on `MixRamp 240 samples` and **`1.91 us` vs `8.27 us` (`0.23x`)** on `MixRampGrouped 16ch x 240` (`nonOverlap=False`). Kept `DefaultOptimal = false` and `ACTIVE_LIBS` at `23` active libraries.

Cumulative counterbalanced ABBA (`Wave 1` baseline -> `v0.2.0-rc.3`, Vulkan + `gamemoderun`):

| Benchmark | Title | Baseline mean (`Wave 1`) | Candidate mean (`v0.2.0-rc.3`) | Delta | ABBA Verdict |
| :--- | :--- | ---: | ---: | ---: | :--- |
| **20 s Switch `--recomp`** | **TOTK** | `24.51 FPS` \| `ttff 9,891.35 ms` \| `5,675,328 KB` | `24.62 FPS` \| `ttff 9,847.51 ms` \| `5,657,724 KB` | `+0.49% FPS` \| `-0.44% ttff` \| `-0.31% RSS` | **PASS (`fb=0`, 0 core regr.)** |
| **15 s Switch (native ASTC)** | **TOTK** | `22.87 FPS` \| `1% 1.12` \| `6,156,174 KB` | **`25.35 FPS` \| `1% 2.21` \| `6,100,884 KB`** | **`+10.84% FPS` \| `+97.77% 1%` \| `-0.90% RSS`** | **PASS (non-overlap, `fb=0`)** |
| **15 s Switch** | **SMP** | `59.77 FPS` \| `1% 38.91` \| `ttff 7,864.86 ms` \| `5,580,938 KB` \| `15.06u+3.48s` | **`59.83 FPS` \| `1% 41.44` \| `ttff 7,750.60 ms` \| `5,484,954 KB` \| `14.80u+3.30s`** | **`+0.09% FPS` \| `+6.52% 1%` \| `-1.45% ttff` \| `-1.72% RSS` \| `-1.76%u/-5.17%s`** | **PASS (all non-overlap, `fb=0`)** |
| **15 s Unbounded** | **SMBJ** | `212.44 FPS` \| `ttff 7,438.29 ms` \| `3,761,610 KB` | **`219.64 FPS` \| `ttff 7,293.56 ms` \| `3,631,420 KB`** | **`+3.39% FPS` \| `-1.95% ttff` \| `-3.46% RSS`** | **PASS (`FPS`/`ttff` non-overlap, `fb=0`)** |

## 10. Post-v0.2.0 9-Game Real-Gameplay Audit & v0.3.0 Optimizations (2026-12-08)

All nine benchmarked titles were tested for 30 s of live scripted gameplay after boot under headless Vulkan (`gamemoderun` enabled, Intel Core Ultra 7 256V / Intel Graphics LNL, Mesa 26.2.7, Vulkan 1.4.354, Firmware 22.5.0) with warmed shader caches (`CodeGenVersion = 7361`, `shared.toc == vulkan_intel.toc`, zero `MissingTextureDescriptor`, zero `ClearSharedCache`, zero Vulkan OOMs, and zero native fallbacks):

- **90.23% FFI Call Reduction (`91,871,454 -> 8,976,667` calls, `0` fallbacks)**: Disabling 5 high-frequency per-call FFI-bound wrappers (`ryu_gpu_gpfifo`, `ryu_maxwell_state`, `ryu_video_vic`, `ryu_kernel_scheduler`, `ryu_surfaceflinger_queue`) in `ACTIVE_LIBS` (`23 -> 18` crates), introducing lock-free inline `NativeMemoryPageTable.ReadInline` (`ryu_pagetable_l0_ptr`), adding `IntervalTree` lazy-init/bounds/single-entry fast paths, keeping low-EOB `Idct` blocks in C#, and raising `ryu-tegra-swizzle` Rayon thresholds to `2 MiB` cut total 9-game FFI transitions by **90.23%** while eliminating cross-boundary overhead.
- **Pre-release ABBA Gate (`compare-against-stable.sh` vs `0.2.0`, 120-frame *Super Mario Odyssey*)**: `ABBA VERDICT: PASS` (`A1 51.68 / B1 51.31 / B2 59.83 / A2 60.13`, mean `avgFps` `55.91` vs `55.57`, `-0.60%`; mean `1% Low` `17.18` vs `17.27`, `+0.49%`; `0` timeouts, `0` fallbacks).
- **Real-gameplay comparison (Upstream `1.3.352` vs Ryurust `v0.2.0` vs Ryurust `v0.3.0`, VSync ON 30 s)**:

| Game (Target FPS) | Upstream `1.3.352` (`Avg / 1% Low / Max ms`) | `v0.2.0` (`Avg / 1% Low / Max ms`) | **`v0.3.0` (`Avg / 1% Low / Max ms`)** | Key `v0.3.0` Outcome |
| :--- | :---: | :---: | :---: | :--- |
| **Zelda: TOTK (30)** *(same-day)* | `28.74 / 8.33 / 580.1` | `24.89 / 17.82 / 59.0` | **`29.42 / 19.54 / 54.0`** | Beats Upstream FPS & `1% Low`; `RssAnon` `2,664.4` vs `2,732.4 MB` (**`-68.0 MB`**) |
| **Super Mario Odyssey (60)** | `58.63 / 17.37 / 392.3` | `58.15 / 12.84 / 433.5` | **`59.35 / 27.82 / 219.4`** | TTFF `13,097` vs `14,312 ms`; unbounded 3D (`4.5–33.4 ms`) **`7.981 ms` (`125.29 FPS`) vs `8.758 ms` (`114.18 FPS`) (`+9.7%`)** |
| **Pikmin 4 (30)** | `26.01 / 2.12 / 1,002.1` | `28.94 / 6.26 / 470.7` | **`29.00 / 6.52 / 513.2`** | `p99` `44.00 ms` vs `230.99 ms` Upstream; stutters >50ms `5` vs `29` |
| **Super Smash Bros. Ultimate (60)** | `58.01 / 15.79 / 117.9` | `56.66 / 11.91 / 223.0` | **`58.97 / 19.10 / 95.8`** | Beats Upstream & `v0.2.0` across Avg, `1% Low`, `p99` (`35.59 ms`), and `max` |
| **NARUTO STORM CONNECTIONS (30)** *(same-day)* | `29.73 / 12.58 / 332.0` | `30.00 / 21.63 / 78.1` | **`30.00 / 26.44 / 45.8`** | **`0`** stutters >50ms vs `4` Upstream; `mem_reclaimed` `4,336.8` vs `4,794.5 MB` |
| **Super Mario Party Jamboree (60)** | `59.38 / 32.94 / 85.2` | `49.83 / 39.10 / 29.2` | **`59.52 / 44.48 / 24.9`** | Beats Upstream & recovers `-9.7 FPS` `v0.2.0` deficit; **`0`** stutters >50ms |
| **Mario Party Superstars (60)** | `59.90 / 43.54 / 85.7` | `58.25 / 11.31 / 384.1` | **`59.31 / 25.15 / 340.7`** | Median `p99` **`17.25 ms`** vs `18.20 ms` Upstream; 2 RNG minigame compiles (`132.58 ms`) |
| **Super Mario Party (60)** | CRASH (`oom=1`) | CRASH (`oom=1`) | **`59.93 / 49.58 / 32.8`** | **`5/5 (100%)`** consecutive passes (`59.93–60.00 FPS`, `1% Low 49.58–53.96`, `0` OOM) |
| **Another Eden Begins (30)** | **`30.00` / `27.32` / `46.7`** | `30.00 / 28.80 / 36.9` | `29.97 / 25.88 / 66.8` | `p99` `34.12 ms` vs `34.65 ms` Upstream; `VmRSS` `3,743.2` vs `3,942.0 MB` |

## 11. v0.4.0 Vulkan Pipeline Sidecar, Audio Sync & 19-Crate Evaluation (2026-12-08)

All nine benchmarked titles plus enriched ABBA, 60 s PipeWire PCM audio, 3x SMP endurance, and isolated Cold -> Warm -> Corrupt sidecar lifecycle tests were evaluated on Intel Core Ultra 7 256V (16 GiB unified RAM, Niri Wayland, Mesa Intel Vulkan 22.5.0, Firmware 22.5.0):

- **Quality Gates 1–5b**: All 5 gates PASSED (`322` exports verified, `0` failures, `Optimal policy sync check: active=19 bindings=19 runtime=19`, `GameplayBugfixBenches` `14/14 PASS`; `PackSegments 10-seg/25buf` `8.52x–8.75x`, `4-seg/8buf` `4.67x`, `Read 256 VAs` `1.39x`, `CommandListBatch 17-cmd` `0.92x` via non-ADPCM `Optimal` bypass).
- **Suite 1 (`GPL=0` vs `GPL=1` ABBA, 30 s VSync ON)**: *TOTK* regressed under `GPL=1` (`29.44 -> 27.12` pureFPS, `1% Low 17.29 -> 12.77`, `bootSwap 19.50 -> 174.45 MB`), while *Smash* improved `1% Low` (`22.68 -> 28.06 FPS`, `+23.7%`, `0.0 MB` swap), confirming `ShouldEnableGpl` default `false` with opt-in `RYURUST_VULKAN_GPL=1`.
- **Headless SMP ABBA (`compare-against-stable.sh` vs `0.3.0`, 120 frames)**: `ABBA VERDICT: PASS` (`avgFps 58.09 -> 58.17` `+0.14%`, `1% Low 21.30 -> 22.38` `+5.05%`, `0` timeouts, `0` fallbacks).
- **Suite 2 (9-Game Warm 30 s VSync ON)**: `9/9 rc=0`, `0` OOM, `4,241,613` total FFI calls across 15 logging active crates (`0` fallbacks). Direct `LoadInitialVkCache` removed `0.4.0-rc.1`'s `vkMergePipelineCaches` swap spike on *TOTK* (`638.6–1,421.1 MB` -> `7.2 MB` boot / `6.7 MB` play, `29.23` avgFPS, `53.6 MB / 928` sidecar variants).
- **Suite 3 (Counterbalanced ABBA, 30 s)**:
  - *TOTK* (`0.3.0` vs `0.4.0-rc.2`, VSync ON): `avgFPS 26.29 -> 27.12` (`+0.83`), `pureFPS 26.21 -> 27.09` (`+0.88`), `1% Low 5.20 -> 11.97` (`+130.2%`), `max_ms 604.04 -> 270.24`, `bootSwap 172.9 -> 13.1 MB` (`-92.4%`), `overallSwap 932.9 -> 580.3 MB` (`B1` saw transient zram pressure `1,143.0 MB` vs `B2` `17.6 MB` / `29.35 FPS`).
  - *Odyssey Unbounded* (`0.3.0` vs `0.4.0-rc.2`, VSync OFF): `avgFPS 134.25 -> 119.22`, `pureFPS 113.24 -> 105.58`, `1% Low 30.88 -> 31.36` (`0.3.0` `A1` started cooler at `51.0C` / `144.25 FPS` vs `60–61C` on subsequent legs). Controlled in-version ablation on `0.4.0-rc.2` (`RYURUST_MODE=off` vs `optimal`) confirmed parity/net gain: `avgFPS 129.43 -> 129.80` (`+0.37`), `pureFPS 109.67 -> 109.70`, `p50 116.62 -> 117.50`, `1% Low 29.65 -> 30.91` (`+1.26`), `max_ms 402.59 -> 370.14`, `RssAnon 910.25 -> 909.90 MB`.
- **Suite 4 (60 s PipeWire PCM Audio + `3x` SMP Endurance)**: `0` clipped samples across all 3 architectures — *Another Eden* (`1024/240`, `0` underruns/dropped, `0.02/s` hard-step glitches, `47950.4/47945.7 Hz`), *Pikmin 4* (`1024/240/1024`, `0.20/s` hard-step glitches, `0.0047%` partial underrun, `47951.0–47997.7 Hz`), and *Smash* (`512`, `0.03/s` hard-step glitches, `0.0053%` partial underrun over 5.48M frames, `47940.5 Hz`). *Super Mario Party* passed `3/3` consecutive runs (`60.00 / 59.97 / 59.97 FPS`, `1% Low 51.59–55.46`, `0` OOM/underruns).
- **Suite 5 (Isolated Cold -> Warm -> Corrupt Sidecar Lifecycle, SMP)**: `8/8` assertions PASSED — Cold (`vkcache=0B, variants=0`, `boot_pipe_ms=285.34 ms`, flushed `3,752,076 B` + `146,480 B` `RYPV` v3) -> Warm (`variants=113`, **`boot_pipe_ms=6.00 ms` `-97.9%`**, `stut>33ms=0`) -> Corrupt (`0xdeadbeef` 32B header overwrite logged `Ignored incompatible or corrupted pipeline variants cache`, fell back cleanly `vkcache=0B, variants=0`, `rc=0`, rewrote valid headers).

## 12. Next steps (future work)

- Complete SPIR-V emission in `ryu-shader-transpiler` before wiring it into `Ryujinx.Graphics.Shader`.
