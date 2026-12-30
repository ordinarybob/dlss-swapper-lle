# DLSS Swapper — Large Library Edition

LLE adds ultra fast library scanning and parsing, native Linux support, manual
multi-game import, and batch launch setup to DLSS Swapper. Built for large game
collections, it also brings a redesigned interface, parallel DLL updates, custom
tags, and Streamline version management.

**DLSS Swapper LLE** is forked from upstream **DLSS Swapper v1.2.5.0**, with
later upstream catalog, launcher, and DLSS preset improvements included.

[Releases](https://github.com/ordinarybob/dlss-swapper-lle/releases) ·
[Complete feature list](docs/FEATURE_CLUSTERS.md) ·
[Individual commits](docs/COMMITS.md) ·
[Screenshots](docs/SCREENSHOTS.md) ·
[Linux guide](linux/README.md) · [Build from source](docs/BUILDING.md)

## LLE features

- **Ultra fast library scanning.** First library scan takes ~15 seconds for a
  4,000-game Steam library, with cached reloads instantaneous. LLE reads launcher
  records and scans game folders in parallel. Fast Scan reuses known DLL
  locations; Deep Scan searches complete game folders and learns new locations.
- **Native Linux support — desktop and command line.** Scan game libraries,
  import games in batches, configure launch executables, and update or restore
  DLLs from a native Linux app or the terminal using the same saved library.
  Supports Steam, Lutris, Bottles, Legendary, Heroic, and Windows launchers in
  Wine prefixes, along with Linux DLSS preset controls, Steam launch-option
  syncing, and local NVIDIA model import. [Linux guide](linux/README.md).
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
- **Redesigned interface, custom tags, and filtering.** Vertical navigation,
  grouped toolbars, and dialogs that fit smaller windows. Resize cover cards to
  fill the window, organize libraries with custom per-game and batch tags, sort
  by name, DLSS version, or tag, and filter by updates available, modified
  backups, upscaler type, or tags. Update-all and tag editing are also in each
  game's right-click menu.
- **One-click update-all, parallel batch updates, and batch restore.** Select
  the latest versions for all detected DLL types at once, or choose versions
  separately. Update or restore backups across several games simultaneously,
  skip files already current, and copy or save per-game results.
- **Streamline version switching.** Download a chosen NVIDIA Streamline release
  and replace installed Streamline files in one or several games. Compare
  current and replacement versions before upgrading or downgrading, restore
  original files, or recover interrupted updates.
- **Automatic game covers and shared caching.** Find cover images for manually
  added games and reuse covers already downloaded by Steam or LLE. Windows
  copies on a secondary game drive can also share a cover cache beside your
  Steam library.

![DLSS Swapper LLE on Windows: default list view on the left and grid view on the right](docs/images/windows-main.png)

[Workflow screenshots](docs/SCREENSHOTS.md)

## Downloads

Download the latest release from [GitHub Releases](https://github.com/ordinarybob/dlss-swapper-lle/releases/latest):

- `DLSS.Swapper-LLE-<version>-windows-x64-portable.zip` — Windows x64 portable
- `DLSS.Swapper-LLE-<version>-windows-x64-installer.exe` — Windows x64 installer
- `DLSS.Swapper-LLE-<version>-linux-x64.tar.gz` — Linux x64 desktop and CLI
- `SHA256SUMS.txt` — Checksums for all release downloads

All packages include the .NET runtime. Extract the Windows ZIP and run
`DLSS Swapper LLE.exe`, or run the Windows installer; extract the Linux archive
and run `./dlss-swapper-linux-gui` or `./dlss-swapper-linux --help`.

On Windows, the portable ZIP keeps its data next to the app, while the installer
uses `%LOCALAPPDATA%\DLSS Swapper` and will not overwrite an existing portable
folder.

## Using LLE's workflows

1. Start LLE. Enable the **HDD** option if your games are on a mechanical hard
   drive; leave it off for SSD or NVMe storage. LLE discovers installed games
   from enabled launchers and scans their folders for supported DLLs.
2. Use **Add Games** to select individual game folders together, or add a parent
   folder containing multiple games.
3. After import, choose **Yes** for launch setup to scan the added games and
   preselect suggested executables. Review or change any selection, then
   **Save and close** saves the whole batch. Choose **No** to finish importing
   without configuring game launching.
4. Tag games individually or in batches, and filter the library by updates
   available, modified backups, upscaler type, or tags.
5. For parallel updates or restores, choose **Batch**, select the games, and
   click **Apply updates** or **Restore backups**. For updates, choose versions
   individually or click **Update detected DLLs to latest**, then **Apply**.
6. **Library → Streamline** lists historical Streamline releases to download.
   Open a game's Streamline window to compare versions and apply or restore
   them.

Close affected games before replacing files and keep their `.dlsss` backups.
Game updates, file verification and anti-cheat systems may reject modified DLLs.

## Platforms and game libraries

| Platform | Requirements | Supported launchers |
| --- | --- | --- |
| Windows x64 | Windows 10 build 19041 or newer | Steam, GOG, Epic Games Store, Ubisoft Connect, EA App, Xbox App, Battle.net, and manual imports |
| Linux x64 | glibc 2.38 or newer, a desktop session for the GUI, and [desktop libraries](linux/README.md#install-and-start) | Steam, Lutris, Bottles, Legendary, Heroic, Windows launchers in Wine prefixes, and manual imports |

Downloaded DLL catalogs and game DLL signatures are verified automatically on
both platforms. See the [Linux guide](linux/README.md) for Linux setup,
launcher details, and DLSS preset controls.

## Release policy

LLE checks GitHub on startup for newer releases and opens the release page in
your browser if you click the notice. It never downloads or installs updates
automatically, and startup checks can be disabled in Settings. There is no
ongoing support commitment. See [security and safe use](SECURITY.md).

## Credits and license

An unofficial fork of [beeradmoore/DLSS Swapper](https://github.com/beeradmoore/dlss-swapper).
The batch-selection foundation comes from RafaelHGOliveira's
[PR #913](https://github.com/beeradmoore/dlss-swapper/pull/913).

Distributed under [GPL-3.0](LICENSE). See [attribution](ATTRIBUTION.md) for
upstream and third-party credits, and the [changelog](CHANGELOG-LLE.md) for
release history.
