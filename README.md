# DLSS Swapper — Large Library Edition

LLE adds ultra fast library scanning and parsing, native Linux
support, manual multi-game import, and batch launch setup to DLSS Swapper.
Built for large game collections, it also brings a redesigned
Windows interface, parallel DLL updates and Streamline version management.

**DLSS Swapper LLE** is forked from upstream **DLSS Swapper v1.2.5.0** with parity
updates through **v1.2.8.0** (signed manifest verification, Epic Games Store v2
& local artwork cache, Ubisoft Connect `uplay_install.state` fallback, and DLSS
Frame Generation Preset C), plus MIT-licensed SkiaSharp for Windows cover resizing.

[Releases](https://github.com/ordinarybob/dlss-swapper-lle/releases) ·
[Complete feature list](docs/FEATURE_CLUSTERS.md) ·
[Individual commits](docs/COMMITS.md) ·
[Screenshots](docs/SCREENSHOTS.md) ·
[Linux guide](linux/README.md) · [Build from source](docs/BUILDING.md)

## LLE features

- **Ultra fast library scanning.** First library scan takes ~15 seconds for a
  4,000-game Steam library, with cached reloads instantaneous. LLE reads launcher
  records and scans game folders in parallel. Adaptive Fast Scan reuses known DLL
  locations; Deep Scan searches complete game folders and learns new locations.
- **Native Linux support — desktop and command line.** Scan game libraries,
  import games in batches, configure launch executables, and update or restore
  DLLs from a native Linux desktop application. Terminal commands support
  discovery, scanning, catalog refresh/import, tagging, updates and restoration
  using the same saved library. Supports native/Flatpak Steam, Lutris, Bottles,
  Legendary/Heroic, and launchers in configured Wine prefixes (including Epic v2
  and Ubisoft Connect fallbacks), per-game/global/batch **DLSS preset overrides**
  via `dxvk-nvapi` (`DXVK_NVAPI_DRS_SETTINGS`) with safe **Steam `localconfig.vdf`
  Launch Options sync**, and Proton/Wine/Bottles **NGX OTA model discovery**.
  [Linux guide](linux/README.md).
- **Manual multi-game import.** Select several game installation folders, or a
  parent directory containing them, to add the games in one operation. Duplicate
  entries are skipped and the imported games are scanned for supported DLLs.
- **Automatic executable detection and batch launch setup.** After import,
  choose launch setup to scan all added games for launch executables. Review the
  suggestions together in one window, change individual selections with Browse,
  and save the whole batch. Each game can have its own launch arguments and
  working folder.
- **Adjustable scan, cover-loading and update limits.** Set how many games scan
  or update at once, how many covers load at once, and how many game entries are
  added to the screen together. HDD mode lowers scan and cover-loading limits
  for mechanical drives.
- **Redesigned interface, arbitrary tags, and triage filtering.** Vertical
  navigation, grouped toolbars and dialogs that fit smaller windows. Resize
  cover cards to fill the window, organize libraries with arbitrary per-game and
  batch **tags**, sort games by name, DLSS version, or **tag**, and filter large
  libraries by updates available, modified backups, DLL/SDK technology, or tags.
  Access update-all and tag editing right from a game's right-click menu.
- **One-click update-all, parallel batch updates, and batch restore.** Select
  the latest versions for all detected DLL types at once, or choose versions
  separately. Update or restore `.dlsss` (and Streamline) backups across several
  games simultaneously and skip files already current. Windows batch updates and
  Linux batch reports can copy or save per-game results; Windows batch restore
  copies results to the clipboard, and lets you opt in to restoring Streamline
  backups (Linux restores detected Streamline backups automatically).
- **Streamline version switching (experimental).** Download a chosen NVIDIA Streamline SDK
  release and use it to replace existing component DLLs in one or several games.
  Compare current and replacement versions before upgrading or downgrading;
  restore original files or recover interrupted updates.
- **Automatic game covers and shared caching.** Find cover images for manually
  added games and reuse covers already downloaded by Steam or LLE. On Windows,
  copies running from a non-system drive with a root-level `SteamLibrary` folder
  can reuse a shared cover cache on that drive.

![DLSS Swapper LLE on Windows: default list view on the left and grid view on the right](docs/images/windows-main.png)

[Workflow screenshots](docs/SCREENSHOTS.md)

## Downloads

Download the latest release from [GitHub Releases](https://github.com/ordinarybob/dlss-swapper-lle/releases/latest):

- `DLSS.Swapper-LLE-<version>-windows-x64-portable.zip` — Windows x64 portable
- `DLSS.Swapper-LLE-<version>-windows-x64-installer.exe` — Windows x64 NSIS installer
- `DLSS.Swapper-LLE-<version>-linux-x64.tar.gz` — Linux x64 desktop and CLI
- `SHA256SUMS.txt` — SHA-256 checksums for all release artifacts

All packages include the .NET runtime. Extract the Windows ZIP and run
`DLSS Swapper LLE.exe` (or run the Windows installer); extract the Linux archive
and run `./dlss-swapper-linux-gui` or `./dlss-swapper-linux --help`.

On Windows, the portable ZIP stores its library and settings inside a
`StoredData` folder next to the app, while the installer uses
`%LOCALAPPDATA%\DLSS Swapper` (the same folder used by regular DLSS Swapper).
The installer refuses to overwrite an existing portable folder or `StoredData`
library so your portable files stay safe. Uninstalling asks before deleting
shared `%LOCALAPPDATA%\DLSS Swapper` data (defaulting to **No**) and always
keeps it during silent uninstalls.

## Using LLE's workflows

1. Start LLE. On Windows, the HDD option is shown on first launch (turn it on if
   your games are on a mechanical hard drive; leave it off for SSD or NVMe
   storage—you can fine-tune limits later in Settings). LLE discovers installed
   games from enabled launchers and scans their folders for supported DLLs.
2. Use **Add Games** to select multiple individual game folders at once, or add a
   parent directory containing several games (labelled **Add multiple game
   folders** / **Add a multi-game directory** on Windows).
3. After import, choose **Yes** for launch setup to scan the added games and
   preselect suggested executables. Review or change any selection, then
   **Save and close** saves the whole batch. Choose **No** to finish importing
   without configuring game launching.
4. Use **Edit tags…** on a game (or **Tags…** in the batch bar) to organize
   libraries with custom tags, and use the filter menu to narrow games by updates
   available, active backups, upscaler type, or tags.
5. For parallel updates or restores, choose **Batch**, select the games, and
   click **Apply updates** or **Restore backups**. For updates, choose versions
   individually or click **Update detected DLLs to latest**, then **Apply**.
6. **Library → Streamline** lists historical SDK releases to download. On
   Windows, open a game's **Streamline components** window; on Linux, open Game
   Details and choose **Streamline (experimental)** to compare components and
   apply or restore them.

Close affected games before replacing files and keep their `.dlsss` backups.
Game updates, file verification and anti-cheat systems may reject modified DLLs.

## Platforms and game libraries

| Platform | Requirements | Discovery |
| --- | --- | --- |
| Windows x64 | Windows 10 build 19041 or newer | Steam, GOG, Epic Games Store (legacy + v2), Ubisoft Connect (with `uplay_install.state` fallback), EA App, Xbox App, Battle.net and manual imports |
| Linux x64 | glibc 2.38 or newer, a desktop session for the GUI, and [desktop libraries](linux/README.md#install-and-start) | Native/Flatpak Steam, Lutris, Bottles, Legendary/Heroic, Wine-prefix Epic (legacy + v2)/GOG/Ubisoft/EA/Battle.net and manual imports |

Linux signature verification checks cryptographic chains offline (`-ignore-crl`)
against the bundled root snapshot and falls back to system `osslsigncode` if the
bundled OpenSSL requires a newer glibc than the host. Both platforms verify
downloaded and cached `manifest.json` files via ECDSA P-384/SHA-384.

See the [Linux guide](linux/README.md) for dependencies, launcher setup, and
`dxvk-nvapi` preset controls.

## Release policy

By default, LLE checks GitHub (`ordinarybob/dlss-swapper-lle`) on startup for
newer releases and opens the release page in your browser if you click the
banner; it never auto-downloads or executes binaries, and startup checks can be
turned off in Settings. There is no ongoing support commitment.
See [security and safe use](SECURITY.md).

## Credits and license

An unofficial fork of [beeradmoore/DLSS Swapper](https://github.com/beeradmoore/dlss-swapper).
The batch-selection foundation comes from RafaelHGOliveira's
[PR #913](https://github.com/beeradmoore/dlss-swapper/pull/913).

Distributed under [GPL-3.0](LICENSE). See [attribution](ATTRIBUTION.md) for
upstream and third-party credits, and the [changelog](CHANGELOG-LLE.md) for release history.
