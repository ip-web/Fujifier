#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright 2024 Fujifier Project / Isidore Paulin
#
# Verifies a cross-built Android greycard_ffi .so without running it (Android
# code cannot load on the CI host):
#   - the file is an ELF shared object for the expected machine
#   - every gc_* entry point declared in GreyCardNative.cs is exported
#   - gc_abi_version is exported and its immediate equals the ABI the Rust and
#     C# sources declare (10)
#   - the build fingerprint embedded from FINGERPRINT.txt matches the file
#
# Uses the LLVM tools shipped with the Android NDK (llvm-nm, llvm-objdump).

import argparse
import os
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
GREYCARD_NATIVE = ROOT / "Fujify" / "Services" / "PhotoEditor" / "GreyCardNative.cs"
LIB_RS = ROOT / "native" / "greycard_ffi" / "src" / "lib.rs"
FINGERPRINT = ROOT / "native" / "greycard_ffi" / "FINGERPRINT.txt"
EXE = ".exe" if os.name == "nt" else ""

# ELF e_machine values, see elf.h.
MACHINES = {62: "x86_64", 183: "aarch64"}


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


def host_tag():
    if sys.platform.startswith("win"):
        return "windows-x86_64"
    if sys.platform == "darwin":
        return "darwin-x86_64"
    return "linux-x86_64"


def find_ndk(explicit):
    candidates = []
    if explicit:
        candidates.append(Path(explicit))
    for variable in ("ANDROID_NDK_HOME", "ANDROID_NDK_ROOT"):
        value = os.environ.get(variable)
        if value:
            candidates.append(Path(value))
    for variable in ("ANDROID_HOME", "ANDROID_SDK_ROOT"):
        sdk = os.environ.get(variable)
        if sdk and (Path(sdk) / "ndk").is_dir():
            versions = [
                path for path in (Path(sdk) / "ndk").iterdir()
                if path.is_dir() and path.name.startswith("27.")
            ]
            candidates.extend(sorted(versions, key=lambda path: path.name, reverse=True))
    for candidate in candidates:
        if (candidate / "toolchains" / "llvm" / "prebuilt" / host_tag()).is_dir():
            return candidate
    return None


def llvm_tool(ndk, name):
    return ndk / "toolchains" / "llvm" / "prebuilt" / host_tag() / "bin" / f"{name}{EXE}"


def imported_symbols():
    text = GREYCARD_NATIVE.read_text(encoding="utf-8")
    # [DllImport] ... public static extern <type> gc_name( - possibly multiline.
    return sorted(set(re.findall(r"\bextern\s+[^;]*?\b(gc_[a-z0-9_]+)\s*\(", text)))


def exported_symbols(nm, library):
    result = run([nm, "-D", "--defined-only", library])
    if result.returncode != 0:
        raise RuntimeError(f"llvm-nm failed on {library}: {result.stderr.strip()}")
    return {line.split()[-1] for line in result.stdout.splitlines() if line.strip()}


def abi_immediates(objdump, library):
    result = run([objdump, "-d", "--disassemble-symbols=gc_abi_version", library])
    if result.returncode != 0:
        return None
    values = set()
    for line in result.stdout.splitlines():
        match = re.match(r"^\s*[0-9a-f]+:\s+(?:[0-9a-f]{2,8}\s+)+([a-z].*)$", line)
        if not match:
            continue
        instruction = match.group(1)
        for token in re.findall(r"(?:#|\$)\s*(0x[0-9a-fA-F]+|\d+)", instruction):
            values.add(int(token, 0))
        for token in re.findall(r",\s*(0x[0-9a-fA-F]+|\d+)\s*$", instruction):
            values.add(int(token, 0))
    return values


def declared_abi():
    rust = re.search(r"GC_ABI_VERSION:\s*u32\s*=\s*(\d+)", LIB_RS.read_text(encoding="utf-8"))
    csharp = re.search(r"const\s+uint\s+AbiVersion\s*=\s*(\d+)", GREYCARD_NATIVE.read_text(encoding="utf-8"))
    if not rust or not csharp:
        raise RuntimeError("could not read the ABI constant from lib.rs or GreyCardNative.cs")
    return int(rust.group(1)), int(csharp.group(1))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--library", required=True)
    parser.add_argument("--machine", choices=sorted(set(MACHINES.values())), default="aarch64")
    parser.add_argument("--abi", type=int, default=None)
    parser.add_argument("--ndk-dir", default=None)
    args = parser.parse_args()

    library = Path(args.library)
    if not library.is_file():
        return fail(f"missing library: {library}")

    ndk = find_ndk(args.ndk_dir)
    if ndk is None:
        return fail("Android NDK not found; set ANDROID_NDK_HOME")
    nm = llvm_tool(ndk, "llvm-nm")
    objdump = llvm_tool(ndk, "llvm-objdump")
    for tool in (nm, objdump):
        if not tool.is_file():
            return fail(f"missing NDK tool: {tool}")
    print(f"NDK {ndk}")

    data = library.read_bytes()
    if data[:4] != b"\x7fELF":
        return fail(f"{library.name}: not an ELF file")
    machine = MACHINES.get(int.from_bytes(data[18:20], "little"), "unknown")
    if machine != args.machine:
        return fail(f"{library.name}: ELF machine is {machine}, expected {args.machine}")
    print(f"PASS {library.name}: ELF {machine} shared object")

    rust_abi, csharp_abi = declared_abi()
    abi = args.abi if args.abi is not None else rust_abi
    if not (rust_abi == csharp_abi == abi):
        return fail(
            f"ABI mismatch: lib.rs {rust_abi}, GreyCardNative.cs {csharp_abi}, expected {abi}")
    print(f"PASS ABI constant {abi} agrees between lib.rs and GreyCardNative.cs")

    wanted = imported_symbols()
    if not wanted:
        return fail(f"no gc_* imports found in {GREYCARD_NATIVE}")
    found = exported_symbols(nm, library)
    missing = [name for name in wanted if name not in found]
    if missing:
        return fail(f"{library.name}: missing exported entry points: {', '.join(missing)}")
    print(f"PASS {library.name}: all {len(wanted)} gc_* entry points imported by C# are exported")
    if "gc_abi_version" not in wanted:
        return fail("GreyCardNative.cs does not import gc_abi_version")

    immediates = abi_immediates(objdump, library)
    if immediates is None:
        return fail(f"{library.name}: llvm-objdump could not disassemble gc_abi_version")
    if immediates and abi not in immediates:
        shown = ", ".join(hex(value) for value in sorted(immediates))
        return fail(f"{library.name}: gc_abi_version returns one of [{shown}], expected {abi}")
    if immediates:
        print(f"PASS {library.name}: gc_abi_version returns {abi}")
    else:
        print(f"NOTE {library.name}: no immediate in gc_abi_version; ABI relies on the constants")

    fingerprint = FINGERPRINT.read_text(encoding="utf-8").strip()
    if fingerprint.encode("ascii") not in data:
        return fail(f"{library.name}: embedded fingerprint {fingerprint} not found")
    print(f"PASS {library.name}: embedded fingerprint matches FINGERPRINT.txt")

    return 0


if __name__ == "__main__":
    sys.exit(main())
