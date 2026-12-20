<p align="center">
  <img src="Fujify/Assets/images/logoXL.png" alt="Fujifier Logo" width="128" height="128" />
</p>

<h1 align="center">FUJIFIER</h1>

<p align="center">
  <strong>Fujifilm Film Simulation Profiles for Any Camera RAW Photo</strong>
</p>

<p align="center">
  <a href="https://github.com/ip-web/Fujify/releases/latest"><img src="https://img.shields.io/github/v/release/ip-web/Fujify?color=9679bc&label=version" alt="Latest Release" /></a>
  <a href="https://github.com/ip-web/Fujify/actions/workflows/multiplatform.yml"><img src="https://img.shields.io/github/actions/workflow/status/ip-web/Fujify/multiplatform.yml?branch=master&label=build" alt="CI/CD Status" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPLv3-blue.svg" alt="License: GPLv3" /></a>
  <img src="https://img.shields.io/badge/platforms-Windows%20%7C%20macOS%20%7C%20Linux%20%7C%20Android%20%7C%20iOS-brightgreen" alt="Platforms" />
  <img src="https://img.shields.io/badge/.NET-10.0%20%7C%209.0-512BD4" alt=".NET Version" />
</p>

---

> *"After getting all my photography gear stolen and not having the funds and time to buy back into Fujifilm, I settled on buying used Sony gear. I immediately missed the Fuji film simulations which had become one of the pillars of my editing process. That's what motivated me to develop Fujifier — to bring that Fujifilm color science back to any camera's shots."*  
> — **Isidore Paulin**, Creator of Fujifier

---

## 🌟 What is Fujifier?

**Fujifier** unlocks **Fujifilm Film Simulation color profiles** (including Classic Chrome, Classic Neg, Nostalgic Neg, Eterna, Reala Ace, Acros, and Velvia) for **any camera RAW file** inside Adobe Lightroom, Adobe Camera Raw (ACR), and Capture One.

Whether you shoot with **Sony, Canon, Nikon, Panasonic Lumix, Olympus/OM System, Leica, Pentax, or Hasselblad**, Fujifier converts your RAW files into DNG format with calibrated camera metadata and color matrix parameters recognized natively by Adobe Lightroom develop engines, or into compatible RAF containers for Capture One.

---

## 🚀 Key Features

### 🎨 20 Fujifilm Film Simulations
Unlock the full palette of modern Fujifilm camera profiles (based on the flagship Fujifilm X-T5 and GFX series):
- **Color Profiles**: PROVIA / Standard, Velvia / Vivid, ASTIA / Soft, CLASSIC CHROME, PRO Neg. Hi, PRO Neg. Std, Classic Neg., Nostalgic Neg., ETERNA / Cinema, ETERNA BLEACH BYPASS, REALA ACE.
- **Monochrome Profiles**: ACROS (Standard, +Ye, +R, +G), MONOCHROME (Standard, +Ye, +R, +G), SEPIA.

### 🎯 Dual Workflow Support: Adobe Lightroom (DNG) & Capture One (RAF)
Switch seamlessly between develop targets directly in the app:
- **Lightroom Mode (`.DNG`)**: Calibrated DNG output with embedded metadata and color matrix parameters recognized natively by Adobe Lightroom and Adobe Camera Raw.
- **Capture One Mode (`.RAF`)**: Advanced in-process donor container repacking via `raw2raf_ffi`. Converts non-Fujifilm camera RAW files directly into compatible Fujifilm `.RAF` containers, unlocking Fujifilm Film Simulations natively inside Capture One Pro and Capture One Mobile! Supports automatic container selection and multiple Bayer donor profiles (GFX, X-A series, X-T100/200, XF10).

### 🌐 Universal Multiplatform Support
Fujifier runs natively across desktop and mobile devices:
- **Windows**: Native desktop app (x64 and ARM64) with seamless Windows Explorer right-click context menu integration (`Open With` & batch queueing).
- **macOS**: Universal Apple Silicon (M1/M2/M3/M4) and Intel binaries with native macOS titlebar, drag-and-drop, and system integrations.
- **Linux**: Full graphical desktop application and a standalone **Headless Command-Line Interface (CLI)** for terminal users, automated shell scripts, and headless servers.
- **Android**: Modern responsive touch interface, Material UI, back gesture navigation, background photo scanning, Google Drive/local storage photo pickers, and native `raw2raf_ffi` acceleration.
- **iOS**: iPhone and iPad native app with Apple Photos picker, persistent container management, 1-tap Adobe Lightroom Mobile & Capture One Mobile export handoffs.

### 📦 1-Click Lightroom Develop Presets
- **Automatic Desktop Installation**: Installs all 20 develop presets with one click directly into your local Adobe Lightroom Classic and Adobe Camera Raw folder.
- **Mobile & iPad Preset Pack Export**: Export complete `.zip` preset packs ready for import into Adobe Lightroom Mobile on iOS and Android.

### ⚡ High-Performance Multi-threaded Engine
- Satures multi-core CPUs with configurable worker concurrency, balancing Performance cores (P-cores) and Efficiency cores (E-cores).
- In-process native Rust FFI libraries (`dnglab_ffi` & `raw2raf_ffi`) for maximum execution speed without launching external CLI subprocesses.
- Instant photo loading and fast batch rendering.

### 🗜️ Lossless DNG Compression
- Compress converted DNG files with lossless compression algorithms to save storage space without losing a single bit of image data or dynamic range.

### 🌍 Global Multilingual Support (11 Machine-Translated Languages, Human Review Pending)
- Dynamic runtime language switching between **English**, **Français**, **Español**, **Deutsch**, **Italiano**, **日本語 (Japanese)**, **中文 (Simplified Chinese)**, **Português**, **한국어 (Korean)**, **Nederlands**, **Русский (Russian)**, and **Polski**.
- English is the source language. The other eleven languages cover every localizable string, but they are machine translated and have **not** been reviewed by a human yet; the language picker marks them with an **MT** badge. `Fujify/Localization/translation-review.json` tracks which strings are reviewed and which are still machine translated.

---

## 💻 Platforms & Downloads

Download the latest version from our [**GitHub Releases**](https://github.com/ip-web/Fujify/releases/latest) page:

| Platform | Architecture / Format | Package Type |
|:---|:---|:---|
| **Windows** | x64, ARM64 | Setup Installer (`.exe`) & Portable (`.zip`) |
| **macOS** | Apple Silicon (M-Series), Intel | Standalone Application (`.zip` / `.app`) |
| **Linux** | x64 | GUI Application & Headless CLI binary |
| **Android** | arm64-v8a | Android Application Package (`.apk`) |
| **iOS** | iPhone & iPad (iOS 15.0+) | Apple iOS Package (`.ipa`) |

---

## 🛠️ How to Use (Desktop & Mobile)

```mermaid
flowchart LR
    A["📸 Import RAWs<br/>(Sony, Canon, Nikon...)"] --> B["⚙️ Select Preferences<br/>(Destination, Compression, Suffix)"]
    B --> C["⚡ Process Batch<br/>(Fujifier Engine)"]
    C --> D["🎨 Open in Lightroom<br/>(Select Film Simulation)"]
```

1. **Add Your Photos**:
   - **Desktop**: Drag and drop RAW files or folders into Fujifier, or right-click RAW files in File Explorer / Finder.
   - **Mobile**: Tap the **+** button to choose photos from your Photo Library or device storage.
2. **Configure Settings**:
   - Choose an output destination (same folder or dedicated subfolder).
   - Set suffix (default: `-fujified`) and optional lossless compression.
   - Choose whether to preserve original RAW files or back them up.
3. **Convert**:
   - Click **Process** to start high-speed batch conversion.
4. **Develop in Lightroom**:
   - Open your converted DNG files in Adobe Lightroom, Lightroom Classic, or Camera Raw.
   - In the **Basic / Profile** panel or **Develop Presets** menu, select your favorite Fujifilm film simulation!

### 🖥️ Editor Viewport Rendering

On **Windows x64, Android and macOS** the editor's fitted and zoomed previews use the GPU viewport in **Auto** mode by default. The Viewport rendering row shows **Auto (default)** until you choose a mode yourself. Windows ARM64, Linux and iOS stay on the CPU preview by default.

To force the CPU preview:

- Choose **Preferences → Editor → Viewport rendering → CPU**. The choice is saved and persists across restarts, including on Windows x64 where the default is Auto.
- Or set the environment variable `FUJIFY_VIEWPORT_HOST=cpu` before launching Fujifier. It overrides the saved setting. Accepted values are `auto`, `gpu`, `two-pass`, and `cpu` (also `off`, `0` and `false`); unknown values are ignored.

**Rollback:** choose **Auto** in the same row or remove `FUJIFY_VIEWPORT_HOST`. To go back to the conservative CPU-only preview, choose **CPU**; it is respected permanently until you change it again. No settings reset is needed. If the GPU viewport fails on three different images in one app session, Fujifier stays on CPU until the next launch; the viewport status strip shows that reason.

---

## 🖥️ Headless Command-Line Interface (CLI)

Fujifier includes a CLI mode for terminal users, automation pipelines, and headless servers:

```bash
# Convert a single photo using default Fujifilm X-T5 profile
fujifier --cli photo.arw

# Batch convert all RAW files in a directory to a custom output folder
fujifier -c -o ./converted/ /path/to/raw/photos/

# Pre-apply a specific film simulation sidecar (e.g. Classic Chrome)
fujifier -c -s "Classic Chrome" -o ./output/ *.cr3

# List all supported camera models & available film simulations
fujifier --list-models
fujifier --list-simulations
```

### CLI Flags & Arguments

| Flag | Argument | Description |
|:---|:---|:---|
| `-c`, `--cli` | — | Runs Fujifier in headless command-line mode |
| `-o`, `--out` | `<directory>` | Specify target output directory for converted DNGs |
| `-m`, `--model` | `<camera>` | Target Fujifilm camera model (default: `Fujifilm X-T5`) |
| `-s`, `--simulation` | `<name>` | Pre-apply a specific film simulation (e.g. `Classic Chrome`) |
| `--list-models` | — | Print all supported target Fujifilm camera profiles |
| `--list-simulations` | — | Print all 20 available Fujifilm film simulations |
| `--backup` | — | Preserve original RAW files (default: enabled) |
| `--no-backup` | — | Do not preserve original files after conversion |
| `--lossless` | — | Apply lossless DNG compression |
| `--uncompressed` | — | Produce uncompressed DNG files |
| `--embed-raw` | — | Embed original RAW data inside output DNG |
| `--silent`, `--quiet` | — | Suppress progress output during batch operations |
| `-h`, `--help` | — | Display CLI help text and argument reference |

---

## 📷 Supported Camera Brands & RAW Formats

Fujifier natively supports RAW files from all major camera manufacturers:

| Manufacturer | Supported Extensions |
|:---|:---|
| **Sony** | `.arw`, `.srf`, `.sr2` *(Lossless L/M/S, Compressed, and Uncompressed)* |
| **Canon** | `.cr2`, `.cr3`, `.crw` |
| **Nikon** | `.nef`, `.nrw` *(Standard Uncompressed and Lossless Compressed)* |
| **Fujifilm** | `.raf` *(unlocks newer simulations on older bodies)* |
| **Panasonic Lumix** | `.rw2` |
| **Olympus / OM System** | `.orf` |
| **Pentax** | `.pef` |
| **Hasselblad** | `.3fr` |
| **Leica / Universal** | `.dng` |
| **Other Formats** | `.erf`, `.kdc`, `.dcs`, `.dcr`, `.iiq`, `.mos`, `.mef`, `.mrw` |

> [!WARNING]
> **Nikon Compressed RAW Compatibility Note:**  
> - **Fully Supported:** Standard Nikon NEF formats (**Uncompressed**, **12-bit Lossless Compressed**, and **14-bit Lossless Compressed**).
> - **Incompatible:** Nikon **High Efficiency (HE)** and **High Efficiency\* (HE\*)** raw compression modes (available on the Nikon Z 8, Z 9, Z f, Z 6III, and Z 50 II). These modes use intoPIX TicoRAW, a proprietary patented codec that open-source decoders cannot legally decode.
> - **Recommended Camera Setting:** In your camera's **Photo Shooting Menu** $\rightarrow$ **RAW recording**, select **Lossless compression**. Lossless NEF files retain 100% sensor quality and convert with full speed and fidelity.

---

## ❓ Frequently Asked Questions (FAQ)

<details>
<summary><strong>Q: Why did my Nikon Z8/Z9/Zf/Z6III NEF file fail with "NEF compression not supported"?</strong></summary>

Nikon Z series cameras (Z 9, Z 8, Z f, Z 6III, Z 50 II) introduced "High Efficiency" (HE) and "High Efficiency*" (HE*) RAW compression. This technology is based on intoPIX TicoRAW, which is protected by commercial patents and is not supported by open-source decoders.

To convert your Nikon shots with Fujifier, configure your camera to shoot in **Lossless compression** RAW mode. Lossless compressed NEF files preserve maximum sensor image quality and convert at high speed (~5 ms per photo).
</details>

<details>
<summary><strong>Q: Does this work with Capture One or other RAW editors?</strong></summary>

**Yes! Starting in v2.1.0, Fujifier features full native Capture One integration.**

By switching to **Capture One Mode** in Fujifier:
- Fujifier converts your RAW photos into compatible Fujifilm `.RAF` container files using a reference Bayer donor RAF container (such as GFX 50S II, X-A series, X-T100, X-T200, or XF10).
- When opened in Capture One Pro (or Capture One Mobile on iOS/iPadOS), Capture One identifies the camera metadata and unlocks the full **Fujifilm Film Simulation** drop-down menu in the Base Characteristics tool!
- On desktop and mobile, you can even tap **"Open in Capture One"** right from the batch summary to hand off your converted photos instantly.
</details>

<details>
<summary><strong>Q: Will converted photos look identical to photos taken on a Fujifilm camera?</strong></summary>

The profiles applied in Lightroom are Adobe's camera profile recreations of Fujifilm's film simulations. In testing with Sony, Canon, and Nikon sensors, the color reproduction, tonal roll-off, and film simulation aesthetics match Adobe's Fujifilm camera profiles exceptionally well.
</details>

<details>
<summary><strong>Q: Can I use Fujifier on existing Fujifilm RAF files?</strong></summary>

Yes! If you shoot with an older Fujifilm camera (e.g. X-T2, X-Pro2, or X-T20), Fujifier can convert your files to unlock newer simulations such as **Classic Neg**, **Nostalgic Neg**, and **Eterna Bleach Bypass** that were not originally available on your camera model.
</details>

<details>
<summary><strong>Q: Are my original RAW photos safe?</strong></summary>

Yes. By default, Fujifier preserves all original RAW files. When saving to the same folder, converted files receive a `-fujified` suffix, or you can choose to organize converted files into a dedicated subfolder.
</details>

<details>
<summary><strong>Q: macOS says "The application 'Fujifier' can't be opened" on Apple Silicon. How do I fix it?</strong></summary>

Because Fujifier is an open-source application distributed outside the Mac App Store, macOS Gatekeeper attaches a quarantine flag (`com.apple.quarantine`) to files downloaded from the web. In macOS Sonoma (14) and macOS Sequoia (15), Gatekeeper blocks unnotarized apps by default with this dialog.

To open Fujifier on macOS:
1. **Method 1 (System Settings — Recommended):**
   - Try opening Fujifier once (you will see the message). Click **Done** or **Cancel**.
   - Open **System Settings ** $\rightarrow$ **Privacy & Security**.
   - Scroll down to the **Security** section where it states *"Fujifier was blocked to protect your Mac"*.
   - Click **Open Anyway** and confirm with your password or Touch ID.
2. **Method 2 (1-line Terminal Command):**
   - Open the **Terminal** app and run:
     ```bash
     xattr -cr /Applications/Fujifier.app
     ```
     *(Or if Fujifier is still in your Downloads folder: `xattr -cr ~/Downloads/Fujifier.app`).*
   - Fujifier will launch immediately.
</details>

---

## 🤝 Contributing

Contributions, bug reports, and feature requests are warmly welcomed!
- 🐛 Found a bug? Open an issue on our [Issue Tracker](https://github.com/ip-web/Fujify/issues).
- 💡 Have a feature idea? Start a discussion or submit a Pull Request.

---

## 📜 Credits & Acknowledgments

Fujifier is built upon world-class open-source libraries:
- **The DNGLab Project** for [DNGLab](https://github.com/dnglab/dnglab) (LGPL v2.1).
- **Avalonia UI** team for the cross-platform UI framework (MIT License).

---

## ⚖️ Legal Disclaimer

Fujifier is an independent open-source project and is not affiliated with, endorsed by, or sponsored by FUJIFILM Corporation, Adobe Inc., or Capture One A/S. "Fujifilm", "Fujinon", and individual simulation names (such as Provia, Velvia, Astia, Classic Chrome, Classic Neg, Nostalgic Neg, Eterna, Reala Ace, Acros) are trademarks or registered trademarks of FUJIFILM Corporation. "Adobe", "Lightroom", and "Camera Raw" are registered trademarks of Adobe Inc. "Capture One" is a registered trademark of Capture One A/S. All trademarks, brand names, and model designations are referenced solely for descriptive, educational, and interoperability purposes.

---

## 📄 License

This project is licensed under the **GNU General Public License v3.0**. See the [LICENSE](LICENSE) file for full details.
