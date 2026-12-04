#!/usr/bin/env python3
"""Check that packaged Ryurust libraries load and export what the C# wrappers use.

Usage: scripts/check-exports.py <lib-dir> [bindings-dir] [--libs-file <path>]

Every `bindings/csharp/Native*.cs` names its library (`LibraryName = "ryu_..."`)
and the exports it looks up (`GetExport<...>(handle, "ryu_...")` or
`GetExportPtr(handle, "ryu_...")`). For each selected wrapper this loads the
library from <lib-dir> (`libryu_*.so` on Linux, `ryu_*.dll` on Windows) and
checks every export. Loading also proves the library's own dependencies resolve,
e.g. that a Windows DLL doesn't need a Visual C++ runtime that isn't installed.
Exits non-zero on any failure.
"""

import argparse
import ctypes
import re
import sys
from pathlib import Path


def library_file(lib_dir: Path, name: str) -> Path:
    if sys.platform == "win32":
        return lib_dir / f"{name}.dll"
    if sys.platform == "darwin":
        return lib_dir / f"lib{name}.dylib"
    return lib_dir / f"lib{name}.so"


def parse_libs_file(path: Path) -> set[str]:
    libs: set[str] = set()
    for raw in path.read_text(encoding="utf-8").splitlines():
        line = raw.split("#", 1)[0].strip()
        if line:
            libs.add(line)
    return libs


def main() -> int:
    parser = argparse.ArgumentParser(description="Check packaged Ryurust library exports.")
    parser.add_argument("lib_dir", type=Path, help="Directory containing built native libraries")
    parser.add_argument(
        "bindings_dir",
        nargs="?",
        type=Path,
        default=Path(__file__).parent.parent / "bindings" / "csharp",
        help="Directory containing Native*.cs wrappers",
    )
    parser.add_argument(
        "--libs-file",
        type=Path,
        default=None,
        help="Optional file listing active library names (one per line) to check",
    )
    args = parser.parse_args()

    lib_dir = args.lib_dir.resolve()
    bindings = args.bindings_dir
    wanted_libs = parse_libs_file(args.libs_file) if args.libs_file is not None else None

    failures = 0
    checked = 0
    seen_libs: set[str] = set()
    for wrapper in sorted(bindings.glob("Native*.cs")):
        text = wrapper.read_text(encoding="utf-8")
        lib = re.search(r'LibraryName\s*=\s*"([a-z0-9_]+)"', text)
        if not lib:
            print(f"{wrapper.name}: no LibraryName", file=sys.stderr)
            failures += 1
            continue
        lib_name = lib.group(1)
        if wanted_libs is not None and lib_name not in wanted_libs:
            continue
        seen_libs.add(lib_name)
        exports = re.findall(r'GetExport(?:<\w+>|Ptr)\(handle,\s*"([a-z0-9_]+)"\)', text)
        path = library_file(lib_dir, lib_name)
        try:
            handle = ctypes.CDLL(str(path))
        except OSError as e:
            print(f"FAIL {path.name}: does not load: {e}")
            failures += 1
            continue
        missing = [name for name in exports if not hasattr(handle, name)]
        checked += len(exports)
        if missing:
            print(f"FAIL {path.name}: missing {', '.join(missing)}")
            failures += 1
        else:
            print(f"ok   {path.name}: {len(exports)} exports")

    if wanted_libs is not None:
        for missing_lib in sorted(wanted_libs - seen_libs):
            print(f"FAIL {missing_lib}: no matching Native*.cs wrapper in {bindings}")
            failures += 1

    print(f"{checked} exports checked, {failures} failure(s)")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
