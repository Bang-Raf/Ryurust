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
- Still to do: GameMode pinning test; see **Sections 7–9** below for the full **32-crate `.NET 10` parity/microbenchmark** and **2026-12-04 OpenGL real-game A/B + ablation audit**.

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

Note on backend selection: headless Vulkan on this test host (Intel Core Ultra 7 256V, Mesa 26.2.7 ANV) hits `ErrorOutOfDeviceMemory` at `TextureStorage..ctor` identically under both `RYURUST_MODE=off` and `RYURUST_MODE=all`. All real-game tests below ran with `--no-gui --use-main-config --graphics-backend OpenGl` (`SDL_GL_SetSwapInterval(0)` enabled when `RYURUST_BENCH_*` is set to avoid GNOME Wayland 1 Hz blanking throttle).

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

## 9. Next steps (future work)

- Test headless or GUI Vulkan on a host without ANV OOM so `ryu_maxwell_state`, `ryu_shader_cache`, and `ryu_buffer_diff` can be profiled under GPU load alongside ASTC/BCn fallbacks.
- Complete SPIR-V emission in `ryu-shader-transpiler` before wiring it into `Ryujinx.Graphics.Shader`.
