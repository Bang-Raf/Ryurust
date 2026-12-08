# Releasing

A release ships three things:

1. The Rust crates at a tagged version (`vX.Y.Z`).
2. A Linux x64 build of Ryubing with those crates enabled, packaged as
   `ryurust-X.Y.Z-ryubing-<ryubing-version>-linux_x64.tar.xz` plus a
   `.sha256` file.
3. The same for Windows x64:
   `ryurust-X.Y.Z-ryubing-<ryubing-version>-win_x64.zip` plus a `.sha256`.
   This one is built by CI (see "Windows package" below).

## How the Ryubing build is made

Ryurust doesn't fork the whole Ryubing repository. Instead:

- [`integration/ryubing/BASE`](../integration/ryubing/BASE) pins the upstream
  Ryubing tag and commit (currently `Canary-1.3.352`, `a61a426`).
- [`integration/ryubing/ryurust-integration.patch`](../integration/ryubing/ryurust-integration.patch)
  holds every C# change: all 32 `Native*.cs` wrappers plus `RyurustRuntime.cs`
  (identical to `bindings/csharp/`) and the 31 live-wired call sites, each
  guarded by `IsAvailable` with the original C# code as fallback
  (`ryu-shader-transpiler` remains un-wired).
- [`integration/ryubing/ACTIVE_LIBS`](../integration/ryubing/ACTIVE_LIBS)
  lists the 19 verified optimal libraries built and shipped in `lib/` by
  default (while [`integration/ryubing/ALL_LIBS`](../integration/ryubing/ALL_LIBS)
  lists all 31 safe wired libraries for `RYURUST_MODE=all` experimentation;
  regressive/neutral and prototype crates are excluded from release packages).
- [`scripts/package-linux.sh`](../scripts/package-linux.sh) clones that tag,
  checks the commit, applies the patch, builds those active crates and Ryubing,
  checks their exports with `--libs-file integration/ryubing/ACTIVE_LIBS`, and
  packs the result.

The Ryubing build is made the same way as upstream's release workflow
(`dotnet publish -c Release -r linux-x64 --self-contained -p:DebugType=embedded`),
with two differences:

- `-p:Version=<ryubing>-ryurust.<version>`, so the version shows it's a
  Ryurust build.
- `-p:ExtraDefineConstants=DISABLE_UPDATER`: the updater is compiled out so
  the build can't replace itself with upstream Ryubing.

The `.so` files go in `lib/`, one of the paths the wrappers probe. The package
also contains both MIT licenses, `CREDITS.md`, and a short README
([`integration/ryubing/RELEASE-README.md`](../integration/ryubing/RELEASE-README.md)).

The script refuses to package `*.keys`, NCA/NSP/XCI/NRO files, or `portable/`
and `bis/` directories. Never build a release from a directory you've used to
play games.

## Requirements

- Rust stable.
- .NET SDK matching Ryubing's `global.json` (10.0.301 or a later 10.0 feature
  band). A user-local install works:
  `./dotnet-install.sh --channel 10.0 --install-dir ~/.dotnet`.
- `git`, `tar`, `xz`, `python3` (for `scripts/check-exports.py` and test staging),
  network access to `git.ryujinx.app` and NuGet.
- [`oras`](https://oras.land) CLI (in `PATH` or `~/.local/bin/oras`) for
  pulling and verifying GHCR release artifacts in Step 6.

## Steps

1. Make sure `main` is green: run the full non-regression gate (`scripts/verify-quality-gate.sh`, which checks `fmt`, `clippy`, `cargo test --workspace`, `cargo bench -- --test`, pristine `ryurust-integration.patch` application, `bindings/csharp` byte-sync, `check-exports.py`, and `.NET 10` `RyurustBench` parity + active speedup > `1.0x`), plus `scripts/compare-against-stable.sh <candidate> <rom> --baseline 0.3.0` when promoting from `pre-release` to stable.
2. Bump `version` in the crates you changed, and update
   `docs/KNOWN_ISSUES.md` and `docs/BENCHMARKS.md` if needed.
3. Build the release archive (or pass `--build` to `setup-local-testing.sh` in
   Step 4 to build and stage in one step):

   ```bash
   export PATH="$HOME/.dotnet:$PATH"
   scripts/package-linux.sh 0.1.0
   ```

   Output: `dist/ryurust-0.1.0-ryubing-1.3.352-linux_x64.tar.xz` and its
   `.sha256`.
4. Stage and smoke-test the **local pre-release** package in the isolated
   `../testing/pre-release/<version>/` lane (never overlapping with an already
   tagged/published release; add `--build` if you skipped Step 3):

   ```bash
   export PATH="$HOME/.local/bin:$HOME/.dotnet:$PATH"
   scripts/setup-local-testing.sh 0.1.0
   ```

   `setup-local-testing.sh` builds if needed via `package-linux.sh`, verifies
   `.sha256`, rejects any version that already exists as a `v<version>` git tag
   or GHCR OCI package, extracts into `../testing/pre-release/<version>/`, and
   checks all active FFI exports.
   - To keep emulator files isolated during smoke tests, either create
     `portable/` next to `Ryujinx.sh` (and remove it afterward) or launch
     `./Ryujinx.sh --root-data-dir <temp-dir>`, then check `Logs/` shows
     `<ryubing>-ryurust.<version>` with no errors.
   - Load a game with your own keys and firmware and play for a few minutes.
5. Tag and publish:

   ```bash
   git tag -a v0.1.0 -m "Ryurust 0.1.0"
   git push origin v0.1.0
   gh release create v0.1.0 dist/ryurust-0.1.0-*.tar.xz dist/ryurust-0.1.0-*.sha256 \
       --title "Ryurust 0.1.0" --notes-file <notes>
   ```

   Publishing the release triggers
   [`publish-package.yml`](../.github/workflows/publish-package.yml), which
   downloads the release assets, checks the SHA-256, and pushes them to
   `ghcr.io/<owner>/ryurust:<version>` as an OCI artifact. Non-pre-releases
   are also tagged `latest`. To publish an existing release by hand:

   ```bash
   gh workflow run publish-package.yml -f tag=v0.1.0 -f latest=false
   ```

   Publishing the release also triggers
   [`windows.yml`](../.github/workflows/windows.yml), which builds the
   Windows package and attaches it to the release.
6. Verify the **post-release** artifact directly from GHCR in the isolated
   `../testing/post-release/<version>/` lane once `publish-package.yml` is green:

   ```bash
   scripts/setup-post-release-testing.sh 0.1.0
   ```

   This runs `oras pull ghcr.io/bang-raf/ryurust:<version>`, verifies both
   `.sha256` and the OCI `application/x-xz` layer digest via
   `oras manifest fetch`, extracts into `../testing/post-release/<version>/`,
   and runs `check-exports.py`.

## Windows package

[`scripts/package-windows.sh`](../scripts/package-windows.sh) does the same as
the Linux script for `win-x64`. The Rust DLLs are built for
`x86_64-pc-windows-msvc` with `-C target-feature=+crt-static`, so they don't
depend on the Visual C++ redistributable; that needs the MSVC toolchain, so the
script runs on Windows (Git Bash). The .NET part cross-publishes from Linux, as
upstream's release workflow does; to build on Linux, put DLLs built on Windows
in a directory and set `RYURUST_DLL_DIR` to it.

[`windows.yml`](../.github/workflows/windows.yml) runs the Rust tests and the
bench smoke test on Windows for every push and pull request. On a published
release, or when run by hand, it also builds the package and checks it:

- [`scripts/check-exports.py`](../scripts/check-exports.py) loads each active
  DLL (`--libs-file integration/ryubing/ACTIVE_LIBS`) and checks each export the
  C# wrappers look up. A DLL that needs a runtime the machine lacks fails to load
  here.
- `Ryujinx.exe` is started in portable mode for 30 seconds. GitHub's Windows
  runners run as Administrator, which Ryubing refuses: it shows a blocking
  "not intended to be run as administrator" message box before its logger
  starts. Under an admin account that box, titled `Ryujinx <version>`, is the
  expected result. It shows the exe and its bundled runtime start and carry the
  Ryurust version, but it doesn't get as far as the emulator itself. Run as a
  normal user, the app must write a startup log with the version string and no
  errors. Test a Windows build on a real Windows machine before releasing it.

The package is uploaded as a workflow artifact. To build one without a
release:

```bash
gh workflow run windows.yml -f version=0.1.2
gh run download <run-id> -n ryurust-win_x64
```

## Updating the Ryubing base

1. Rebase the integration branch onto the new upstream tag and resolve
   conflicts.
2. Regenerate the patch:
   `git -C build/ryubing-src add -N Directory.Build.props distribution src && git -C build/ryubing-src diff -- Directory.Build.props distribution src > integration/ryubing/ryurust-integration.patch`.
3. Update `integration/ryubing/BASE`.
4. Build and smoke-test as above.
