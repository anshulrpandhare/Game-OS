<div align="center">

<img src="docs/screenshots/app-icon.png" alt="GameOS Icon" width="112" />

# GameOS

**A portable, zero-bloat PC & FitGirl Repack game launcher inspired by PlayStation × macOS — packaged into a standalone `< 1 MB` Windows Setup Wizard.**

[![CI (Windows & Linux)](https://github.com/YOUR_USERNAME/GameOS/actions/workflows/ci.yml/badge.svg)](https://github.com/YOUR_USERNAME/GameOS/actions/workflows/ci.yml)
![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0a84ff)
![Installer](https://img.shields.io/badge/installer-%3C%201%20MB%20portable-30d158)
![License](https://img.shields.io/badge/license-MIT-blue)

</div>

---

## Screenshots

### Home Library — Desktop (Keyboard & Mouse)
![GameOS Keyboard View](docs/screenshots/home-keyboard.png)

### Home Library — Controller Mode (XInput / DirectInput)
![GameOS Controller View](docs/screenshots/home-controller.png)

### Portable Windows Setup Wizard (`< 1 MB`)
<div align="center">
  <img src="docs/screenshots/setup-wizard.png" alt="GameOS Windows Setup Wizard" width="520" />
</div>

---

## Why GameOS?

Keeping PC games and FitGirl Repacks on an external HDD or multiple drives usually means digging through folders (`bin/`, `Binaries/Win64/`, `_Redist/`) just to find the right executable — or installing heavy launchers that scatter files across AppData and the Windows Registry.

**GameOS** solves this with a single portable folder and a minimal console-grade UI:

- **True External Drive Portability (`portable.cfg`):** Stores all game data, artwork caches, icons, and playtime logs inside its own `Data/` folder. Drive-relative path resolution + NTFS volume-serial tracking (`PortablePaths`) automatically remap games even if Windows assigns your HDD a new drive letter on another PC.
- **Smart Repack & Storefront Auto-Detection:**
  - Automatically scans common folders (`Games`, `FitGirl Repacks`, `FitGirl`, `Repacks`, `PC Games`) plus **Steam** (`appmanifest_*.acf`) and **Epic Games** (`.item` manifests).
  - Splits multi-game packs (e.g., *Far Cry 3 - Duology* → *Far Cry 3* + *Far Cry 3: Blood Dragon*).
  - Filters out junk executables (`unins000.exe`, `UnityCrashHandler64.exe`, `QuickSFV.EXE`, `dxwebsetup.exe`, `vcredist*`) and scores real launch executables cleanly without ignoring small Unity/Ubisoft stub launchers.
- **Dynamic Keyboard / Controller UI:**
  - Supports **XInput** (Xbox controllers, slots `0–3`) + **WinMM/DirectInput** fallback + Chromium Gamepad API.
  - Dynamically switches bottom footer button glyphs and shows/hides the top `Controller` badge when hardware connects or disconnects.
- **Playtime, Sessions & Flexible Uninstaller:**
  - Tracks total playtime, session history, and install size using low-overhead Win32 process handles (`OpenProcess` + install-directory sweep, detecting exits in `< 400 ms`).
  - Uninstall directly from the `•••` menu via official `unins000.exe` / Registry uninstaller, full folder delete, or library-only removal.
- **Offline-First + Clean High-Res Art:**
  - Extracts crisp `256×256` EXE icons and local `cover.jpg` / `hero.jpg` / `logo.png` offline; optionally fetches digital Steam Store artwork & LaunchBox 1080p/4K hero art.

---

## Quick Start (End Users)

1. Download or copy **[`dist/GameOS-Installer.exe`](dist/GameOS-Installer.exe)** (`< 1 MB` self-contained Windows Setup Wizard — no companion files needed).
2. Double-click `GameOS-Installer.exe`, pick your local drive or external HDD (e.g., `D:\GameOS`), and click **Install**.
3. Open `GameOS.exe` — your installed games scan automatically into your library.

> **Silent / CLI install (for automation):**
> ```powershell
> .\GameOS-Installer.exe --install-to "D:\GameOS" --no-shortcut
> ```

---

## Project Structure

```text
Game OS/
├── .github/workflows/
│   ├── ci.yml                  # GitHub Actions: Windows (.NET 4.8) + Linux (Mono) build & tests
│   └── release.yml             # Tagged release builder (Windows portable zip + installer)
├── assets/
│   └── GameOS.ico              # Multi-resolution Win32 application icon (16px..256px)
├── dist/
│   └── GameOS-Installer.exe    # Standalone <1 MB Windows Setup Wizard (payload bundled inside)
├── docs/screenshots/           # UI & Setup Wizard screenshots
├── lib/webview2/               # Minimal Edge WebView2 SDK assemblies + Microsoft LICENSE/NOTICE
├── src/
│   ├── PlayniteCompat/         # Playnite.SDK-compatible domain & scanner interfaces
│   ├── Core/                   # Scanner, DB, ProcessTracker, Uninstaller, Metadata, XInput
│   ├── App/                    # WinForms + Edge WebView2 host, WebBridge, and HTML/CSS/JS UI
│   └── Installer/              # Native Windows Setup Wizard + payload extractor + WebView2 bootstrapper
├── tests/
│   └── GameOSTests.cs          # Unit & integration tests for scanner, DB, paths, and controller poll
├── build.ps1                   # Windows build & test script (.NET Framework 4.8 csc.exe)
├── build.sh                    # Linux cross-build & Core test runner (Mono mcs + mono)
├── CONTEXT.md                  # Engineering architecture & AI/contributor context guide
└── LICENSE                     # MIT License + third-party notices
```

---

## Building From Source

### Windows 10 / 11 (`.NET Framework 4.8` — zero SDK install required)

Uses Windows' built-in C# 5.0 compiler (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`):

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Outputs:
- `dist/GameOS/GameOS.exe` & `dist/GameOS/GameOS.Core.dll`
- `dist/GameOS-Installer.exe` (`< 1 MB`)
- Runs `dist/tests/GameOS.Tests.exe`

### Linux (Cross-Compile & Core Test Suite via Mono)

Useful for CI checks or developing Core logic without Windows:

```bash
sudo apt-get update && sudo apt-get install -y mono-complete zip
chmod +x ./build.sh
./build.sh
```

Compiles `GameOS.Core.dll`, cross-compiles `GameOS.exe` and `GameOS-Installer.exe`, and executes `mono dist/tests/GameOS.Tests.exe`. *(Note: Launching the `GameOS.exe` GUI requires Windows 10/11 + Edge WebView2 Runtime.)*

---

## Controls

| Action | Keyboard / Mouse | Controller (Xbox / Generic USB) |
| :--- | :--- | :--- |
| Launch Game / Confirm | `Enter` / `Space` / Click | `A` |
| Browse Games | `←` `→` / Scroll / Click | D-Pad / Left Stick `←` `→` |
| Game Options (`•••`) | `M` | `X` |
| Search Library | `/` | `Y` |
| Switch Tabs (`Games` / `Favorites` / `Recent`) | Click Tab | `LB` / `RB` |
| Settings | Gear Icon | `Start` (`Menu`) |
| Toggle Fullscreen | `F11` | `Back` (`View`) |
| Close Overlay / Back | `Esc` | `B` |

---

## CLI Utilities

- `GameOS.exe --scan-only` — Runs headless library scan + artwork enrichment and prints JSON summary.
- `GameOS.exe --verify-ui <output-dir>` — Captures automated UI alignment metrics & verification screenshots.
- `GameOS-Installer.exe --install-to <dir> [--no-shortcut]` — Performs silent portable extraction.

---

## License

Released under the **MIT License** — see [LICENSE](LICENSE).
Playnite SDK model contracts in `src/PlayniteCompat/` follow Playnite's MIT SDK conventions; Microsoft Edge WebView2 redistributables under `lib/webview2/` are governed by `lib/webview2/LICENSE.txt`.
