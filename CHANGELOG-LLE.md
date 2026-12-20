# DLSS Swapper LLE changelog

## V1.0.2

### Upstream v1.2.7.0–v1.2.8.0 functional and security parity

- **Manifest ECDSA P-384/SHA-384 signature verification:** Added shared `ManifestSignatureVerifier` (`DlssSwapper.Shared`) verifying downloaded and on-disk `manifest.json` signatures on both Windows and Linux before accepting or replacing the catalog. Automatically refreshes older on-disk catalogs when a newer signed bundled `static_manifest.json` ships.
- **Bundled manifest synced:** Updated `src/Assets/static_manifest.json` from upstream (`manifest_signature_ecdsa_date` `2026-12-20T02:15:48Z`, DLSS `310.9.16.0`), locked to LF via `.gitattributes` to preserve byte-exact signature validity.
- **Epic Games Store v2 (`com.epicgames.eglv2`) & local image cache:** Added discovery for `installations.jsonl`, `cache/prod/catalog-cache.json`, and local `images/<md5>.jpg` covers alongside legacy `.item` manifests on both Windows (`EpicGamesStoreLibrary`, `local_cache_image` column) and Linux Wine prefixes (`EpicDiscovery`).
- **Ubisoft Connect new manifest fallback:** Picks the newest existing `configurations` cache and falls back to `uplay_install.state` protobuf field 22 (`game_name`) via zero-dependency `UbisoftInstallStateReader`, then directory name, on both Windows and Linux Wine prefixes when `configurations` is absent or missing an install ID.
- **DLSS FG Preset C & translation fixes:** Enabled DLSS Frame Generation Preset C (`0x00000003`), added `0x00FFFFFE` (`Always use latest`) translation handling in `PresetOption`, and refreshed translated RR/FG preset names in `NVAPIHelper`.
- **Replaced `SixLabors.ImageSharp 3.1.12` with `SkiaSharp 3.119.4`:** Eliminates all six Windows NuGet vulnerability warnings (`NU1902`/`NU1903`) and removes the ImageSharp license-key requirement using MIT-licensed `SkiaSharp` (matching Linux).

### Cross-platform LLE features

- **Linux DLSS preset overrides (`dxvk-nvapi`):** Added per-game and global DLSS Super Resolution (`A`–`M`/`latest`), Ray Reconstruction (`A`–`F`/`latest`), and Frame Generation (`A`–`C`/`latest`) preset controls persisted in `state.json`, automatically merged into `DXVK_NVAPI_DRS_SETTINGS` for Wine/Proton/Provider launches without overwriting unrelated user keys, copyable Steam launch options (`DXVK_NVAPI_DRS_SETTINGS="..." %command%`), CLI `preset show|set|clear` commands, and controls in `GameDetailsWindow`, `BatchUpdateWindow`, and `SettingsPage`.
- **Linux Lutris & Bottles auto-discovery:** Added `GameProvider.Lutris` (read-only `pga.db` via `sqlite-net-e` + YAML enrichment/fallback + cover art) and `GameProvider.Bottles` (`bottle.yml` `External_Programs` + Wine `drive_c` resolution), supporting native and Flatpak installs, custom directories, library toggles, and native/Flatpak launching.
- **LLE update notifier:** Added shared HTTPS/GitHub-validated `LleUpdateChecker` checking `ordinarybob/dlss-swapper-lle/releases/latest` with opt-out startup check, dismissible update banners, manual check buttons in Settings, and browser-open links (no auto-downloading or execution of binaries) on both Windows and Linux.
- **Notices & tests:** Bundled `SQLite-net` and `SQLitePCLRaw` license notices in Linux portable output, stripped leaked `libSkiaSharp.pdb` (~84 MB) from Windows Release packaging, added packaged-binary CI smoke checks to `build-lle.yml`, and added comprehensive xUnit coverage for shared primitives, manifest signature refresh, EGS v2, Ubisoft fallback, `LinuxDlssPresets`, Lutris/Bottles discovery, and headless Avalonia GUI controls.

## V1.0.1

### Security, reliability, and concurrency hardening

- **Shared core & Streamline engine:** Fixed PE version/resource/icon parsing (`IsDebug`, binary `wType == 1` blocks, translation selection, direct `PEMemoryBlock` traversal without the 16 MiB `.rsrc` copy limit), Ubisoft protobuf varint skipping, `ManualLaunchManifest` validation/exclusion scoping (`installRoot`), Streamline symlink boundary scoping (Bazzite/Silverblue `/home -> /var/home` safe) and archive size caps (128 MiB/DLL, 512 MiB/archive), GitHub HTTPS download host allowlisting, and cross-process `.prepare.lock` serialization. Extracted shared `TitleNormalizer`, `FastScanPatternGraph`, `OverlappingRootScheduler`, and `StreamlineReleaseStore`.
- **Windows:** Fixed `WinTrust` unmanaged `WVT_STATE_DATA` leak, SQLite WAL/`busy_timeout` initialization (`ExecuteScalar<int>`), transactional multi-DLL rollback and locking in `Game`, `GameAssetPathIndex` failed fast-scan fallback, `GameDatabaseWriteBatch` retry retention, `GameCoverHydrationQueue` targeted FIFO wakeups, `DLLManager` path traversal sanitization and inverted check fix, `FileDownloader` post-redirect HTTPS/progress fixes, `AppDataReset` invariants & confirmation, `ProxySettings` username-only authentication alignment, `FakeContentDialog`/`EasyContentDialog` lifecycle fixes, and `BuildInfo` `SourceRevisionId` embedding.
- **Linux CLI, state & Avalonia GUI:** Added `-ignore-crl` and automatic system `osslsigncode` `PATH` fallback in `DllSignatureVerifier` (with `ENOEXEC`-only `Win32Exception` fallback), Authenticode verification parity across CLI/GUI workflows, split atomic persistence (`state.json`, `discovery-cache.json`, `history.json`), private `XDG_RUNTIME_DIR` single-instance Unix socket, virtualized `MainWindow` list/grid views, bounded cover bitmap LRU cache, immediate `SettingsPage` persistence, `StreamlineGameWindow` startup cancel-on-close & recovery banner, and consolidated `LaunchSuggestions` onto `ManualLaunchManifest.RankCandidates`.

### Packaging, CI, tests, and cleanup

- Fixed `DLSS Swapper.sln` (added all missing projects including `DlssSwapper.Linux.StateWorker`), dynamic native runtime notice harvesting in `DlssSwapper.Linux.Gui.csproj`, `Package-Portable.ps1` portability, NSIS upgrade/uninstall prompt safety and trailing-backslash normalization, `-p:SourceRevisionId` in Windows build scripts, and executable bit on `linux/Runtime/tools/osslsigncode`.
- Migrated all four test suites (`DllRegistry.Tests`, `DialogLifecycle.Tests`, `DlssSwapper.Linux.Tests`, `DlssSwapper.Linux.Gui.Tests`) to xUnit (`2.9.3`), passing **290/290** tests across Windows and Linux with zero compiler warnings.
- Completed post-fix cleanup and refactoring: `DllFamilyRegistry` deduplication across Windows callers, snapshot accessor consistency across Linux GUI, dead-code/unused-`using` removal, shared `DialogUi` and `SharedInternalHelpers`, and exact-match localization re-wiring.

## V1

### Ultra fast library scanning and parsing

- Reads launcher records and scans game folders in parallel: first library scan takes ~15 seconds for a 4,000-game Steam library, with cached reloads instantaneous.
- Adaptive Fast Scan checks known DLL locations; Deep Scan searches complete game folders and learns new locations.
- Adjustable numbers of simultaneous game scans, cover loads and game updates, plus the number of entries added to the screen together. HDD mode reduces simultaneous scans and cover loads for mechanical drives.
- Finds installed games when Steam library indexes are missing or outdated and retains cached entries when a launcher is unavailable.
- Finds covers for manually added games and reuses images already cached by Steam or LLE.

### Native Linux support

- Native x64 desktop application for scanning libraries, importing games in batches, configuring launch executables, updating DLLs and restoring originals.
- Command-line discovery, scanning, DLL updates and restoration using the same saved library as the desktop.
- Finds games in native/Flatpak Steam, Legendary/Heroic and supported launchers in configured Wine prefixes.
- Desktop selection and download of Streamline SDK releases; desktop and terminal operations to inspect, replace, restore and recover game-local Streamline components.

### Manual multi-game import

- Import all games inside a parent folder or select several game folders in one operation.
- Skip duplicate library entries and scan the imported games for supported DLLs.
- Show added, already-present and failed import counts in the Windows import summary.

### Automatic executable detection and batch launch setup

- Optionally scan the entire imported batch and automatically preselect suggested launch executables.
- Review every game together and save all selections in one window, with per-game executable, argument and working-folder overrides.

### Interface and batch updates

- Vertical navigation, grouped Games commands and scrollable dialogs that fit smaller windows. Cover cards resize to fill the window; games can be sorted by name or DLSS version.
- One-click latest-version selection for all detected DLL types and simultaneous updates across selected games. Files already current are skipped; per-game results can be copied or saved.
- Windows batch preset changes check for the matching DLSS component and NVIDIA driver profile, then report changed, already-selected, skipped or failed settings.
- Remove several games from the library at once; excluded launcher games stay hidden after a rescan.
- One Windows Library progress bar combines simultaneous downloads, with percentage and received/total size.
- Reset saved library data, settings and application caches.

### Streamline

- Download a selected NVIDIA Streamline SDK release and apply its component DLLs to one or several games.
- Compare installed, replacement and original versions before upgrading or downgrading.
- Preserve original files across version changes, roll back a failed update and retain recovery files for interrupted updates.

See the [complete feature list](docs/FEATURE_CLUSTERS.md) for platform details and
source files, and [upstream contributions](docs/COMMITS.md#upstream-imports-and-adaptations) for imported changes and credits.
