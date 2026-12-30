# DLSS Swapper LLE for Linux

Scan game libraries, import games in batches, choose their launch executables,
and update or restore DLLs from a native Linux desktop app or the terminal. Both
share your saved games, launcher locations, tags, scan patterns, artwork, and
history.

## Install and start

The [latest Linux x64 archive](https://github.com/ordinarybob/dlss-swapper-lle/releases/latest)
includes the desktop app, CLI, and .NET runtime.

Requirements: x86-64, glibc 2.38 or newer, and a graphical desktop session for
the GUI. Recent distros such as Ubuntu 25.10 and 26.04 work out of the box. On
Debian/Ubuntu, install the desktop libraries if they are not already present:

```sh
sudo apt install libice6 libsm6 libx11-6 libxrandr2 libxfixes3 libxcursor1 libxi6 libgl1 libfontconfig1
```

Minimal desktop sessions may also need `xdg-desktop-portal` and
`xdg-desktop-portal-gtk` for native file pickers.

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

- Native and Flatpak Steam libraries are discovered automatically.
- Native and Flatpak Lutris and Bottles libraries are discovered automatically,
  with custom directories configurable in Settings.
- Epic installations can be found through Legendary or Heroic, and GOG through
  Heroic.
- Configured Wine prefixes support Epic, GOG, Ubisoft Connect, EA App, and
  Battle.net.

On first launch, enable the HDD option for games on a mechanical hard drive;
leave it off for SSD or NVMe storage. The initial Deep Scan searches game
folders and remembers DLL locations for later Fast Scans.

Settings lets you set launcher locations, simultaneous game scans, cover loads,
game updates, and the number of game entries added to the screen together. New
scan and cover-loading limits take effect when the next operation starts.

## Manual multi-game import

Use **Add Games** to add one game, select several individual game folders, or
choose a parent directory to import each game folder immediately inside it.
Duplicate entries are skipped and imported games are scanned for supported DLLs.

## Automatic launch setup

After import, choose launch setup to scan all added games and preselect
suggested executables. Review and save every selection in one window, or adjust
native/Wine executables, arguments, and working folders individually.

## Tags, filtering, updates and restoration

Organize your library with custom per-game and batch tags, sort by tag, and
filter by updates available, modified backups, upscaler type, or tags.

Open a game or select several games, choose DLL versions, and update or restore
backups across the selected games simultaneously. The Library lists available
downloads and already downloaded packages; local NVIDIA models found in your
system, Proton, Wine, and Bottles folders can be added from the Library's
**Import** menu.

For Streamline, choose a release and compare its files with the game's installed
components before upgrading or downgrading. Restore returns the original
backed-up files; recovery handles interrupted updates.

Close affected games before writing and keep the adjacent `.dlsss` backups. For
command-line usage, see the [CLI reference](DlssSwapper.Linux.Cli/README.md).

## Platform details

Linux supports global, per-game, and batch **DLSS preset overrides** for Super
Resolution, Ray Reconstruction, and Frame Generation. Overrides apply
automatically when launching through LLE, can be copied as Steam launch options,
or can be synced directly into Steam from Game Details, Settings, or the CLI
while Steam is closed, with an automatic backup of your Steam config. Windows
driver overlays and driver logging remain Windows-only.

Downloaded catalogs and game DLL signatures are verified automatically. Startup
update checks are enabled by default and can be turned off in Settings; clicking
an update notice only opens the release page in your browser.

Authenticated proxy passwords are stored in your desktop keyring via
`libsecret-tools`, and the app warns if a game library is stored on an NTFS or
FUSE drive.

The bundled signature verifier, certificates, and third-party license notices
remain inside the app folder. See [verifier sources](Runtime/VERIFIER-SOURCES.md),
[trust bundles](Runtime/trust/README.md), and [acknowledgements](Acknowledgements).

For compilation and packaging, see [building from source](../docs/BUILDING.md).
