# GameOS — Engineering & Agent Context

This document provides complete technical context for contributors and AI coding agents working in this repository.

## 1. Design Constraints & Runtime Environment

- **Compiler Target:** Built natively with Windows `.NET Framework 4.8` C# 5.0 (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`) via `build.ps1`, without requiring `.NET SDK` or Visual Studio installs on target machines.
- **Strict C# 5.0 Syntax Rule:** All `.cs` files **must** remain strictly compatible with C# 5.0 (`csc.exe` v4.0.30319) and Mono `mcs`:
  - **Do NOT use** C# 6+ features (`?.` null-conditional, `$""` string interpolation, expression-bodied members `=>` on methods/properties, `nameof(...)`, `out var`, `using` declarations, target-typed `new()`, file-scoped namespaces).
  - Lambda expressions (`=>`) and `async`/`await` (`Task`) ARE supported in C# 5.0.
- **Zero-Dependency Vanilla Frontend:** `src/App/UI/` (`index.html`, `styles.css`, `app.js`) uses pure HTML/CSS/JS with zero build tools or npm dependencies, embedded directly as Win32 manifest resources inside `GameOS.exe` (`UI.index.html`, `UI.styles.css`, `UI.app.js`, `UI.favicon.ico`).
- **Portability First:** Never write application settings, cache, or library state to Windows Registry or `%APPDATA%` when `portable.cfg` exists (or `unins000.exe` is absent). All state lives inside `<AppDir>/Data/`.

---

## 2. Module Map & Key Symbols

### `src/PlayniteCompat/PlayniteSDKModels.cs`
- Defines Playnite.SDK-compatible contracts without requiring Playnite binaries at runtime:
  - `Playnite.SDK.IPlaynitePathsAPI`
  - `Playnite.SDK.Models.Game`, `GameCandidateExe`, `PlaySession`, `GameAction`, `Program`, `UninstallProgram`, `TrackingMode`.

### `src/Core/` → `GameOS.Core.dll`
- **`PortablePaths.cs` (`PortablePaths`):** Resolves `DataRootPath`, `LibraryFilePath`, `ConfigFilePath`, `ArtworkCachePath`, `IconsCachePath`, `LogsPath`. `ResolvePortablePath(storedPath, relativeToAppDrive, volumeSerial)` remaps moved external drives dynamically using both same-drive relative paths and Win32 `GetVolumeInformation` serial numbers.
- **`JsonHelper.cs` (`JsonHelper`, `AppLogger`):** Uses `System.Web.Script.Serialization.JavaScriptSerializer` (`WriteJsonAtomic` writes `.tmp` then atomically replaces target).
- **`ConfigModels.cs` (`AppConfig`, `ScanPathEntry`, `LibraryFileModel`, `LibraryStats`):** Configuration and library JSON schemas.
- **`LibraryDatabase.cs` (`LibraryDatabase`):** Thread-safe (`_sync` lock) load/save/merge store, `RefreshRuntimeGameStates()`, `ComputeStats()`, `RemoveGame()`.
- **`GameScannerEngine.cs` (`GameScannerEngine`):**
  - `ScanAll(AppConfig, LibraryDatabase)`: Combines Windows Registry `Uninstall` entries (`GetUninstallPrograms`), Desktop `.lnk` targets (`GetDesktopShortcuts`), configured/auto-discovered roots (`CommonGameFolderNames`), Steam `.acf` manifests (`ScanSteamApps`), and Epic `.item` manifests (`ScanEpicApps`).
  - `DetectSubGameClusters`: Splits multi-game FitGirl repack bundles (such as *Far Cry 3 - Duology*) into separate game entries sharing root `unins000.exe`.
  - `ScoreAndRankExecutables`: Filters `HardExcludedExeRegex` (`unins*`, redist, crash handlers), penalizes `SecondaryUtilityExeRegex` (`updater`, `editor`, `launcher`), and scores by path depth, folder token match, PE `ProductName`, DirectX/64-bit tags, engine markers (`UnityPlayer.dll`, `Engine/Binaries`), shortcut targets, and size.
- **`IconAndMetadataService.cs` (`IconAndMetadataService`):**
  - `EnsureLocalIconAndArtwork`: Extracts 256×256 PNG icons from `.ico` or `.exe` via Win32 `SHGetFileInfo` / `Icon` and copies bundled local artwork (`cover.*`, `hero.*`, `logo.png`).
  - `FetchOnlineMetadata`: Fetches Steam Store assets (`library_600x900_2x.jpg`, `logo_2x.png`, `library_hero_2x.jpg`) and LaunchBox GamesDB fanart/logos (`DownloadHighestResolution`), skipped when `OfflineOnlyMode == true`.
- **`ProcessTracker.cs` (`ProcessTracker`):** Launches executables (`UseShellExecute = true`) and monitors child/re-spawned processes in the game's `InstallDirectory` via Win32 `OpenProcess` + `QueryFullProcessImageName` (~`400 ms` exit detection) without slow WMI polling.
- **`GameUninstaller.cs` (`GameUninstaller`):** Supports `"uninstaller"` (`unins000.exe` / Registry `UninstallString`), `"deleteFolder"`, and `"libraryOnly"`.
- **`XInputControllerService.cs` (`XInputControllerService`):** Background ~`16 ms` polling loop supporting `xinput1_4.dll` → `xinput1_3.dll` → `xinput9_1_0.dll` plus `winmm.dll` (`joyGetPosEx`) fallback for DirectInput/generic USB controllers; emits `connected`, `disconnected`, `action` events and triggers rumble via `PulseVibration`.

### `src/App/` → `GameOS.exe`
- **`Program.cs`:** Sets DPI awareness, resolves embedded/sibling DLLs and `WebView2Loader.dll` (`SetupPortableRuntimeResolution`), and handles CLI flags `--scan-only` and `--verify-ui <dir>`.
- **`MainForm.cs`:** Hosts Edge `WebView2` (`Microsoft.Web.WebView2.WinForms.WebView2`), maps `https://gameos.local/` to embedded `UI.*` resources and `https://gameos.cache/` to `Data/cache/`, handles fullscreen toggling, and runs `RunVisualAuditAsync` when `--verify-ui` is passed.
- **`WebBridge.cs`:** Async JSON RPC bridge (`getState`, `scanLibrary`, `launchGame`, `selectGameExe`, `browseGameExe`, `toggleFavorite`, `openGameFolder`, `uninstallGame`, `fetchMetadata`, `updateGameProperties`, `addScanPath`, `removeScanPath`, `updateSettings`, window controls).
- **`UI/app.js`, `UI/index.html`, `UI/styles.css`:** Minimal PlayStation × macOS interface (`Games` / `Favorites` / `Recent`), single-screen carousel + hero backdrop + logo/wordmark, live session timer, `•••` sheet overlays, and dynamic Keyboard / Xbox Controller prompt switching.

### `src/Installer/` → `GameOS-Installer.exe`
- **`InstallerProgram.cs` (`WizardForm`, `InstallerEngine`):** Classic Windows Setup Wizard (`< 1 MB`) embedding `payload.zip`. Supports zip-slip protection, `Data/` preservation during upgrades, UAC elevation prompt (`runas`) on `UnauthorizedAccessException`, WebView2 Runtime registry check + silent Evergreen Bootstrapper install when missing, and `--install-to <dir> [--no-shortcut]` CLI automation.

---

## 3. Build, Test, and CI Workflows

| Environment | Command | Output & Checks |
| :--- | :--- | :--- |
| **Windows Build & Test** | `powershell -ExecutionPolicy Bypass -File .\build.ps1` | Builds `dist/GameOS/*`, `dist/GameOS-Installer.exe`, runs `dist/tests/GameOS.Tests.exe` |
| **Linux Cross-Build & Test** | `./build.sh` | Cross-compiles all assemblies with Mono `mcs`, packages installer, runs `mono dist/tests/GameOS.Tests.exe` |
| **Headless Scan Check** | `GameOS.exe --scan-only` | Scans & outputs discovered library JSON cleanly without opening UI |
| **Automated UI Check** | `GameOS.exe --verify-ui <out-dir>` | Captures keyboard/controller/favorites PNG screenshots and axis-alignment JSON metrics |

### Repository Hygiene Rules
- **Never commit `dist/GameOS/` or `Data/` caches.** `.gitignore` excludes `dist/*` while keeping **`!dist/GameOS-Installer.exe`** tracked as the sub-1 MB distributable wizard.
- Keep `lib/webview2/` minimal: only the `net462` managed DLLs, `win-x64` native `WebView2Loader.dll`, `LICENSE.txt`, and `NOTICE.txt` are needed for offline compilation (`~0.9 MB` total).
