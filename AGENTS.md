# Ryurust Engineering & Non-Regression Guidelines (`v0.2.0+`)

These rules apply to every human contributor and AI coding agent working on **Ryurust** after the `v0.2.0` stable milestone.

## 1. Immutable Stable Baseline & Testing Lanes

- **Never overwrite `../testing/post-release/0.2.0/`, `../testing/post-release/0.3.0/`, `../testing/post-release/0.4.0/`,** (or any future published `<version>` under `../testing/post-release/`). Those lanes hold the read-only OCI builds pulled directly from `ghcr.io/bang-raf/ryurust:<version>`.
- Always stage unreleased local builds in `../testing/pre-release/<next-version>/` using:
  ```bash
  scripts/setup-local-testing.sh --build <next-version>
  ```
- Only promote a version to tag/release/`post-release` after the non-regression gates below pass.

## 2. Mandatory Pre-Commit & Pre-PR Quality Gate

Run the automated gate before committing or opening a PR:

```bash
scripts/verify-quality-gate.sh
```

CI (`.github/workflows/ci.yml`) runs `scripts/verify-quality-gate.sh --ci` on every push to `main` and every pull request. A change must NOT land if any gate fails:

1. `cargo fmt --all -- --check` and `cargo clippy --workspace --all-targets -- -D warnings`.
2. `cargo test --workspace` and `cargo bench -p ryurust-bench -- --test`.
3. Clean patch application of `integration/ryubing/ryurust-integration.patch` onto the pinned `integration/ryubing/BASE` commit (`Directory.Build.props`, `distribution/linux/Ryujinx.sh`, all `35+` new `Native*.cs` / diagnostic / launcher files, byte-for-byte parity with `bindings/csharp/*.cs`).
   - Always include new files and root build props when regenerating the patch:
     `git -C build/ryubing-src add -N Directory.Build.props distribution/ src/ && git -C build/ryubing-src diff -- Directory.Build.props distribution/ src/ > integration/ryubing/ryurust-integration.patch`.
4. `scripts/check-exports.py` (`--libs-file integration/ryubing/ALL_LIBS`) passing all wired FFI symbols (`322/322` exports) on `target/release`.
5. `RyurustBench` (`100%` parity across all 31 safe crates + `ryu-gameplay-fixes` + every crate in `ACTIVE_LIBS` achieving `speedup > 1.0x` against `.NET 10` C# in the same run).

## 3. Same-Run Counterbalanced Measurement Rule

- Per [`CONTRIBUTING.md`](CONTRIBUTING.md), never add hardcoded "baseline" or "target" numbers to code or docs.
- Measure **C# vs Rust** in the same `RyurustBench` execution (`C#1 -> Rs1 -> Rs2 -> C#2`), and verify end-to-end emulator non-regression against the published `0.3.0` stable build in the same ABBA session on isolated `--root-data-dir` profiles:
  ```bash
  scripts/compare-against-stable.sh <candidate-version> <path-to-rom> --baseline 0.3.0 --frames 120
  ```
- Any optimization must achieve `fallbacks=0`, zero timeouts, and zero `avgFps` regression beyond noise (`< 5%`), while preserving exact C# / GPU rendering parity.

## 4. Cross-Vendor GPU, Audio & Shader Cache Discipline

- **Do not gate cross-OS GPU hardware quirks on Windows-only checks.** Always evaluate Vulkan driver behavior across Linux Mesa (ANV / RADV) as well as Windows (e.g., `GetGatherBiasPrecision` for `Vendor.Intel` / `Vendor.Amd`, `HasPushDescriptorsBug` for Intel Arc / Lunar Lake / Battlemage on both Windows and Linux).
- **Always bump `DiskCacheHostStorage.CodeGenVersion`** whenever shader translation passes change SPIR-V output so stale host shader caches rebuild cleanly from `guest.data` without forcing users to delete their shader collection.
- **Add a deterministic regression check in [`benches/csharp-bench/GameplayBugfixBenches.cs`](benches/csharp-bench/GameplayBugfixBenches.cs)** for every emulator-level C# or FFI integration fix.
- **Host safety defaults:** keep `gamemoderun` enabled by default (`RYURUST_GAMEMODE=0` to opt out) so hybrid CPUs (where only P-cores carry shared L3 cache) keep hot guest JIT and GPU threads on the P-core cluster, and scale `RAYON_NUM_THREADS` down accordingly when GameMode is active (`DefaultRayonThreads` otherwise).
