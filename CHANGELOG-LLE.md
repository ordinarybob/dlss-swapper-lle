# DLSS Swapper LLE changelog

## V1.0.5

### Windows NSIS installer data-safety hardening

- **Block overwriting portable installations (`package/NSIS/Installer.nsi`):** Added interactive (`OnDirectoryPageLeave`) and pre-flight section guards (covering silent `/S /D=...` installs as well) that reject installing into any folder containing a portable `StoredData` directory or an unmanaged `DLSS Swapper LLE.exe` without an installer `uninstall.log` (exiting with code `3` without touching disk or planting `uninstall.log`).
- **Eliminate blind `RMDir /r "$INSTDIR"` on upgrades:** Replaced recursive directory deletion during upgrades with `uninstall.log`-scoped file/directory removal (`RemoveLoggedFilesFromInstDir`), moved `uninstall.log` creation after all pre-flight checks, enforced the `"dlss"` path guard in silent mode, and preserved command-line `/D=...` targets in `.onInit`.

## V1.0.4

### End-to-end functional audit fixes (Linux, Windows, NSIS & shared core)

- **Ubuntu 25.10 / 26.04 LTS HarfBuzz native symbol isolation (`Program.PreloadIsolatedHarfBuzz`):** Eagerly loads bundled `libHarfBuzzSharp.so` with `RTLD_NOW | RTLD_LOCAL | RTLD_DEEPBIND` and registers a `NativeLibrary` resolver for `HarfBuzzSharp` before Avalonia/Skia loads system `libfreetype.so.6`, preventing `free(): invalid pointer` (`SIGABRT`) crashes caused by system `libharfbuzz.so.0` interposing `hb_ot_font_set_funcs`.
- **Linux portable tarball `.NET Runtime` notices (`Package-Portable.ps1` & CI):** Fixed `Get-ChildItem -Recurse` omitting hidden dot-prefixed `Acknowledgements/.NET Runtime/` on Linux by adding `-Force`, added post-archive `TarReader` notice verification and CI smoke-test checks for all seven required third-party notices, and added a `$(NetCoreRoot)` / `ThirdPartyNotices.txt` fallback in `DlssSwapper.Linux.Gui.csproj` so `DlssSwapper.Linux.Gui.Tests` passes cleanly on fresh machines without a prior `-r linux-x64` restore.
- **Windows `NVAPIHelper` reliability & startup safety:** Anchored `dlss_presets.json`, `dlss_d_presets.json`, and `dlss_g_presets.json` paths to `AppContext.BaseDirectory` (fixing preset-loading failures when launched from an alternate working directory), replaced `AsParallel().ToDictionary(...)` on the native `DriverSettingsSession` handle with sequential `TryAdd`, published `IsSupported = true` before `_isInitialized = true`, and switched `FindGameProfile` executable scanning to `Directory.EnumerateFiles` with `IgnoreInaccessible = true` and `AttributesToSkip = FileAttributes.ReparsePoint`.
- **Windows NSIS installer all-users scope & 64-bit registry view (`Installer.nsi`):** Added `SetRegView 64` and `UserInfo::GetAccountType` (`SetShellVarContext all` when elevated as Admin, `current` otherwise) in both `.onInit` and `un.onInit` so machine-wide installs under `C:\Program Files\DLSS Swapper LLE` register 64-bit `HKLM` Uninstall entries and All Users Start Menu shortcuts visible to non-admin accounts, while preserving legacy `HKCU` upgrade path lookup.
- **FSR 3.1 outdated triage & latest-release ordering (Windows & Linux):** Fixed FSR 3.1 version inversion where `1.0.2.38022` (FSR `3.1.2`) outranked `1.0.1.41314` (FSR `3.1.4`) by ordering and comparing FSR 3.1 releases by `DisplayVersion`/`InternalName` before `VersionNumber`, short-circuiting exact MD5 matches, and matching DLSS v1 major lines on Linux `GameTriageFilter.HasUpdatesAvailable`.
- **Shared input hardening:** Restricted `VersionTextComparer` digit matching from `\d+` to ASCII `[0-9]+` so non-ASCII Unicode digits never throw `FormatException` in `BigInteger.Parse`, and rejected Windows UNC/device `workingDirectory` paths in `ManualLaunchManifest.Validate` before calling `Directory.Exists`.
- **Linux GUI cancellation & live triage refresh:** Propagated `_lifetime.Token` to `OverlappingRootScheduler.RunAsync` in `MainWindow.BatchRestore.cs` and called `ApplyGameView()` after `SetScanResult` across batch update, single-game update/restore, Streamline, and reload flows so active triage filters and version sorts update immediately.

## V1.0.3

### Arbitrary user tags, batch tagging, triage filters & GUI batch restore

- **Arbitrary tags, batch tagging, sort & filter by tag (Windows & Linux):** Added shared `GameTagRules` (`DlssSwapper.Shared`) with case-preserving normalization, length/count validation, trimming-safe JSON serialization, and filter/sort helpers. Both Windows (`tags` SQLite column) and Linux (`state.json` preferences) support per-game tag editing (`Edit tags…` in right-click menu and game details), multi-game batch tagging (`Tags…` in the Batch Selection bar: add, remove, or clear-first), tag badges, sorting by **Tag (A–Z)**, and filtering by one or more tags or **Untagged**.
- **Large-library triage filters (Windows & Linux):** Expanded the Filter flyout on both platforms with **Status** filters (*Only games with updates available*, *Only modified games (backups present)*), **Technology** filters (*DLSS*, *DLSS Frame Generation*, *DLSS Ray Reconstruction*, *FSR 3.1*, *XeSS*, *Streamline*), dynamic **Tags** checkboxes, and a **Clear filters** action.
- **GUI Batch Restore (Windows & Linux):** Added a **Restore backups** action to the Batch Selection toolbar on both platforms to restore `.dlsss` DLL backups (and optional Streamline original backups) across selected games in parallel with confirmation, history logging, rescan, and per-game summary reports.

### Windows responsiveness & offline resilience

- **Background NVAPI initialization:** Moved synchronous `nvapi64.dll` loading, `NVIDIA.Initialize()`, and `DriverSettingsSession` profile enumeration off the UI thread into idempotent `NVAPIHelper.InitializeAsync()` warmed at startup, eliminating startup stalls on systems with large NVIDIA driver profile databases while keeping preset selectors live-updated.
- **Bounded offline manifest refresh:** Added a 15-second linked timeout to `DLLManager.UpdateManifestAsync()` so offline or captive-portal launches fail fast instead of hanging on the shared 30-minute download client timeout.

### Linux Steam launch sync, Proton NGX discovery & CLI parity

- **Safe Steam `localconfig.vdf` Launch Options preset sync:** Added `SteamLaunchOptionsSync` to sync `dxvk-nvapi` (`DXVK_NVAPI_DRS_SETTINGS`) overrides directly into Steam `userdata/*/config/localconfig.vdf` via span-based editing (preserving unrelated VDF bytes and user wrappers like `mangohud`/`gamemoderun`/`%command%` args), refusing writes if Steam is running (`/proc` + `steam.pid`), and writing `.lle-bak` backups before atomic replacement. Exposed in `GameDetailsWindow`, `SettingsPage`, and `dlss-swapper-linux preset sync-steam [--dry-run]`.
- **Proton `compatdata`, Wine & Bottles NGX OTA model discovery:** Extended `NgxModelDiscovery.DiscoverAll` and `NgxModelImportWindow` to scan Proton `compatdata/*/pfx`, configured Wine prefixes, and Bottles prefixes for NVIDIA NGX OTA model caches, deduplicating identical `(Type, Md5)` candidates across prefixes.
- **Linux CLI parity:** Added `tag list|show|add|remove|clear`, repeatable `--tag <TAG>` selector/filter across `discover`/`scan`/`update`/`restore`/`tag`, `state add-lutris-dir|remove-lutris-dir|add-bottles-dir|remove-bottles-dir`, `preset sync-steam [--dry-run]`, `catalog refresh`, and `catalog import <PATH...>`.

### Packaging & CI

- **Windows NSIS installer in CI & automated releases:** Wired `build_Installer.cmd` + `package_Installer.cmd` into `.github/workflows/build-lle.yml`, verifying zero `.pdb` symbols and valid PE output and publishing `DLSS.Swapper-LLE-<version>-windows-x64-installer.exe` alongside the Windows portable ZIP, Linux portable tarball, and `SHA256SUMS.txt`.
- **Dependency security update:** Updated `YamlDotNet` from `18.1.0` to `18.1.2` across Windows and Linux to address `GHSA-r5w3-c3gf-w53h`.
- **Built-in hung-test resolver:** Added `scripts/Invoke-TestSuite.ps1` (`--blame-hang` timeout + automatic `Sequence.xml` hung-test annotation/reporting) across all four test suites in CI plus an in-process 60-second fail-fast watchdog in `AvaloniaHeadlessFixture`.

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
