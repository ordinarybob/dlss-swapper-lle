# DLSS Swapper LLE for Linux

Scan game libraries, import games in batches, choose their launch executables,
and update or restore DLLs from a native Linux desktop app or the terminal. Both
share your saved games, launcher locations, tags, scan patterns, artwork, and
history (the terminal tool always scans all configured launchers, even if one is
hidden in the desktop app).

## Install and start

The [latest Linux x64 archive](https://github.com/ordinarybob/dlss-swapper-lle/releases/latest)
includes the desktop app, CLI, and .NET runtime.

Requirements: x86-64, glibc 2.38 or newer (older systems automatically fall
back to a system `osslsigncode` package if installed), and a graphical desktop
session for the GUI. Recent distros such as Ubuntu 25.10 and 26.04 work out of
the box. On Debian/Ubuntu, install the desktop libraries if they are not already
present:

```sh
sudo apt install libice6 libsm6 libx11-6 libxrandr2 libxfixes3 libxcursor1 libxi6 libgl1 libfontconfig1
```

Minimal desktop sessions may also need `xdg-desktop-portal` and
`xdg-desktop-portal-gtk` for file pickers.

Extract the archive into an empty folder, keeping executable permissions:

```sh
mkdir -p /path/to/lle
tar -xzf DLSS.Swapper-LLE-<version>-linux-x64.tar.gz -C /path/to/lle
cd /path/to/lle
./dlss-swapper-linux-gui
./dlss-swapper-linux --help
```

Run LLE as your normal user, not with `sudo`.

## Game discovery and setup

- Native and Flatpak Steam libraries are found automatically.
- Native and Flatpak Lutris and Bottles are found automatically, with cover art
  and custom folder settings in Settings.
- Epic games are found through Legendary or Heroic, and GOG through Heroic.
- Configured Wine prefixes also support Epic, GOG, Ubisoft Connect, EA App, and
  Battle.net.

On first launch, turn on the HDD option if your games are on a mechanical drive;
leave it off for SSD or NVMe storage. The first Deep Scan searches game folders
and remembers DLL locations for faster scans later.

Settings lets you adjust launcher folders, simultaneous game scans, cover loads,
game updates, and how many items appear on screen per batch. New scan and cover
limits apply the next time you run them.

## Manual multi-game import

Use **Add Games** to add one game, pick several game folders at once, or pick a
parent folder to import each game inside it. Duplicates are skipped and imported
games are scanned automatically.

## Automatic launch setup

After importing, choose launch setup to scan all added games and suggest launch
executables. Review and save everything in one window, or change native/Wine
executables, arguments, and working folders per game.

## Tags, filtering, updates and restoration

Organize your library with custom per-game and batch tags (**Edit tags…** from
a game's right-click menu or details window, or **Tags…** in the batch bar),
sort by **Tag (A–Z)**, and filter by updates available, modified backups,
upscaler type, or tags (including **Untagged**).

Open a game or select several games, pick DLL versions, and update or
**Restore backups** in parallel (detected Streamline backups are included
automatically on Linux). The Library lists available downloads and already
downloaded packages; local NVIDIA models found in native, Proton, Wine, and
Bottles folders can be added from the Library's **Import** menu.

For Streamline, pick a release and compare its files with the game's installed
ones before upgrading or downgrading. Restore returns the original backed-up
files, and recovery handles interrupted updates.

Close affected games before making changes and keep the `.dlsss` backups. From
the terminal, preview with `--dry-run` before running with `--yes`. See the
[CLI reference](DlssSwapper.Linux.Cli/README.md).

## Platform details

Linux supports global, per-game, and batch **DLSS preset overrides** for Super
Resolution, Ray Reconstruction, and Frame Generation. Overrides are applied
automatically when launching through LLE, shown as copyable Steam launch
options, and can be synced directly into Steam from Game Details, Settings, or
`dlss-swapper-linux preset sync-steam`. Syncing preserves unrelated custom
settings, keeps your original backup safe across repeated syncs, and refuses to
write while Steam is open (`--dry-run` still works while Steam is running).
Windows driver overlays and driver logging remain Windows-only.

Downloaded catalogs and game DLL signatures are verified automatically. By
default, LLE checks GitHub on startup for newer releases and opens the release
page in your browser if you click the notice (never downloading or running
updates automatically); you can turn this off in Settings.

Proxy passwords are saved in your desktop keyring (`libsecret-tools`). Running
`dlss-swapper-linux reset --yes` clears app settings and caches but leaves
keyring passwords alone.

The app also flags NTFS and FUSE game drives. The signature verifier,
certificates, and third-party license notices stay bundled inside the app
folder. See [verifier sources](Runtime/VERIFIER-SOURCES.md),
[trust bundles](Runtime/trust/README.md) and [acknowledgements](Acknowledgements).

For building and packaging from source, see [building from source](../docs/BUILDING.md).
