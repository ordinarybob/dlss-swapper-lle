# DLSS Swapper LLE changelog

## V1.0.6

Fixes layout overlaps, control sizing, scrollbar clearance, and button behavior across the Linux desktop app.

### Fixes

- **Cleaner Games toolbar and header.** Widened toolbar buttons so labels wrap cleanly without splitting words, replaced tiny arrow symbols with crisp dropdown arrows, removed the misleading arrow from the Batch button, and added a clear highlighted state when Batch mode is active.
- **No more overlapping batch bar or warning banners.** Separated the card-size and batch-action strip from its divider line, widened the card-size dropdown so numbers are no longer cut off, allowed warning banners to span the full width of the window, and added a persistent status bar at the bottom of the Games page so button feedback is always visible.
- **Fixed Library tabs and DLL cards.** Library family tabs now wrap into neat rows so every family—including Streamline SDK—stays visible and clickable at any window size. Release cards no longer show oversized selection boxes, wrap cleanly into multiple rows, and have larger action buttons.
- **Readable Settings and Game Details.** Added scrollbar clearance so scrollbars no longer cover buttons or input boxes, widened number inputs in Settings, made DLSS preset pickers stack cleanly in narrower Game Details windows, kept action feedback visible outside the scroll area, and highlighted favorite/hidden toggles.
- **More responsive buttons and navigation.** Fixed hover, pressed, and active button styling across dark and light themes, centered button labels across dialogs, kept Library and Settings navigation usable while scans are running, ensured Settings changes save cleanly when switching pages, prevented accidental card clicks when dragging off a card, and made Restore Original DLLs disable its Close button while inspection is still running.
- **Tidier dialogs.** Right-sized confirmation prompts so short messages no longer open in mostly empty windows, balanced dialog action buttons, and added scrollbar clearance across tagging, history, launch setup, proxy, and model import windows.

## V1.0.5

Protects existing portable folders when using the Windows installer.

### Fixes

- **Portable folder protection in the Windows installer.** The installer now refuses to install into a folder that already contains a portable copy or `StoredData` folder, preventing your portable library, settings, and downloaded DLLs from being deleted.
- **Safer Windows installer upgrades.** Upgrading an existing installation now removes only the files installed by the previous version instead of wiping the whole folder, leaving any other files in that directory untouched.
- **Custom install path fixes.** Command-line install directory overrides (`/D=`) and folder-name safety checks now work consistently for both interactive and silent installs.

## V1.0.4

Reliability and bug-fix release for Linux desktop startups, Windows NVIDIA presets, the Windows installer, and FSR 3.1 update detection.

### Fixes

- **Fixed Linux desktop crash on Ubuntu 25.10 and 26.04.** Resolved a startup crash caused by a conflict between the bundled text-shaping library and newer system libraries on recent Linux distributions.
- **Fixed Windows NVIDIA preset loading from alternate launch folders.** Presets now load reliably even when the app is launched from a shortcut or script whose working folder differs from the app folder, and driver profile loading and game folder scanning are more resilient to inaccessible folders and symlinks.
- **Fixed Windows installer Start Menu shortcut and Apps list visibility.** Elevated installs now register the Start Menu shortcut and Add/Remove Programs entry for all users instead of only the administrator account.
- **Fixed FSR 3.1 "updates available" detection (Windows & Linux).** FSR 3.1 releases are now compared by their actual FSR version (so 3.1.4 is no longer treated as older than 3.1.2), and DLSS v1 games on Linux are no longer flagged against incompatible DLSS 2/3/4 versions.
- **Immediate list refresh on Linux.** Active filters and version sorting now update right away after swapping, restoring, reloading, or updating Streamline files, and cancelling a batch restore stops remaining work cleanly.
- **Complete Linux third-party notices.** Fixed an archive packaging bug that omitted the .NET Runtime license notices from the Linux download.

## V1.0.3

Adds custom game tags, batch tagging, library triage filters, batch backup restore, Steam launch-option preset syncing on Linux, and a Windows installer.

### Highlights

- **Custom tags and batch tagging (Windows & Linux).** Add your own tags to individual games or tag many games at once from the batch bar, sort your library by tag, and filter by one or more tags or untagged games.
- **Library triage filters (Windows & Linux).** Filter large libraries down to games with updates available, games with active backups, or specific upscaler technologies (DLSS, DLSS Frame Generation, DLSS Ray Reconstruction, FSR 3.1, XeSS, and Streamline), with a one-click clear button.
- **Batch restore in the desktop app (Windows & Linux).** Restore original DLL and Streamline backups across multiple selected games at once with confirmation, history logging, and a per-game summary.
- **Faster Windows startup and offline handling.** NVIDIA driver profiles now load in the background instead of stalling startup, and offline catalog checks time out after 15 seconds instead of hanging.
- **Steam launch-option preset sync on Linux.** Sync your DLSS preset overrides directly into Steam launch options while preserving your existing wrappers and arguments (such as `mangohud` or `gamemoderun`), with automatic backups and a safety check when Steam is running.
- **Proton, Wine, and Bottles NGX model discovery on Linux.** Automatically finds NVIDIA NGX models inside Proton, Wine, and Bottles prefixes for import.
- **Expanded Linux terminal commands.** Added terminal commands for managing tags, filtering operations by tag, adding/removing Lutris and Bottles folders, syncing Steam presets, and refreshing or importing DLL catalogs.
- **Windows installer download.** Releases now include a standard Windows installer alongside the Windows portable ZIP and Linux archive.
- **Dependency security update.** Updated `YamlDotNet` to `18.1.2` to pick up the upstream security fix.

## V1.0.2

Brings upstream DLSS Swapper 1.2.7–1.2.8 catalog and launcher improvements together with Linux DLSS preset overrides, Lutris and Bottles support, and update notifications.

### Highlights

- **Verified DLL catalog & latest bundled manifest.** Downloaded and local DLL catalogs are now cryptographically verified before use, and the bundled offline catalog is updated through DLSS 310.9.16.0.
- **Epic Games Store v2 and Ubisoft Connect support (Windows & Linux).** Recognizes the newer Epic Games Launcher format and cached game artwork, and recovers Ubisoft Connect game titles even when launcher cache files are missing.
- **DLSS Frame Generation Preset C.** Adds Preset C and improved "NVIDIA recommended" preset labels on Windows.
- **Linux DLSS preset overrides.** Set global or per-game DLSS Super Resolution, Ray Reconstruction, and Frame Generation presets on Linux—applied automatically to Wine/Proton/launcher starts and ready to copy as Steam launch options, with both desktop and terminal controls.
- **Linux Lutris and Bottles auto-discovery.** Automatically finds and launches games from native and Flatpak Lutris and Bottles installs, with cover art and custom directory support.
- **Update notifications (Windows & Linux).** Checks GitHub Releases for newer LLE versions with a dismissible banner, a manual check button in Settings, and an option to disable startup checks.
- **Debug symbols excluded from Windows packages.** Stopped debug symbol files from shipping in the Windows portable archive (avoiding ~26 MB of extra bloat compared to an unstripped build).

## V1.0.1

Stability, security, and performance polish across Windows and Linux.

### Highlights

- **Safer DLL and Streamline updates.** Improved rollback and locking when updating multiple DLLs at once, better protection against symlinks and oversized downloads, and full compatibility with immutable Linux distros such as Bazzite and Silverblue.
- **More reliable Windows library and downloads.** Fixed signature-verification handle leaks, improved database reliability during large scans, preserved failed writes for retry, and improved proxy and download redirect handling.
- **Smoother Linux desktop and CLI.** Virtualized large game lists and cover caches for lower memory use, fixed bundled signature verification out of the box, improved single-instance window activation, and made settings save immediately.
- **Cleaner Steam and launcher handling.** Improved executable detection for manual games, safer cached game cleanup when launchers are unavailable, and better handling of large game executable resources.

## V1.0.0

### Ultra fast library scanning and parsing

- Reads launcher records and scans game folders in parallel: first library scan takes ~15 seconds for a 4,000-game Steam library, with cached reloads instantaneous.
- Adaptive Fast Scan checks known DLL locations; Deep Scan searches complete game folders and learns new locations.
- Adjustable numbers of simultaneous game scans, cover loads and game updates, plus the number of entries added to the screen together. HDD mode reduces simultaneous scans and cover loads for mechanical drives.
- Finds installed games when Steam library indexes are missing or outdated and retains cached entries when a launcher is unavailable.
- Finds covers for manually added games and reuses images already cached by Steam or LLE. Windows portable copies can share a cover cache on the game-library drive.

### Native Linux support

- Native x64 desktop application for scanning libraries, importing games in batches, configuring launch executables, updating DLLs and restoring originals.
- Command-line discovery, scanning, DLL updates and restoration using the same saved library as the desktop.
- Finds games in native/Flatpak Steam, Legendary/Heroic and supported launchers in configured Wine prefixes.
- Desktop selection and download of Streamline SDK releases; desktop and terminal operations to inspect, replace, restore and recover game-local Streamline components.

### Manual multi-game import

- Import all games inside a parent folder or select several game folders in one operation.
- Skip duplicate library entries and scan the imported games for supported DLLs.

### Automatic executable detection and batch launch setup

- After import, choose launch setup to scan all added games for executables.
- Review and change suggestions in one window, set per-game launch arguments and working folders, then save the whole batch.

### Redesigned interface and game actions

- Vertical navigation, grouped toolbars, resizable cover cards and dialogs that fit smaller windows.
- Sort games by name or DLSS version and access update-all from a game's right-click menu.
- Remove several games from the library at once; excluded launcher games stay hidden after a rescan.

### One-click update-all, parallel batch updates, and Streamline

- Select the latest versions for all detected DLL types at once and update several games simultaneously. Skip files already current and copy or save per-game results. Windows preset changes check for matching DLSS components and NVIDIA driver profiles.
- Download a selected Streamline SDK release, compare current and replacement component versions, then upgrade or downgrade one or several games. Restore original files or recover interrupted updates.
- Combined Windows Library progress bar shows simultaneous downloads, with percentage and received/total size.

### Credits

Based on [DLSS Swapper v1.2.5.0](https://github.com/beeradmoore/dlss-swapper/releases/tag/v1.2.5.0), with selected fixes, DLL catalog updates and translations from later upstream releases.
The batch-selection foundation comes from RafaelHGOliveira's
[PR #913](https://github.com/beeradmoore/dlss-swapper/pull/913).
