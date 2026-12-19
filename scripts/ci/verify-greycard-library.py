#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright 2024 Fujifier Project / Isidore Paulin
#
# Portable verification of a built greycard_ffi library:
#   - exported/linked gc_* symbols (PE export table, ELF/Mach-O/archive symbols)
#   - the build.rs fingerprint string embedded from FINGERPRINT.txt
#   - on a host that can load the file: gc_abi_version() == 10 and
#     gc_build_fingerprint() equals the checked-in FINGERPRINT.txt
#
# Needs the Rust LLVM tools (rustup component add llvm-tools) for llvm-nm and
# llvm-readobj, or GC_LLVM_BIN pointing at a directory containing them.

import argparse
import os
import subprocess
import sys
from ctypes import CDLL, c_char_p, c_uint32
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DEFAULT_FINGERPRINT = ROOT / "native" / "greycard_ffi" / "FINGERPRINT.txt"
DEFAULT_SYMBOLS = (
    "gc_abi_version",
    "gc_build_fingerprint",
    "gc_film_effects_capability",
    "gc_preview_region",
    "gc_engine_create",
    "gc_engine_destroy",
    "gc_preview",
    "gc_export",
)
EXE = ".exe" if os.name == "nt" else ""
MACH_MAGICS = {
    b"\xfe\xed\xfa\xce",
    b"\xce\xfa\xed\xfe",
    b"\xfe\xed\xfa\xcf",
    b"\xcf\xfa\xed\xfe",
    b"\xca\xfe\xba\xbe",
    b"\xbe\xba\xfe\xca",
}


def fail(message):
    print(f"FAIL {message}")
    return 2


def run(command):
    return subprocess.run(
        [str(part) for part in command],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )


def llvm_tools():
    override = os.environ.get("GC_LLVM_BIN")
    candidates = []
    if override:
        candidates.append(Path(override))
    sysroot = run(["rustc", "--print", "sysroot"])
    version = run(["rustc", "-vV"])
    if sysroot.returncode == 0 and version.returncode == 0:
        host = next(
            (line.split(":", 1)[1].strip() for line in version.stdout.splitlines()
             if line.startswith("host:")),
            None,
        )
        if host:
            candidates.append(Path(sysroot.stdout.strip()) / "lib" / "rustlib" / host / "bin")
    for directory in candidates:
        nm = directory / f"llvm-nm{EXE}"
        readobj = directory / f"llvm-readobj{EXE}"
        if nm.is_file() and readobj.is_file():
            return nm, readobj
    return None, None


def library_format(path):
    head = path.read_bytes()[:16]
    if head.startswith(b"!<arch>"):
        return "archive"
    if head[:2] == b"MZ":
        return "pe"
    if head[:4] == b"\x7fELF":
        return "elf"
    if head[:4] in MACH_MAGICS:
        return "mach-o"
    return "unknown"


def symbol_tokens(output):
    tokens = set()
    for line in output.splitlines():
        for token in line.split():
            tokens.add(token.lstrip("_"))
    return tokens


def nm_symbols(nm, path):
    symbols = set()
    for option in (["--defined-only"], ["--dynamic", "--defined-only"]):
        result = run([nm, *option, path])
        if result.returncode == 0:
            symbols |= symbol_tokens(result.stdout)
    return symbols


def pe_exports(readobj, path):
    result = run([readobj, "--coff-exports", path])
    symbols = set()
    if result.returncode == 0:
        for line in result.stdout.splitlines():
            stripped = line.strip()
            if stripped.startswith("Name:"):
                symbols.add(stripped.split(":", 1)[1].strip().lstrip("_"))
    return symbols


def check_symbols(path, wanted, nm, readobj, kind):
    if kind == "pe":
        found = pe_exports(readobj, path)
    else:
        found = nm_symbols(nm, path)
    missing = [name for name in wanted if name not in found]
    if missing:
        return fail(f"{path.name}: missing symbols: {', '.join(missing)}")
    print(f"PASS {path.name}: symbols present ({len(wanted)} checked)")
    return 0


def check_embedded(path, fingerprint):
    if fingerprint.encode("ascii") in path.read_bytes():
        print(f"PASS {path.name}: embedded fingerprint matches FINGERPRINT.txt")
        return 0
    return fail(f"{path.name}: embedded fingerprint {fingerprint} not found")


def check_load(path, fingerprint, abi):
    try:
        library = CDLL(str(path))
        version = library.gc_abi_version
        version.restype = c_uint32
        actual_abi = version()
        print_function = library.gc_build_fingerprint
        print_function.restype = c_char_p
        actual = print_function().decode("ascii", "replace")
    except (OSError, AttributeError) as error:
        return fail(f"{path.name}: cannot load on this host: {error}")
    if actual_abi != abi:
        return fail(f"{path.name}: gc_abi_version() == {actual_abi}, expected {abi}")
    if actual != fingerprint:
        return fail(f"{path.name}: fingerprint {actual} != {fingerprint}")
    print(f"PASS {path.name}: loaded; ABI {actual_abi}; fingerprint {actual}")
    return 0


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("libraries", nargs="+")
    parser.add_argument("--fingerprint-file", default=str(DEFAULT_FINGERPRINT))
    parser.add_argument("--abi", type=int, default=10)
    parser.add_argument("--symbol", action="append", dest="symbols")
    parser.add_argument("--load", action="store_true",
                        help="load the first library and call its version exports")
    args = parser.parse_args()

    fingerprint = Path(args.fingerprint_file).read_text(encoding="utf-8").strip()
    wanted = tuple(args.symbols or DEFAULT_SYMBOLS)
    nm, readobj = llvm_tools()
    if nm is None:
        return fail("llvm-nm/llvm-readobj not found; run: rustup component add llvm-tools")

    status = 0
    for index, name in enumerate(args.libraries):
        path = Path(name)
        if not path.is_file():
            status = max(status, fail(f"missing library: {path}"))
            continue
        kind = library_format(path)
        if kind == "unknown":
            status = max(status, fail(f"{path.name}: unknown file format"))
            continue
        status = max(status, check_symbols(path, wanted, nm, readobj, kind))
        status = max(status, check_embedded(path, fingerprint))
        if args.load and index == 0:
            status = max(status, check_load(path, fingerprint, args.abi))
    return status


if __name__ == "__main__":
    sys.exit(main())
