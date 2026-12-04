# GreyCard vendored pin

- Source path: `D:/Users/isisk/Documents/Dev/greycard-mobile-spike`
  (original reference: `D:/Users/isisk/Documents/Dev/greycard-master`)
- Source was not a git repository: **no upstream commit hash is available**.
- Workspace version: `0.13.0`
- Edit schema: `10` (`greycard-edit` `VERSION`)
- Rust edition: 2024; workspace MSRV: 1.98
- rawler fork: `https://github.com/jessolmstead/dnglab`, rev
  `2d76ad5664d628bb3af8249aad90ae406360a0da`
- Vendored crates: `greycard-core`, `greycard-edit`, `greycard-render`,
  `greycard-gpu`, `greycard-lens`, `greycard-viewport`
- Excluded: `greycard-engine`, `greycard-ai`, `greycard-library`,
  `greycard-match`, `greycard-ui`, `greycard-slint`,
  `greycard-cli`, `greycard-bench`, `greycard-i18n-probe`, `ort-dylib`,
  `greycard-edit-io`, `greycard-version`
- Patch series: `patches/0001` through `patches/0016`; 0001, 0002, 0004,
  0005, 0006, 0010, 0013, 0014 and 0016 are applied to the vendored
  crates, 0003, 0007, 0008, 0009, 0011, 0012 and 0015 are the FFI's own
  plumbing. `greycard-lens` is built with the `download` feature off, so
  no networking dependency is compiled.
- Integrity: `FINGERPRINT.txt` is the SHA-256 of the FFI and vendored
  source set, embedded by `build.rs` and checked by the C# loader.
  `VENDORED_SNAPSHOT.sha256` records every vendored file.
- License: GPL-3.0-or-later; the upstream `LICENSE` is vendored beside the
  workspace manifest.
