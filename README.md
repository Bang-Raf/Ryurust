# Ryurust

Rust implementations of performance-critical subsystems from the
[Ryujinx / Ryubing](https://git.ryujinx.app/projects/Ryubing) Nintendo Switch
emulator.

Ryubing is written in C#. Ryurust takes individual hot paths (texture
decoding, GPU command parsing, audio mixing, memory tracking, kernel
scheduling, and so on) and rewrites each one as a small Rust crate with a C
ABI. The emulator loads them through P/Invoke and falls back to its own C# code
when a library isn't present.

> **Status: experimental.** This is not a standalone emulator and not a
> drop-in replacement for Ryubing. Several crates are incomplete or have known
> bugs; read [`docs/KNOWN_ISSUES.md`](docs/KNOWN_ISSUES.md) before relying on
> any of them.

## At a glance

| | |
| :--- | :--- |
| Crates | 32 |
| Tests | All workspace unit & parity tests passing (`cargo test --workspace`) |
| `.NET 10 Parity & Microbench` | 31/31 safe crates passed parity (`RyurustBench`); 19 active in `ACTIVE_LIBS` after 9-game gameplay ablation tuning |
| Wired into Ryubing | All 32 crates have C# wrappers (`bindings/csharp/`); 31 safe crates live-wired (`ryu-shader-transpiler` bench-only stub); **19** enabled by default (`RYURUST_MODE=optimal`) |
| Platforms | x86_64 Linux and Windows (the Windows build and test suite run in CI). AVX2 paths are chosen at runtime with scalar fallbacks. |
| License | MIT |

## Crates

**C# / Opt** column: ● active in `ACTIVE_LIBS` (`DefaultOptimal = true`), ○ live-wired (`DefaultOptimal = false` after regression/ablation check), — not live-wired (stub).

| Area | Crate | What it does | C# / Opt |
| :--- | :--- | :--- | :---: |
| Textures | `ryu-texture-astc` | ASTC decoding to RGBA8 (26.5x faster in .NET 10 8x8 256×256) | ● |
| | `ryu-texture-bcn` | BC1–BC7 (incl. BC6H) surface decoding (1.2–6.4x faster in .NET 10) | ● |
| | `ryu-tegra-swizzle` | Tegra block-linear ↔ linear layout conversion (1.3x at 512×512) | ● |
| | `ryu-pixel-converter` | 16→32 bpp pixel format conversion ≥ 4 KiB (3.9–6.0x faster) | ● |
| | `ryu-texture-matcher` | Texture-format compatibility check (0.36x vs C#; disabled by default) | ○ |
| GPU | `ryu-gpu-gpfifo` | GPFIFO push-buffer method parser (6.35x micro; disabled by default) | ○ |
| | `ryu-tegra-mme` | Maxwell Macro Execution Engine interpreter (MME HLE & FIFO loop) | ● |
| | `ryu-maxwell-state` | `PipelineUid.Equals` (15.4x micro; `GetHashCode` stays in C#, disabled by default) | ○ |
| | `ryu-gal-queue` | `CircularSpanPool` span queue (1.085x micro, regressed p99/1%Low in SMP; disabled by default) | ○ |
| | `ryu-host1x-syncpoint` | Host1x syncpoint / fence sequencing (0.26x; disabled by default) | ○ |
| | `ryu-buffer-diff` | Dirty-range detection for UBOs ≥ 4 KiB (19.1x at 64 KiB) | ● |
| | `ryu-interval-tree` | Range-overlap AVL interval tree (1.47x on 500-node query) | ● |
| | `ryu-vulkan-descriptors` | Descriptor-set template packer (8.75x at 10-seg; 0 calls in Switch at >=8-seg, disabled by default) | ○ |
| Shaders | `ryu-shader-transpiler` | Maxwell shader → SPIR-V (**incomplete prototype, not live-wired**) | — |
| | `ryu-shader-cache` | Shader disk-cache guest/host TOC validation & parsing (8.75x faster) | ● |
| Video | `ryu-video-nvdec` | VP9 IDCT 4×4 / 16×16 transforms (2.3–5.1x faster) | ● |
| | `ryu-video-vic` | VIC surface blending (11.2x at 640×480; disabled by default) | ○ |
| Audio | `ryu-audio-dsp` | ClearBuffer / VolumeRamp DSP commands (1.6–8.3x faster) | ● |
| | `ryu-audio-fx` | Biquad filter effects (1.01x parity; disabled by default) | ○ |
| | `ryu-audio-mixer` | Multi-voice mix ramp (0.26x on 240 samples; disabled by default) | ○ |
| | `ryu-audio-resampler` | ADPCM decode (2.24x) & large resample ≥ 2048 samples | ● |
| Memory | `ryu-memory-pagetable` | 48-bit guest virtual address page table (1.15x; verified in gameplay) | ● |
| | `ryu-memory-tracking` | Atomic `ConcurrentBitmap` dirty tracking (8.26x on range checks) | ● |
| Kernel / OS | `ryu-kernel-sync` | Address-arbiter wait tables (0.77x; disabled by default) | ○ |
| | `ryu-kernel-scheduler` | Priority-bitmask thread scheduler (1.65x micro; disabled by default) | ○ |
| | `ryu-ipc-parser` | Horizon OS CMIF/TIPC IPC message parse/serialize (4.53x faster) | ● |
| | `ryu-surfaceflinger-queue` | Binder `Parcel` read/write primitives (4.68x micro; disabled by default) | ○ |
| Storage | `ryu-storage-fs` | PFS0 header fast verify (1.46x faster) | ● |
| | `ryu-romfs-indexer` | RomFS path lookup for modded games (7.99x faster) | ● |
| JIT | `ryu-jit-regalloc` | AVX2 `BitMap.Set`/`Clear` helpers ≥ 32 words (21.0x at 128 words) | ● |
| Input | `ryu-motion-fusion` | Mahony IMU sensor fusion (1.31x via unmanaged pointer) | ● |
| Common | `ryu-common-hash` | xxHash3-128 for `Hash128` (3.0–13.3x faster) | ● |

## Benchmarks

Measured on an Intel Core Ultra 7 256V, Fedora 44, rustc 1.99.1, Criterion
0.5.1, on 2026-11-10. These are a sample; all 121 results, the method and the
caveats are in [`docs/BENCHMARKS.md`](docs/BENCHMARKS.md).

| Benchmark | Input | Time | Throughput |
| :--- | :--- | ---: | ---: |
| `texture_bcn/bc1` | 1920×1080 | 1.69 ms | 4.58 GiB/s |
| `texture_bcn/bc7` | 1920×1080 | 13.3 ms | 593 MiB/s |
| `tegra_swizzle/deswizzle_seq` | RGBA8 1920×1080 | 521 µs | 14.8 GiB/s |
| `memory_pagetable/read/random_256MiB` | 4096 random lookups | 4.24 µs | 967 M lookups/s |
| `gpu_gpfifo/parse_pushbuffer_chunk` | ~50k methods | 44.5 µs | 1.12 G methods/s |
| `audio_mixer/mix_batch` | 128 voices × 240 samples | 2.47 µs | 12.5 G samples/s |
| `maxwell_state/scan_changes` (AVX2) | 14 KiB register file | 132 ns | 101 GiB/s |
| `maxwell_state/scan_changes_scalar` | 14 KiB register file | 1.14 µs | 11.7 GiB/s |
| `shader_cache/crc32` | 64 KiB | 29.5 µs | 2.07 GiB/s |
| `storage_fs/aes_ctr_decrypt` | 1 MiB | 422 µs | 2.32 GiB/s |

These Criterion numbers measure the Rust crates in isolation; the `.NET 10`
C# vs Rust same-input parity/speedup comparisons and counterbalanced ABBA
emulator benchmarks live in the [Crates](#crates) table above and
[`docs/PERFORMANCE_RESEARCH.md`](docs/PERFORMANCE_RESEARCH.md).

## Download

Each [GitHub release](https://github.com/Bang-Raf/Ryurust/releases) includes
builds of Ryubing with the Ryurust libraries enabled:

- **Linux x64**: `ryurust-<version>-ryubing-<version>-linux_x64.tar.xz`.
  Extract it and run `./Ryujinx.sh`.
- **Windows x64**: `ryurust-<version>-ryubing-<version>-win_x64.zip`. Extract
  it and run `Ryujinx.exe`. It needs no .NET or Visual C++ runtime install.

You need your own legally dumped firmware, keys and games; none are
included. Step-by-step instructions are under [Installation](#installation);
how the packages are built is described in
[`docs/RELEASING.md`](docs/RELEASING.md).

The Linux package is also published to GitHub Packages as
[`ghcr.io/bang-raf/ryurust`](https://github.com/Bang-Raf/Ryurust/pkgs/container/ryurust).
It's an OCI artifact holding the release `.tar.xz` and its `.sha256`, not a
runnable container image. Pull it with [ORAS](https://oras.land):

```bash
oras pull ghcr.io/bang-raf/ryurust:0.4.0
sha256sum -c ryurust-0.4.0-ryubing-1.3.352-linux_x64.tar.xz.sha256
```

## Installation

The packages are experimental, unofficial builds of Ryubing 1.3.352. Report
problems to this repository's [issue tracker](https://github.com/Bang-Raf/Ryurust/issues),
not to the Ryubing project, and attach the log.

**Requirements:**

- An x86_64 (64-bit) CPU and a GPU with an up-to-date Vulkan driver.
- Linux x86_64, or Windows 10 version 2004 (build 19041) or later.
- Your own `prod.keys`, firmware and games. None are included.

Neither package needs .NET installed.

### Linux

1. From the [latest release](https://github.com/Bang-Raf/Ryurust/releases/latest),
   download `ryurust-<version>-ryubing-1.3.352-linux_x64.tar.xz` and its
   `.sha256` file.
2. Check the download and extract it:

   ```bash
   sha256sum -c ryurust-*-linux_x64.tar.xz.sha256
   ```

   ```bash
   tar -xJf ryurust-*-linux_x64.tar.xz
   ```

3. Start it:

   ```bash
   cd ryurust-*-linux_x64 && ./Ryujinx.sh
   ```

Emulator data (keys, firmware, saves, settings, logs) is kept in
`~/.config/Ryujinx/`.

### Windows

1. From the [latest release](https://github.com/Bang-Raf/Ryurust/releases/latest),
   download `ryurust-<version>-ryubing-1.3.352-win_x64.zip` and its `.sha256`
   file.
2. Optionally, check the download in PowerShell. The hash must match the
   `.sha256` file:

   ```powershell
   Get-FileHash .\ryurust-*-win_x64.zip -Algorithm SHA256
   ```

3. Extract the zip to an ordinary folder, for example `C:\Games\Ryurust\`.
   Ryubing refuses to run from `Program Files`, the `Downloads` folder or a
   OneDrive folder.
4. Start `Ryujinx.exe` as a normal user. Ryubing refuses to run as
   Administrator and only shows a warning.
5. If Windows shows "Windows protected your PC" (SmartScreen), click
   **More info**, then **Run anyway**. The executable isn't code-signed.
   Neither the .NET runtime nor the Visual C++ runtime needs installing.

Emulator data is kept in `%APPDATA%\Ryujinx\`.

### First setup (both systems)

1. **Keys:** **Actions → Install Keys → KEYS...** and pick your `prod.keys`.
2. **Firmware:** **Actions → Install Firmware → XCI or ZIP...** and pick your
   firmware dump.
3. **Games:** **Options → Settings → Interface → Game Directories → Add**,
   and add the folder that holds your games.

**Portable mode (optional):** create an empty folder named `portable` next to
`Ryujinx.exe` / `Ryujinx.sh`. All emulator data is then kept in that folder
instead of `~/.config/Ryujinx/` or `%APPDATA%\Ryujinx\`.

### Check and control which Rust libraries are used

Open the newest log (**File → Open Logs Folder**) and look for lines starting
with `Ryurust:`. Each library logs one line the first time the emulator uses
it, so most appear only once a game is running:

- `Ryurust: using native ryu_audio_dsp 1.0 from …`: the Rust code is in use.
- `Ryurust: ryu_… not found, using the C# implementation`: that library is
  missing, so the original C# code runs.
- Runtime environment controls:
  - `RYURUST_MODE=optimal|all|off` (`optimal` is default, matching `ACTIVE_LIBS`;
    `off` forces pure C# fallback for in-process A/B testing; `all` enables all
    31 wired crates if shipped from `ALL_LIBS`).
  - `RYURUST_DISABLE=lib1,lib2`: disable specific native libraries.
  - `RYURUST_STATS=1`: print per-library call/fallback counters at exit.

To turn one subsystem off permanently without env vars, delete its library from
`lib/` (`libryu_*.so` on Linux, `ryu_*.dll` on Windows). The emulator then uses
the original C# code for it.

### Uninstall

Delete the extracted folder. To remove keys, firmware, saves and settings as
well, delete `~/.config/Ryujinx/` (Linux) or `%APPDATA%\Ryujinx\` (Windows).
This also deletes your save games.

## Building the crates

Requirements: Rust stable (tested with 1.99.1), x86_64 Linux.

```bash
git clone git@github.com:Bang-Raf/Ryurust.git
cd Ryurust
cargo build --workspace --release      # target/release/libryu_*.so
cargo test --workspace
cargo bench -p ryurust-bench           # full benchmark suite
```

To use a library from Ryubing, copy `target/release/libryu_<name>.so` next to
the Ryubing executable and add the matching wrapper from
[`bindings/csharp/`](bindings/csharp). See
[`bindings/README.md`](bindings/README.md).

## Documentation

| Document | Contents |
| :--- | :--- |
| [`docs/DEVELOPMENT.md`](docs/DEVELOPMENT.md) | Layout, crate conventions, SIMD and `unsafe` rules, testing, benchmarking, testing inside Ryubing |
| [`docs/BENCHMARKS.md`](docs/BENCHMARKS.md) | All benchmark results, test machine, method, how to reproduce |
| [`docs/KNOWN_ISSUES.md`](docs/KNOWN_ISSUES.md) | Crashes, incorrect results and unfinished crates |
| [`docs/RELEASING.md`](docs/RELEASING.md) | How the Ryubing + Ryurust package is built and released |
| [`bindings/README.md`](bindings/README.md) | C# wrappers and how they load |
| [`CONTRIBUTING.md`](CONTRIBUTING.md) | How to contribute and the pull-request process |
| [`CREDITS.md`](CREDITS.md) | Upstream project, authors, dependencies |

## Contributing

Contributions are welcome. In short:

1. Open or pick an issue.
2. Fork, then branch from `main` as `feat/…`, `fix/…`, `perf/…`, `refactor/…`,
   `docs/…`, `test/…` or `ci/…`.
3. Commit using [Conventional Commits](https://www.conventionalcommits.org/),
   scoped by crate: `fix(texture-astc): bound color value count`.
4. Before pushing, run `scripts/verify-quality-gate.sh` (or at minimum
   `cargo fmt`, `cargo clippy -- -D warnings`, `cargo test` and
   `cargo bench -- --test`).
5. Open a PR against `main` and fill in the template. Performance PRs must
   include before/after Criterion output.
6. One maintainer approval and green CI are required; PRs are squash-merged.

The full process is in [`CONTRIBUTING.md`](CONTRIBUTING.md).
[`docs/KNOWN_ISSUES.md`](docs/KNOWN_ISSUES.md) is a good place to find a first
task.

## Credits

Ryurust is a fork of work from the open-source Ryujinx project.

- **[Ryujinx](https://git.ryujinx.app/projects/Ryubing)**, created by
  **gdkchan** and developed by the Ryujinx Team and Contributors, and its
  continuation **Ryubing**, maintained by the Ryubing community. Every crate
  here reimplements a subsystem from the Ryujinx C# source, which defines the
  behavior these crates must match.
- **Rust rewrite**: R. Abdullah Hammami ([@Bang-Raf](https://github.com/Bang-Raf)).
- Third-party crates: `twox-hash`, `rayon`, `bumpalo`, `lz4_flex`, `zstd`,
  RustCrypto `aes`/`ctr`/`cipher`, and `criterion` for benchmarks.

Full credits are in [`CREDITS.md`](CREDITS.md).

## License

[MIT](LICENSE). Copyright (c) 2026 Raden Abdullah Hammami, and copyright (c)
Ryujinx Team and Contributors for the upstream work this is derived from.

Ryurust is not affiliated with or endorsed by Nintendo. It contains no
Nintendo code, keys or firmware; you must supply your own legally dumped
games and keys to use Ryubing.
