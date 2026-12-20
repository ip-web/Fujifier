#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright 2024 Fujifier Project / Isidore Paulin
#
# Builds greycard_ffi for one cargo target and stages its artifacts under
# <stage>/<rid>/. Warnings are errors for this crate; vendored dependencies
# keep cargo's cap-lints allow. Cross linkers and C compilers come from the
# environment the caller sets (CC_<target>, CARGO_TARGET_<TARGET>_LINKER).
#
# Apple targets also get a backend preflight: cargo's resolved wgpu feature
# set must contain "metal", or the viewport would compile without its GPU
# backend and silently stay on the CPU. It mirrors the Vulkan check in
# scripts/build-greycard-ffi-android.ps1. Windows and Linux builds skip it.

import argparse
import os
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
MANIFEST = ROOT / "native" / "greycard_ffi" / "Cargo.toml"

ARTIFACTS = {
    "windows": ["greycard_ffi.dll"],
    "apple": ["libgreycard_ffi.a", "libgreycard_ffi.dylib"],
    "linux": ["libgreycard_ffi.a", "libgreycard_ffi.so"],
}

# The wgpu backend each target family cannot run without. A family absent
# here gets no preflight, so the Windows and Linux builds are unchanged.
WGPU_BACKEND = {
    "apple": "metal",
}


def fail(message):
    print(f"FAIL {message}")
    return 1


def check_wgpu_backend(target, family):
    """Fail before compiling when the resolved wgpu has no backend for the
    target family. `cargo tree -e features -i wgpu` prints one
    `wgpu feature "<name>"` line per enabled feature, the same query the
    Android Vulkan check uses."""
    required = WGPU_BACKEND.get(family)
    if required is None:
        return 0
    command = [
        "cargo", "tree",
        "--manifest-path", str(MANIFEST),
        "--locked",
        "--target", target,
        "-e", "features",
        "-i", "wgpu",
    ]
    print("+", " ".join(command))
    result = subprocess.run(
        command, cwd=ROOT, capture_output=True, text=True, errors="replace")
    tree = (result.stdout or "") + (result.stderr or "")
    if result.returncode != 0:
        print(tree)
        return fail(
            f"cargo tree failed for {target}; cannot verify the wgpu {required} feature")
    if f'wgpu feature "{required}"' not in tree:
        print(tree)
        return fail(
            f"wgpu is resolved WITHOUT the {required} feature for {target}. "
            "The viewport needs it; enable it in native/greycard_ffi/Cargo.toml "
            "(do not edit native/vendor/greycard).")
    print(f"wgpu {required} feature: present for {target}")
    return 0


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--target", required=True)
    parser.add_argument("--rid", required=True)
    parser.add_argument("--stage", required=True)
    parser.add_argument("--family", required=True, choices=sorted(ARTIFACTS))
    parser.add_argument("--profile", default="release")
    args = parser.parse_args()

    env = dict(os.environ)
    rustflags = env.get("RUSTFLAGS", "")
    env["RUSTFLAGS"] = (rustflags + " -D warnings").strip()

    preflight = check_wgpu_backend(args.target, args.family)
    if preflight != 0:
        return preflight

    command = [
        "cargo", "build",
        "--manifest-path", str(MANIFEST),
        "--target", args.target,
        "--profile", args.profile,
        "--locked",
        "--lib",
    ]
    print("+", " ".join(command))
    result = subprocess.run(command, cwd=ROOT, env=env)
    if result.returncode != 0:
        return fail(f"cargo build for {args.target} failed")

    build_dir = ROOT / "native" / "greycard_ffi" / "target" / args.target / args.profile
    stage = Path(args.stage) / args.rid
    stage.mkdir(parents=True, exist_ok=True)
    copied = 0
    for name in ARTIFACTS[args.family]:
        source = build_dir / name
        if source.is_file():
            shutil.copy2(source, stage / name)
            print(f"staged {stage / name} ({source.stat().st_size} bytes)")
            copied += 1
    if copied == 0:
        return fail(f"no artifacts in {build_dir}")
    return 0


if __name__ == "__main__":
    sys.exit(main())