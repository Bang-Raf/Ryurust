#!/usr/bin/env bash
# Counterbalanced ABBA headless gameplay comparator against the official stable release.
#
# Measures both baseline (testing/post-release/<baseline>) and candidate
# (testing/pre-release/<candidate>) in the same ABBA session on separate isolated
# profile directories so shader caches never thrash across CodeGenVersions.
#
# Usage:
#   scripts/compare-against-stable.sh <candidate-version> <rom-path> [--baseline <version>] [--frames <N>]

set -euo pipefail

usage() {
    echo "usage: $0 <candidate-version> <rom-path> [--baseline <version>] [--frames <N>]" >&2
    exit 1
}

BASELINE_VER="0.3.0"
FRAMES=120
POSITIONAL=()

while [ "$#" -gt 0 ]; do
    case "$1" in
        --baseline)
            [ "$#" -ge 2 ] || usage
            BASELINE_VER="${2#v}"
            shift 2
            ;;
        --frames)
            [ "$#" -ge 2 ] || usage
            FRAMES="$2"
            shift 2
            ;;
        -h|--help)
            usage
            ;;
        --)
            shift
            POSITIONAL+=("$@")
            break
            ;;
        -*)
            echo "error: unknown option: $1" >&2
            usage
            ;;
        *)
            POSITIONAL+=("$1")
            shift
            ;;
    esac
done

[ "${#POSITIONAL[@]}" -eq 2 ] || usage
CANDIDATE_VER="${POSITIONAL[0]#v}"
ROM_PATH="${POSITIONAL[1]}"

for v in "$CANDIDATE_VER" "$BASELINE_VER"; do
    if [[ ! "$v" =~ ^[A-Za-z0-9][A-Za-z0-9._+-]*$ ]] || [[ "$v" == *".."* ]]; then
        echo "error: invalid version '$v'" >&2
        exit 1
    fi
done

if ! [[ "$FRAMES" =~ ^[1-9][0-9]*$ ]]; then
    echo "error: invalid --frames '$FRAMES'" >&2
    exit 1
fi

if [ ! -e "$ROM_PATH" ]; then
    echo "error: ROM path not found: $ROM_PATH" >&2
    exit 1
fi

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
TESTING_ROOT="${RYURUST_TESTING_DIR:-$(cd "$ROOT/.." && pwd)/testing}"
RYU_CONFIG_DIR="${XDG_CONFIG_HOME:-$HOME/.config}/Ryujinx"

find_launcher() {
    local lane="$1"
    local ver="$2"
    local dir="$TESTING_ROOT/$lane/$ver"
    if [ ! -d "$dir" ]; then
        echo "error: missing $lane build directory: $dir" >&2
        exit 1
    fi
    local matches=()
    mapfile -t matches < <(find -L "$dir" -mindepth 2 -maxdepth 2 -type f -name Ryujinx.sh)
    if [ "${#matches[@]}" -ne 1 ]; then
        echo "error: expected 1 Ryujinx.sh under $dir, found ${#matches[@]}" >&2
        exit 1
    fi
    printf '%s\n' "${matches[0]}"
}

BASE_LAUNCHER="$(find_launcher "post-release" "$BASELINE_VER")"
CAND_LAUNCHER="$(find_launcher "pre-release" "$CANDIDATE_VER")"

WORK_DIR="$(mktemp -d "${TMPDIR:-/tmp}/ryurust-abba.XXXXXX")"
BASE_DATA="$WORK_DIR/baseline-data"
CAND_DATA="$WORK_DIR/candidate-data"
KEEP_LOGS=0

cleanup() {
    local rc="$?"
    python3 - "$BASE_DATA" "$CAND_DATA" "$WORK_DIR" "$KEEP_LOGS" <<'PY'
import os, shutil, sys
base_d, cand_d, work_d, keep = sys.argv[1], sys.argv[2], sys.argv[3], int(sys.argv[4])
for d in (base_d, cand_d):
    for link_name in ("system", "bis"):
        p = os.path.join(d, link_name)
        if os.path.islink(p):
            os.unlink(p)
if keep == 0:
    shutil.rmtree(work_d, ignore_errors=True)
PY
    if [ "$KEEP_LOGS" -eq 1 ]; then
        echo "==> Preserved failure logs in $WORK_DIR" >&2
    fi
    return "$rc"
}
trap 'KEEP_LOGS=1; cleanup' ERR
trap 'cleanup' EXIT
trap 'KEEP_LOGS=1; cleanup; exit 130' INT
trap 'KEEP_LOGS=1; cleanup; exit 143' TERM

prepare_data_dir() {
    local dst="$1"
    mkdir -p "$dst"
    local src_cfg="$RYU_CONFIG_DIR/Config.json"
    python3 - "$src_cfg" "$dst/Config.json" <<'PY'
import json, os, sys
src_cfg, dst_cfg = sys.argv[1], sys.argv[2]
cfg = {}
if os.path.isfile(src_cfg):
    with open(src_cfg, "r", encoding="utf-8") as f:
        cfg = json.load(f)
cfg["enable_file_log"] = False
cfg["enable_texture_recompression"] = False
cfg["backend_threading"] = "Auto"
with open(dst_cfg, "w", encoding="utf-8") as f:
    json.dump(cfg, f, indent=2)
PY
    for sub in system bis; do
        if [ -d "$RYU_CONFIG_DIR/$sub" ]; then
            ln -s "$RYU_CONFIG_DIR/$sub" "$dst/$sub"
        fi
    done
}

prepare_data_dir "$BASE_DATA"
prepare_data_dir "$CAND_DATA"

run_sample() {
    local label="$1"
    local launcher="$2"
    local data_dir="$3"
    local frames="$4"
    local out_log="$WORK_DIR/${label}.log"

    echo "==> Running $label ($frames frames)..."
    local rc=0
    if command -v timeout >/dev/null 2>&1; then
        RYURUST_STATS=1 RYURUST_BENCH_FRAMES="$frames" RYURUST_BENCH_TIMEOUT=90 \
            timeout --foreground 120s "$launcher" --no-gui --disable-file-logging --use-main-config \
            --root-data-dir "$data_dir" "$ROM_PATH" > "$out_log" 2>&1 || rc="$?"
    else
        RYURUST_STATS=1 RYURUST_BENCH_FRAMES="$frames" RYURUST_BENCH_TIMEOUT=90 \
            "$launcher" --no-gui --disable-file-logging --use-main-config \
            --root-data-dir "$data_dir" "$ROM_PATH" > "$out_log" 2>&1 || rc="$?"
    fi

    if [ "$rc" -ne 0 ]; then
        echo "error: $label exited with status $rc (see $out_log)" >&2
        tail -n 30 "$out_log" >&2 || true
        KEEP_LOGS=1
        exit "$rc"
    fi
}

# Warm up shader and PPTC caches separately per lane before ABBA measurement.
run_sample "warm_base" "$BASE_LAUNCHER" "$BASE_DATA" 15
run_sample "warm_cand" "$CAND_LAUNCHER" "$CAND_DATA" 15

# Counterbalanced ABBA order.
run_sample "A1" "$BASE_LAUNCHER" "$BASE_DATA" "$FRAMES"
run_sample "B1" "$CAND_LAUNCHER" "$CAND_DATA" "$FRAMES"
run_sample "B2" "$CAND_LAUNCHER" "$CAND_DATA" "$FRAMES"
run_sample "A2" "$BASE_LAUNCHER" "$BASE_DATA" "$FRAMES"

python3 - "$WORK_DIR" "$BASELINE_VER" "$CANDIDATE_VER" <<'PY' || { KEEP_LOGS=1; exit 1; }
import json, re, statistics, sys

work_dir, base_ver, cand_ver = sys.argv[1], sys.argv[2], sys.argv[3]

def parse_run(name):
    path = f"{work_dir}/{name}.log"
    with open(path, "r", encoding="utf-8", errors="replace") as f:
        text = f.read()
    bench = None
    for line in text.splitlines():
        if "RYURUST_BENCH_RESULT:" in line:
            raw = line.split("RYURUST_BENCH_RESULT:", 1)[1].strip()
            bench = json.loads(raw)
    if bench is None:
        raise SystemExit(f"error: missing RYURUST_BENCH_RESULT in {name} ({path})")
    fallbacks = sum(int(m.group(1)) for m in re.finditer(r"fallbacks=\s*(\d+)", text))
    return bench, fallbacks

runs = {k: parse_run(k) for k in ("A1", "B1", "B2", "A2")}

print()
print(f"ABBA Headless Comparison: baseline {base_ver} vs candidate {cand_ver}")
print(f"{'Run':<4} | {'avgFps':>8} | {'1% Low':>8} | {'p95 ms':>8} | {'p99 ms':>8} | {'ttff ms':>10} | {'Fallbacks':>9}")
print("-" * 70)
for name in ("A1", "B1", "B2", "A2"):
    b, fb = runs[name]
    print(f"{name:<4} | {b['avgFps']:8.2f} | {b['onePercentLowFps']:8.2f} | {b['p95FrameMs']:8.3f} | {b['p99FrameMs']:8.3f} | {b['timeToFirstFrameMs']:10.2f} | {fb:9d}")

for name, (b, fb) in runs.items():
    if b.get("timedOut"):
        raise SystemExit(f"FAIL: run {name} timed out")
    if b.get("frames", 0) <= 0 or b.get("avgFps", 0) <= 0:
        raise SystemExit(f"FAIL: run {name} produced zero frames or 0 FPS")
    if fb > 0:
        raise SystemExit(f"FAIL: run {name} recorded {fb} native fallback(s)")

base_fps = statistics.mean([runs["A1"][0]["avgFps"], runs["A2"][0]["avgFps"]])
cand_fps = statistics.mean([runs["B1"][0]["avgFps"], runs["B2"][0]["avgFps"]])
base_1p = statistics.mean([runs["A1"][0]["onePercentLowFps"], runs["A2"][0]["onePercentLowFps"]])
cand_1p = statistics.mean([runs["B1"][0]["onePercentLowFps"], runs["B2"][0]["onePercentLowFps"]])
pct_fps = (cand_fps - base_fps) / base_fps * 100.0
pct_1p = ((cand_1p - base_1p) / base_1p * 100.0) if base_1p > 0 else 0.0

print("-" * 70)
print(f"Mean avgFps: baseline={base_fps:.2f}, candidate={cand_fps:.2f} ({pct_fps:+.2f}%)")
print(f"Mean 1% Low: baseline={base_1p:.2f}, candidate={cand_1p:.2f} ({pct_1p:+.2f}%)")

if cand_fps < 0.95 * base_fps:
    raise SystemExit(f"FAIL: candidate avgFps {cand_fps:.2f} regressed >5% vs baseline {base_fps:.2f}")

print("ABBA VERDICT: PASS (0 timeouts, 0 fallbacks, within non-regression threshold)")
PY
