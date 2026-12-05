#!/usr/bin/env bash
# Pull and verify a published Ryurust Linux release from GHCR into testing/post-release/<version>/.
#
# Usage:
#   scripts/setup-post-release-testing.sh <version> [testing-root]

set -euo pipefail

usage() {
    echo "usage: $0 <version> [testing-root]" >&2
    exit 1
}

POSITIONAL=()
while [ "$#" -gt 0 ]; do
    case "$1" in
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

[ "${#POSITIONAL[@]}" -ge 1 ] && [ "${#POSITIONAL[@]}" -le 2 ] || usage

VERSION="${POSITIONAL[0]#v}"
if [[ ! "$VERSION" =~ ^[A-Za-z0-9][A-Za-z0-9._+-]*$ ]] || [[ "$VERSION" == *".."* ]]; then
    echo "error: invalid version '$VERSION'" >&2
    exit 1
fi

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
TESTING_ROOT="${POSITIONAL[1]:-${RYURUST_TESTING_DIR:-$(cd "$ROOT/.." && pwd)/testing}}"
GHCR_REPO="${RYURUST_GHCR_REPO:-ghcr.io/bang-raf/ryurust}"

ORAS_BIN="${ORAS_BIN:-}"
if [ -z "$ORAS_BIN" ]; then
    if command -v oras >/dev/null 2>&1; then
        ORAS_BIN="$(command -v oras)"
    elif [ -x "$HOME/.local/bin/oras" ]; then
        ORAS_BIN="$HOME/.local/bin/oras"
    else
        echo "error: 'oras' CLI not found in PATH or \$HOME/.local/bin/oras." >&2
        echo "       Install official ORAS from https://github.com/oras-project/oras/releases" >&2
        exit 1
    fi
fi

LANE_DIR="$TESTING_ROOT/post-release"
DEST="$LANE_DIR/$VERSION"
mkdir -p "$LANE_DIR"

STAGE_DIR="$(mktemp -d "$LANE_DIR/.staging-${VERSION}.XXXXXX")"
cleanup_stage() {
    python3 -c 'import shutil, sys; [shutil.rmtree(p, ignore_errors=True) for p in sys.argv[1:]]' "$STAGE_DIR"
}
trap cleanup_stage EXIT

BINDINGS_DIR="$ROOT/bindings/csharp"
LIBS_FILE="$ROOT/integration/ryubing/ACTIVE_LIBS"
BASE_FILE="$ROOT/integration/ryubing/BASE"

if git -C "$ROOT" rev-parse -q --verify "refs/tags/v$VERSION" >/dev/null 2>&1; then
    mkdir -p "$STAGE_DIR/gitref"
    git -C "$ROOT" archive "v$VERSION" bindings/csharp | tar -x -C "$STAGE_DIR/gitref"
    BINDINGS_DIR="$STAGE_DIR/gitref/bindings/csharp"
    if git -C "$ROOT" cat-file -e "v$VERSION:integration/ryubing/BASE" 2>/dev/null; then
        git -C "$ROOT" archive "v$VERSION" integration/ryubing/BASE | tar -x -C "$STAGE_DIR/gitref"
        BASE_FILE="$STAGE_DIR/gitref/integration/ryubing/BASE"
    fi
    if git -C "$ROOT" cat-file -e "v$VERSION:integration/ryubing/ACTIVE_LIBS" 2>/dev/null; then
        git -C "$ROOT" archive "v$VERSION" integration/ryubing/ACTIVE_LIBS | tar -x -C "$STAGE_DIR/gitref"
        LIBS_FILE="$STAGE_DIR/gitref/integration/ryubing/ACTIVE_LIBS"
    else
        LIBS_FILE=""
    fi
fi

# shellcheck source=../integration/ryubing/BASE
source "$BASE_FILE"

mkdir -p "$STAGE_DIR/pkg"
echo "==> Pulling $GHCR_REPO:$VERSION via $ORAS_BIN"
(cd "$STAGE_DIR/pkg" && "$ORAS_BIN" pull "$GHCR_REPO:$VERSION")

EXPECTED_PKG="ryurust-${VERSION}-ryubing-${RYUBING_VERSION}-linux_x64"
if [ -f "$STAGE_DIR/pkg/$EXPECTED_PKG.tar.xz" ]; then
    PKG_NAME="$EXPECTED_PKG"
else
    mapfile -t FOUND_ARCHIVES < <(find "$STAGE_DIR/pkg" -maxdepth 1 -type f -name "ryurust-${VERSION}-ryubing-*-linux_x64.tar.xz" -printf '%f\n')
    if [ "${#FOUND_ARCHIVES[@]}" -ne 1 ]; then
        echo "error: GHCR artifact did not contain expected $EXPECTED_PKG.tar.xz (found ${#FOUND_ARCHIVES[@]} matching archives)" >&2
        exit 1
    fi
    PKG_NAME="${FOUND_ARCHIVES[0]%.tar.xz}"
fi

if [ ! -f "$STAGE_DIR/pkg/$PKG_NAME.tar.xz.sha256" ]; then
    echo "error: missing checksum file $PKG_NAME.tar.xz.sha256 in GHCR artifact" >&2
    exit 1
fi

(cd "$STAGE_DIR/pkg" && sha256sum -c "$PKG_NAME.tar.xz.sha256")
SHA256="$(sha256sum "$STAGE_DIR/pkg/$PKG_NAME.tar.xz" | awk '{print $1}')"

OCI_DIGEST="$(
    "$ORAS_BIN" manifest fetch "$GHCR_REPO:$VERSION" | python3 -c '
import json, sys
manifest = json.load(sys.stdin)
for layer in manifest.get("layers", []):
    if layer.get("mediaType") == "application/x-xz":
        print(layer.get("digest", ""))
        break
'
)"
if [ -z "$OCI_DIGEST" ]; then
    echo "error: could not locate application/x-xz layer digest in $GHCR_REPO:$VERSION manifest" >&2
    exit 1
fi
if [ "$OCI_DIGEST" != "sha256:$SHA256" ]; then
    echo "error: OCI layer digest mismatch: expected $OCI_DIGEST, got sha256:$SHA256" >&2
    exit 1
fi

tar -xJf "$STAGE_DIR/pkg/$PKG_NAME.tar.xz" -C "$STAGE_DIR"
chmod +x "$STAGE_DIR/$PKG_NAME/Ryujinx" "$STAGE_DIR/$PKG_NAME/Ryujinx.sh"

CHECK_EXPORTS_ARGS=("$STAGE_DIR/$PKG_NAME/lib" "$BINDINGS_DIR")
if [ -n "$LIBS_FILE" ] && [ -f "$LIBS_FILE" ]; then
    CHECK_EXPORTS_ARGS+=(--libs-file "$LIBS_FILE")
fi
python3 "$ROOT/scripts/check-exports.py" "${CHECK_EXPORTS_ARGS[@]}"

UTC_NOW="$(date -u +%Y-%m-%dT%H:%M:%SZ)"

cat > "$STAGE_DIR/SOURCE.txt" <<EOF
channel=post-release
source=ghcr
oci_ref=$GHCR_REPO:$VERSION
version=$VERSION
archive=$PKG_NAME.tar.xz
sha256=$SHA256
pulled_at_utc=$UTC_NOW
EOF

mkdir -p "$DEST"
python3 -c 'import shutil, sys; [shutil.rmtree(p, ignore_errors=True) for p in sys.argv[1:]]' \
    "$DEST/pkg" "$DEST/$PKG_NAME"
rm -f "$DEST/SOURCE.txt"
mv "$STAGE_DIR/pkg" "$DEST/pkg"
mv "$STAGE_DIR/$PKG_NAME" "$DEST/$PKG_NAME"
mv "$STAGE_DIR/SOURCE.txt" "$DEST/SOURCE.txt"

echo "==> Staged post-release GHCR build at $DEST/$PKG_NAME"
echo "    Launcher: $DEST/$PKG_NAME/Ryujinx.sh"
