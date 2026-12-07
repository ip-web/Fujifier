#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright 2024 Fujifier Project / Isidore Paulin
#
# Builds greycard_ffi for one cargo target and stages its artifacts under
# <stage>/<rid>/. Warnings are errors for this crate; vendored dependencies
# keep cargo's cap-lints allow. Cross linkers and C compilers come from the
# environment the caller sets (CC_<target>, CARGO_TARGET_<TARGET>_LINKER).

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


def fail(message):
    print(f"FAIL {message}")
    return 1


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