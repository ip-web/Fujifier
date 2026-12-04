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
  `greycard-gpu`, `greycard-viewport`
- Excluded: `greycard-engine`, `greycard-ai`, `greycard-library`,
  `greycard-match`, `greycard-lens`, `greycard-ui`, `greycard-slint`,
  `greycard-cli`, `greycard-bench`, `greycard-i18n-probe`, `ort-dylib`,
  `greycard-edit-io`, `greycard-version`
- Patch series: `patches/0001` through `patches/0008`; 0001, 0002, 0004,
  0005 and 0006 are applied to the vendored crates, 0003, 0007 and 0008
  are the FFI's own plumbing.
- Integrity: `FINGERPRINT.txt` is the SHA-256 of the FFI and vendored
  source set, embedded by `build.rs` and checked by the C# loader.
  `VENDORED_SNAPSHOT.sha256` records every vendored file.
- License: GPL-3.0-or-later; the upstream `LICENSE` is vendored beside the
  workspace manifest.
