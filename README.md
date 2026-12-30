# DLSS Swapper — Large Library Edition

LLE adds fast library scanning, native Linux support, multi-game import, and
batch launch setup to DLSS Swapper. Built for large game collections, it also
brings a redesigned Windows interface, parallel DLL updates, custom tags, and
Streamline version management.

**DLSS Swapper LLE** is forked from upstream **DLSS Swapper v1.2.5.0**, with
later upstream catalog, launcher, and DLSS preset improvements included.

[Releases](https://github.com/ordinarybob/dlss-swapper-lle/releases) ·
[Complete feature list](docs/FEATURE_CLUSTERS.md) ·
[Individual commits](docs/COMMITS.md) ·
[Screenshots](docs/SCREENSHOTS.md) ·
[Linux guide](linux/README.md) · [Build from source](docs/BUILDING.md)

## LLE features

- **Fast library scanning.** A first scan takes about 15 seconds for a
  4,000-game Steam library, and cached reloads are instant. Fast Scan checks
  known DLL locations; Deep Scan searches full game folders and learns new ones.
- **Native Linux desktop and command line.** Scan game libraries, import games
  in batches, configure launch executables, and update or restore DLLs from a
  native Linux app or the terminal using the same saved library. Supports Steam
  (native and Flatpak), Lutris, Bottles, Legendary, Heroic, and Windows
  launchers in Wine prefixes, plus DLSS preset overrides, Steam launch-option
  syncing, and local NVIDIA model import. [Linux guide](linux/README.md).
- **Multi-game import.** Select several game folders at once, or a parent folder
  containing them, to add them in one step. Duplicates are skipped and imported
  games are scanned automatically.
- **Automatic launch setup.** After importing, launch setup scans all added
  games for executables and lets you review suggestions, pick overrides with
  Browse, set arguments and working folders, and save the whole batch at once.
- **Adjustable speed limits.** Choose how many games scan or update at once, how
  many covers load at once, and how many items appear on screen per batch. HDD
  mode lowers limits for mechanical drives.
- **Redesigned interface, custom tags, and filtering.** Compact navigation,
  grouped toolbars, and resizable cover cards that fill the window. Organize
  games with custom per-game and batch tags, sort by name, DLSS version, or tag,
  and filter by updates available, modified backups, upscaler type, or tags.
  Update-all and tag editing are also in each game's right-click menu.
- **Batch updates and restore.** Select the latest versions for all detected DLL
  types at once, or pick versions individually. Update or restore backups across
  many games at the same time, skip files that are already current, and view or
  copy the per-game results (saving to a text file is supported for Windows batch
  updates and Linux batch reports).
- **Streamline version switching (experimental).** Download a chosen NVIDIA
  Streamline release and replace installed Streamline files in one or several
  games. Compare versions before changing them, restore originals, or recover
  interrupted updates.
- **Automatic game covers.** Finds cover images for manually added games and
  reuses covers already downloaded by Steam or LLE. Windows copies on a
  secondary game drive can also share a cover cache beside your Steam library.

![DLSS Swapper LLE on Windows: default list view on the left and grid view on the right](docs/images/windows-main.png)

[Workflow screenshots](docs/SCREENSHOTS.md)

## Downloads

Download the latest release from [GitHub Releases](https://github.com/ordinarybob/dlss-swapper-lle/releases/latest):

- `DLSS.Swapper-LLE-<version>-windows-x64-portable.zip` — Windows x64 portable
- `DLSS.Swapper-LLE-<version>-windows-x64-installer.exe` — Windows x64 installer
- `DLSS.Swapper-LLE-<version>-linux-x64.tar.gz` — Linux x64 desktop and CLI
- `SHA256SUMS.txt` — Checksums for all release downloads

All packages include the .NET runtime. Extract the Windows ZIP and run
`DLSS Swapper LLE.exe` (or run the Windows installer); extract the Linux archive
and run `./dlss-swapper-linux-gui` or `./dlss-swapper-linux --help`.

On Windows, the portable ZIP keeps its data in a `StoredData` folder next to the
app, while the installer uses `%LOCALAPPDATA%\DLSS Swapper` (shared with regular
DLSS Swapper). The installer won't overwrite an existing portable folder, and
uninstalling asks before deleting shared data (it keeps it during silent
uninstalls).

## Using LLE's workflows

1. Start LLE. On Windows, the HDD option appears on first launch (turn it on for
   mechanical drives; leave it off for SSD or NVMe—you can adjust limits later
   in Settings). LLE discovers installed games and scans them for supported DLLs.
2. Use **Add Games** to select several game folders at once, or add a parent
   folder containing multiple games.
3. After importing, choose **Yes** for launch setup to review suggested
   executables, make any changes, and click **Save and close**. Choose **No** to
   finish without setting up launching.
4. Use **Edit tags…** on a game (or **Tags…** in the batch bar) to tag games,
   and use the filter menu to narrow large libraries by updates, backups,
   upscaler type, or tags.
5. For batch updates or restores, click **Batch**, select your games, and choose
   **Apply updates** or **Restore backups**. For updates, pick versions
   individually or click **Update detected DLLs to latest**, then **Apply**.
6. **Library → Streamline** lists Streamline releases to download. On Windows,
   open a game's **Streamline components** window; on Linux, open Game Details
   and click **Streamline (experimental)** to compare, apply, or restore them.

Close affected games before replacing files and keep their `.dlsss` backups.
Game updates, file verification and anti-cheat systems may reject modified DLLs.

## Platforms and game libraries

| Platform | Requirements | Supported launchers |
| --- | --- | --- |
| Windows x64 | Windows 10 build 19041 or newer | Steam, GOG, Epic Games Store, Ubisoft Connect, EA App, Xbox App, Battle.net, and manual imports |
| Linux x64 | glibc 2.38 or newer, a desktop session for the GUI, and [desktop libraries](linux/README.md#install-and-start) | Steam (native and Flatpak), Lutris, Bottles, Legendary, Heroic, Windows launchers in Wine prefixes, and manual imports |

Downloaded DLL catalogs and game DLL signatures are verified automatically on
both Windows and Linux. See the [Linux guide](linux/README.md) for Linux
dependencies, launcher setup, and DLSS preset controls.

## Release policy

By default, LLE checks GitHub on startup for newer releases and opens the
release page in your browser if you click the notice. It never downloads or runs
updates automatically, and startup checks can be turned off in Settings. There
is no ongoing support commitment. See [security and safe use](SECURITY.md).

## Credits and license

An unofficial fork of [beeradmoore/DLSS Swapper](https://github.com/beeradmoore/dlss-swapper).
The batch-selection foundation comes from RafaelHGOliveira's
[PR #913](https://github.com/beeradmoore/dlss-swapper/pull/913).

Distributed under [GPL-3.0](LICENSE). See [attribution](ATTRIBUTION.md) for
upstream and third-party credits, and the [changelog](CHANGELOG-LLE.md) for
release history.
