# Ryubing + Ryurust

This is a build of the [Ryubing](https://git.ryujinx.app/projects/Ryubing)
Nintendo Switch emulator (Canary 1.3.352) with the
[Ryurust](https://github.com/Bang-Raf/Ryurust) native libraries integrated.

It is an **unofficial, experimental** build. Report problems to the Ryurust
issue tracker, not to the Ryubing project.

## What's different from upstream Ryubing

- All 31 safe Ryurust crates are wired into Ryubing behind `Native*.IsAvailable`
  guards (`ryu-shader-transpiler` remains un-wired as an incomplete SPIR-V
  prototype).
- `lib/` ships the **23 verified optimal libraries** listed in
  `integration/ryubing/ACTIVE_LIBS` (`libryu_*.so` on Linux, `ryu_*.dll` on
  Windows): texture codecs (`ryu_texture_astc`, `ryu_texture_bcn`,
  `ryu_tegra_swizzle`, `ryu_pixel_converter`), GPU/video/cache
  (`ryu_gpu_gpfifo`, `ryu_maxwell_state`, `ryu_buffer_diff`,
  `ryu_interval_tree`, `ryu_shader_cache`, `ryu_video_nvdec`, `ryu_video_vic`),
  audio (`ryu_audio_dsp`, `ryu_audio_resampler`), memory/kernel/OS
  (`ryu_memory_pagetable`, `ryu_memory_tracking`, `ryu_kernel_scheduler`,
  `ryu_ipc_parser`, `ryu_surfaceflinger_queue`), and JIT/input/storage/hashing
  (`ryu_jit_regalloc`, `ryu_motion_fusion`, `ryu_romfs_indexer`,
  `ryu_storage_fs`, `ryu_common_hash`).
- 8 measured-slower or parity-neutral crates (`ryu_audio_fx`,
  `ryu_audio_mixer`, `ryu_gal_queue`, `ryu_host1x_syncpoint`,
  `ryu_kernel_sync`, `ryu_tegra_mme`, `ryu_texture_matcher`,
  `ryu_vulkan_descriptors`) remain wired behind `DefaultOptimal = false` for A/B
  testing and are excluded from default builds (`RYURUST_MODE=optimal`).
- **Runtime A/B controls**:
  - `RYURUST_MODE=optimal` (default): enables only the 23 verified optimal libs.
  - `RYURUST_MODE=all`: enables all 31 wired libraries present in `lib/` (build
    with `ALL_LIBS` to include the 8 disabled-by-default libraries).
  - `RYURUST_MODE=off`: forces all 31 subsystems onto upstream C#.
  - `RYURUST_DISABLE=lib1,lib2`: disables specific libraries for ablation.
  - `RYURUST_STATS=1`: dumps per-library call and fallback counters at exit.
- Every wrapper falls back automatically to upstream C# if its library is
  missing, incompatible, or disabled.
- The auto-updater is compiled out, so this build never replaces itself with
  upstream Ryubing.

Known limitations are listed in Ryurust's `docs/KNOWN_ISSUES.md`.

## Run

Linux x64:

```bash
tar -xJf ryurust-*-linux_x64.tar.xz
cd ryurust-*-linux_x64
./Ryujinx.sh
```

Windows x64: extract `ryurust-*-win_x64.zip` and run `Ryujinx.exe`. The
build is self-contained; it needs no .NET or Visual C++ runtime install.

You need your own legally dumped firmware, `prod.keys` and games. None are
included.

## Licenses

- Ryubing / Ryujinx: MIT, see `LICENSE-Ryujinx.txt`.
- Ryurust: MIT, see `LICENSE-Ryurust.txt`.
- Credits and third-party components: `CREDITS.md`.

Not affiliated with or endorsed by Nintendo.
