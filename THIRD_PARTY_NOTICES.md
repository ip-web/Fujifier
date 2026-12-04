# Third-party notices

Fujifier is licensed under the GNU General Public License, version 3 or
later (`LICENSE`). The components and data below are third-party works
with their own terms; this file is shipped with the application and the
same lensfun notice appears in the About screen.

## Lensfun lens database

The Lensfun project and its contributors.
Licensed under the Creative Commons Attribution-ShareAlike 3.0
Unported licence (CC BY-SA 3.0):
https://creativecommons.org/licenses/by-sa/3.0/
Full licence text: `LICENSES/CC-BY-SA-3.0.txt`

Source: https://github.com/lensfun/lensfun
Snapshot: `data/` at commit `0fff48cc3845d178a0e03a294cfc638c834f5180`
(2026-12-03); `version_2.tar.bz2` published 2026-12-03 19:41 UTC,
SHA-256 `d48de54e61c83c2e49cd0eb1686049b783e7c25da13396f27b096f4e9488fab7`;
56 XML files, 1,062 cameras, 1,580 lenses, 52 mounts.

Changes: the XML files are repacked unchanged into a ZIP for the
application bundle; no database content was modified.
The database is not covered by this application's GPL licence.
Machine-readable pin: `Fujify/Assets/Lensfun/LENSFUN_SNAPSHOT.json`.
The full licence is copied beside the extracted XML at first run.

## GreyCard

The vendored GreyCard libraries and the application are licensed under
GPL-3.0-or-later; the upstream `LICENSE` is vendored beside
`native/vendor/greycard/Cargo.toml`. GreyCard reads the lensfun database
with its own XML reader and does not link liblensfun, so the LGPL-3.0
obligations of that library do not attach to this binary.

## Other components

The application also uses DNGLab/rawler, Avalonia UI, SkiaSharp and their
dependencies under their respective licences. This file records the
lensfun database notice required by CC BY-SA 3.0; the source tree's
package manifests and the About screen name the rest.