#!/usr/bin/env bash
# Build/stage an unreleased local Ryurust build into testing/pre-release/<version>/.
#
# Usage:
#   scripts/setup-local-testing.sh [--build] [--force-version] <version> [testing-root]

set -euo pipefail

usage() {
    echo "usage: $0 [--build] [--force-version] <version> [testing-root]" >&2
    exit 1
}

find_oras() {
    if [ -n "${ORAS_BIN:-}" ] && [ -x "${ORAS_BIN}" ]; then
        echo "$ORAS_BIN"
    elif command -v oras >/dev/null 2>&1; then
        command -v oras
    elif [ -x "$HOME/.local/bin/oras" ]; then
        echo "$HOME/.local/bin/oras"
    fi
}

DO_BUILD=0
FORCE_VERSION=0
POSITIONAL=()

while [ "$#" -gt 0 ]; do
    case "$1" in
        --build)
            DO_BUILD=1
            shift
            ;;
        --force-version)
            FORCE_VERSION=1
            shift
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

[ "${#POSITIONAL[@]}" -ge 1 ] && [ "${#POSITIONAL[@]}" -le 2 ] || usage

VERSION="${POSITIONAL[0]#v}"
if [[ ! "$VERSION" =~ ^[A-Za-z0-9][A-Za-z0-9._+-]*$ ]] || [[ "$VERSION" == *".."* ]]; then
    echo "error: invalid version '$VERSION'" >&2
    exit 1
fi

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
TESTING_ROOT="${POSITIONAL[1]:-${RYURUST_TESTING_DIR:-$(cd "$ROOT/.." && pwd)/testing}}"
GHCR_REPO="${RYURUST_GHCR_REPO:-ghcr.io/bang-raf/ryurust}"

if [ "$FORCE_VERSION" -ne 1 ]; then
    if git -C "$ROOT" rev-parse -q --verify "refs/tags/v$VERSION" >/dev/null 2>&1; then
        echo "error: git tag 'v$VERSION' already exists (already released)." >&2
        echo "       Use scripts/setup-post-release-testing.sh $VERSION for published GHCR builds," >&2
        echo "       or pass the next unreleased version (e.g. 0.2.0-rc.4)." >&2
        exit 1
    fi

    ORAS_FOUND="$(find_oras || true)"
    GHCR_EXISTS=0
    if [ -n "$ORAS_FOUND" ]; then
        if "$ORAS_FOUND" manifest fetch "$GHCR_REPO:$VERSION" >/dev/null 2>&1; then
            GHCR_EXISTS=1
        fi
    elif command -v skopeo >/dev/null 2>&1; then
        if skopeo inspect --raw "docker://$GHCR_REPO:$VERSION" >/dev/null 2>&1; then
            GHCR_EXISTS=1
        fi
    fi

    if [ "$GHCR_EXISTS" -eq 1 ]; then
        echo "error: '$GHCR_REPO:$VERSION' already exists on GHCR (already released)." >&2
        echo "       Use scripts/setup-post-release-testing.sh $VERSION for published GHCR builds," >&2
        echo "       or pass the next unreleased version (e.g. 0.2.0-rc.4)." >&2
        exit 1
    fi
fi

# shellcheck source=../integration/ryubing/BASE
source "$ROOT/integration/ryubing/BASE"

PKG_NAME="ryurust-${VERSION}-ryubing-${RYUBING_VERSION}-linux_x64"
ARCHIVE="$ROOT/dist/$PKG_NAME.tar.xz"
CHECKSUM="$ARCHIVE.sha256"

if [ "$DO_BUILD" -eq 1 ] || [ ! -f "$ARCHIVE" ] || [ ! -f "$CHECKSUM" ]; then
    "$ROOT/scripts/package-linux.sh" "$VERSION"
fi

if [ ! -f "$ARCHIVE" ] || [ ! -f "$CHECKSUM" ]; then
    echo "error: missing expected package files under $ROOT/dist for $PKG_NAME" >&2
    exit 1
fi

LANE_DIR="$TESTING_ROOT/pre-release"
DEST="$LANE_DIR/$VERSION"
mkdir -p "$LANE_DIR"

STAGE_DIR="$(mktemp -d "$LANE_DIR/.staging-${VERSION}.XXXXXX")"
cleanup_stage() {
    python3 -c 'import shutil, sys; [shutil.rmtree(p, ignore_errors=True) for p in sys.argv[1:]]' "$STAGE_DIR"
}
trap cleanup_stage EXIT

mkdir -p "$STAGE_DIR/pkg"
cp -f "$ARCHIVE" "$CHECKSUM" "$STAGE_DIR/pkg/"
(cd "$STAGE_DIR/pkg" && sha256sum -c "$PKG_NAME.tar.xz.sha256")

tar -xJf "$STAGE_DIR/pkg/$PKG_NAME.tar.xz" -C "$STAGE_DIR"
chmod +x "$STAGE_DIR/$PKG_NAME/Ryujinx" "$STAGE_DIR/$PKG_NAME/Ryujinx.sh"

python3 "$ROOT/scripts/check-exports.py" \
    "$STAGE_DIR/$PKG_NAME/lib" \
    "$ROOT/bindings/csharp" \
    --libs-file "$ROOT/integration/ryubing/ACTIVE_LIBS"

GIT_HEAD="$(git -C "$ROOT" rev-parse --short HEAD)"
GIT_DIRTY="$(git -C "$ROOT" status --porcelain | wc -l | tr -d '[:space:]')"
SHA256="$(awk '{print $1}' "$STAGE_DIR/pkg/$PKG_NAME.tar.xz.sha256")"
UTC_NOW="$(date -u +%Y-%m-%dT%H:%M:%SZ)"

cat > "$STAGE_DIR/SOURCE.txt" <<EOF
channel=pre-release
source=local-dist
version=$VERSION
archive=$PKG_NAME.tar.xz
sha256=$SHA256
git_head=$GIT_HEAD
git_dirty=$GIT_DIRTY
staged_at_utc=$UTC_NOW
EOF

mkdir -p "$DEST"
python3 -c 'import shutil, sys; [shutil.rmtree(p, ignore_errors=True) for p in sys.argv[1:]]' \
    "$DEST/pkg" "$DEST/$PKG_NAME"
rm -f "$DEST/SOURCE.txt"
mv "$STAGE_DIR/pkg" "$DEST/pkg"
mv "$STAGE_DIR/$PKG_NAME" "$DEST/$PKG_NAME"
mv "$STAGE_DIR/SOURCE.txt" "$DEST/SOURCE.txt"

echo "==> Staged local pre-release build at $DEST/$PKG_NAME"
echo "    Launcher: $DEST/$PKG_NAME/Ryujinx.sh"
