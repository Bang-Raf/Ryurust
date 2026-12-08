#!/usr/bin/env bash
# Mandatory non-regression quality gate for Ryurust changes.
#
# Runs:
#   1. cargo fmt --all -- --check & cargo clippy --workspace --all-targets -- -D warnings
#   2. cargo test --workspace & cargo bench -p ryurust-bench -- --test
#   3. Pristine Ryubing base checkout patch apply + bindings/csharp byte-sync check
#   4. Workspace release build + full FFI exports audit (check-exports.py on ALL_LIBS)
#   5. .NET 10 RyurustBench parity, bugfix regression, and active speedup > 1.0x check
#
# Usage:
#   scripts/verify-quality-gate.sh [--ci]

set -euo pipefail

CI_MODE=0
while [ "$#" -gt 0 ]; do
    case "$1" in
        --ci)
            CI_MODE=1
            shift
            ;;
        -h|--help)
            echo "usage: $0 [--ci]" >&2
            exit 0
            ;;
        *)
            echo "error: unknown option: $1" >&2
            exit 1
            ;;
    esac
done

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
INTEGRATION="$ROOT/integration/ryubing"
PATCH="$INTEGRATION/ryurust-integration.patch"
BUILD="$ROOT/build"
SRC="$BUILD/ryubing-src"

# shellcheck source=../integration/ryubing/BASE
source "$INTEGRATION/BASE"

TMP_WT=""
TMP_JSON="$(mktemp "${TMPDIR:-/tmp}/ryurust-bench.XXXXXX")"
TMP_OPT_JSON="$(mktemp "${TMPDIR:-/tmp}/ryurust-bench-opt.XXXXXX")"

cleanup() {
    if [ -n "$TMP_WT" ] && [ -d "$SRC/.git" ]; then
        git -C "$SRC" worktree remove --force "$TMP_WT" >/dev/null 2>&1 || true
        git -C "$SRC" worktree prune >/dev/null 2>&1 || true
    fi
    if [ -n "$TMP_WT" ]; then
        python3 -c 'import shutil, sys; [shutil.rmtree(p, ignore_errors=True) for p in sys.argv[1:]]' "$TMP_WT"
    fi
    rm -f "$TMP_JSON" "$TMP_OPT_JSON"
}
trap cleanup EXIT
trap 'cleanup; exit 130' INT
trap 'cleanup; exit 143' TERM

echo "==> [Gate 1/5] Rust formatting and clippy lints"
cargo fmt --manifest-path "$ROOT/Cargo.toml" --all -- --check
cargo clippy --manifest-path "$ROOT/Cargo.toml" --workspace --all-targets -- -D warnings

echo "==> [Gate 2/5] Rust workspace tests and Criterion smoke checks"
cargo test --manifest-path "$ROOT/Cargo.toml" --workspace
cargo bench --manifest-path "$ROOT/Cargo.toml" -p ryurust-bench -- --test

echo "==> [Gate 3/5] Pristine integration patch and C# binding sync check"
grep -q '^diff --git a/Directory\.Build\.props ' "$PATCH" || {
    echo "error: $PATCH is missing Directory.Build.props hunk" >&2
    exit 1
}
grep -q '^diff --git a/distribution/linux/Ryujinx\.sh ' "$PATCH" || {
    echo "error: $PATCH is missing distribution/linux/Ryujinx.sh hunk" >&2
    exit 1
}
NEW_FILES_COUNT="$(grep -c '^new file mode' "$PATCH" || true)"
if [ "$NEW_FILES_COUNT" -lt 33 ]; then
    echo "error: $PATCH contains only $NEW_FILES_COUNT new file hunks (expected >= 33)" >&2
    exit 1
fi

if [ "$CI_MODE" -eq 1 ] && [ ! -d "$SRC/.git" ]; then
    mkdir -p "$BUILD"
    git -c core.autocrlf=false clone --depth 1 --branch "$RYUBING_TAG" "$RYUBING_REPO" "$SRC"
    actual="$(git -C "$SRC" rev-parse HEAD)"
    if [ "$actual" != "$RYUBING_COMMIT" ]; then
        echo "error: $SRC is at $actual, expected $RYUBING_COMMIT ($RYUBING_TAG)" >&2
        exit 1
    fi
    git -C "$SRC" apply "$PATCH"
    VERIFY_TREE="$SRC"
else
    if [ ! -d "$SRC/.git" ]; then
        echo "error: $SRC is missing; run package-linux.sh or clone $RYUBING_TAG first" >&2
        exit 1
    fi
    actual="$(git -C "$SRC" rev-parse HEAD)"
    if [ "$actual" != "$RYUBING_COMMIT" ]; then
        echo "error: $SRC is at $actual, expected $RYUBING_COMMIT ($RYUBING_TAG)" >&2
        exit 1
    fi
    TMP_WT="$(mktemp -d "${TMPDIR:-/tmp}/ryurust-patch-check.XXXXXX")"
    git -C "$SRC" worktree add --detach "$TMP_WT" "$RYUBING_COMMIT" >/dev/null
    git -C "$TMP_WT" apply "$PATCH"
    VERIFY_TREE="$TMP_WT"

    if [ "$CI_MODE" -eq 0 ]; then
        # Verify local ryubing-src working tree matches ryurust-integration.patch cleanly
        # without being sensitive to user gitconfig formatting overrides.
        git -C "$SRC" add -N Directory.Build.props distribution/ src/
        if ! diff -u "$PATCH" <(
            git -C "$SRC" \
                -c core.abbrev=7 \
                -c diff.mnemonicPrefix=false \
                -c diff.noprefix=false \
                -c diff.algorithm=myers \
                diff -- Directory.Build.props distribution/ src/
        ) >/dev/null; then
            echo "error: $SRC has local changes not exported to $PATCH" >&2
            exit 1
        fi
    fi
fi

python3 - "$ROOT/bindings/csharp" "$VERIFY_TREE" <<'PY'
import filecmp, glob, os, sys

bindings_dir, verify_tree = sys.argv[1], sys.argv[2]
src_root = os.path.join(verify_tree, "src")

for cs_path in sorted(glob.glob(os.path.join(bindings_dir, "*.cs"))):
    name = os.path.basename(cs_path)
    matches = [
        p for p in glob.glob(os.path.join(src_root, "**", name), recursive=True)
        if "/obj/" not in p and "/bin/" not in p and "\\obj\\" not in p and "\\bin\\" not in p
    ]
    if not matches:
        raise SystemExit(f"error: binding {name} missing in patched Ryubing tree ({src_root})")
    for match in matches:
        if not filecmp.cmp(cs_path, match, shallow=False):
            raise SystemExit(f"error: binding {name} differs between {cs_path} and {match}")

props_path = os.path.join(verify_tree, "Directory.Build.props")
with open(props_path, "r", encoding="utf-8") as f:
    props = f.read()
if "RyurustBench" not in props:
    raise SystemExit(f"error: InternalsVisibleTo(RyurustBench) missing in {props_path}")

print("Verified pristine patch apply, bindings byte-sync, and Directory.Build.props")
PY

sh -n "$VERIFY_TREE/distribution/linux/Ryujinx.sh"

echo "==> [Gate 4/5] Workspace release build and FFI export check"
cargo build --manifest-path "$ROOT/Cargo.toml" --workspace --release
python3 "$ROOT/scripts/check-exports.py" \
    "$ROOT/target/release" \
    "$ROOT/bindings/csharp" \
    --libs-file "$INTEGRATION/ALL_LIBS"

echo "==> [Gate 5/5] .NET 10 RyurustBench parity and regression suite"
dotnet restore "$ROOT/benches/csharp-bench/RyurustBench.csproj" --configfile "$ROOT/benches/csharp-bench/nuget.config"
dotnet run --no-restore --project "$ROOT/benches/csharp-bench/RyurustBench.csproj" -c Release -- --mode all --json "$TMP_JSON"

if [ "$CI_MODE" -eq 0 ]; then
    echo "==> [Gate 5b/5] Verifying RYURUST_MODE=optimal across all active crates & guards (no < 0.90x false positives)"
    OPT_CRATES="$(awk -F'#' '{gsub(/[[:space:]]/, "", $1); if ($1 != "") {gsub(/_/, "-", $1); printf "%s,", $1}}' "$INTEGRATION/ACTIVE_LIBS")ryu-gameplay-fixes"
    dotnet run --no-restore --project "$ROOT/benches/csharp-bench/RyurustBench.csproj" -c Release -- \
        --mode optimal \
        --crate "$OPT_CRATES" \
        --json "$TMP_OPT_JSON"

    python3 - "$TMP_OPT_JSON" "$INTEGRATION/ACTIVE_LIBS" <<'PY'
import json, sys

with open(sys.argv[1], "r", encoding="utf-8") as f:
    rows = json.load(f)

active_crates = []
with open(sys.argv[2], "r", encoding="utf-8") as f:
    for line in f:
        line = line.split("#", 1)[0].strip()
        if line:
            active_crates.append(line.replace("_", "-"))

by_crate = {}
failures = []
for r in rows:
    by_crate.setdefault(r["crate"], []).append(r)
    if not r["parity"]:
        failures.append(f"[optimal] {r['crate']} :: {r['case']} failed parity ({r['note']})")
    sp = r["speedup"]
    # Thresholded paths that fall back cleanly in Optimal mode must not regress below 0.90x;
    # every active crate must also keep at least one case with > 1.05x speedup in Optimal mode.
    if r["crate"] != "ryu-gameplay-fixes" and r["csharpNs"] > 0 and r["rustNs"] > 0 and sp < 0.90:
        failures.append(f"[optimal] {r['crate']} :: {r['case']} regressed to {sp:.2f}x (< 0.90x)")

for crate in active_crates:
    cases = by_crate.get(crate, [])
    if not cases:
        failures.append(f"[optimal] active crate {crate} missing from Optimal run")
        continue
    best = max(c["speedup"] for c in cases)
    if best <= 1.05:
        failures.append(f"[optimal] active crate {crate} best speedup {best:.2f}x <= 1.05x")

if failures:
    for msg in failures:
        print(f"GATE FAILURE: {msg}", file=sys.stderr)
    raise SystemExit(1)

print(f"Verified RYURUST_MODE=optimal across {len(active_crates)} active crates + gameplay guards with zero regressions (< 0.90x)")
PY
fi

python3 - "$TMP_JSON" "$INTEGRATION/ACTIVE_LIBS" "$CI_MODE" <<'PY'
import json, sys

json_path, libs_path, ci_mode = sys.argv[1], sys.argv[2], int(sys.argv[3])
with open(json_path, "r", encoding="utf-8") as f:
    rows = json.load(f)

active_crates = []
with open(libs_path, "r", encoding="utf-8") as f:
    for line in f:
        line = line.split("#", 1)[0].strip()
        if line:
            active_crates.append(line.replace("_", "-"))

by_crate = {}
for r in rows:
    by_crate.setdefault(r["crate"], []).append(r)

failures = []
for r in rows:
    if not r["parity"] and r["crate"] != "ryu-shader-transpiler":
        failures.append(f"{r['crate']} :: {r['case']} failed parity ({r['note']})")

for crate in active_crates:
    cases = by_crate.get(crate, [])
    if not cases:
        failures.append(f"active crate {crate} has no RyurustBench cases")
        continue
    if ci_mode == 0:
        best = max(c["speedup"] for c in cases)
        if best <= 1.0:
            failures.append(f"active crate {crate} best speedup {best:.2f}x <= 1.0x")

if failures:
    for msg in failures:
        print(f"GATE FAILURE: {msg}", file=sys.stderr)
    raise SystemExit(1)

if ci_mode == 0:
    print(f"Verified {len(active_crates)} active crates meet parity and speedup > 1.0x")
else:
    print(f"Verified {len(active_crates)} active crates meet parity in CI mode")
PY

echo "==> All 5 Ryurust quality gates PASSED"
