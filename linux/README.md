# DLSS Swapper LLE for Linux

Scan game libraries, import games in batches, choose their launch executables,
and update or restore DLLs from a native Linux desktop application. Terminal
commands also provide game discovery, scanning, updates and restoration.
The desktop and command-line tool share saved games, launcher settings, tags,
scan patterns, artwork and history. Note that the command-line tool always
scans across saved launchers (it ignores GUI launcher visibility toggles).

## Install and start

The [latest Linux x64 archive](https://github.com/ordinarybob/dlss-swapper-lle/releases/latest)
includes the desktop application, CLI and .NET runtime.

Requirements: x86-64, glibc 2.38 or newer for the bundled verifier (older
systems automatically fall back to a system `osslsigncode` package on `PATH`),
and a graphical desktop session for the GUI. Recent distros such as Ubuntu
25.10 and 26.04 are supported automatically via built-in text-shaping library
isolation. On Debian/Ubuntu, install the desktop libraries if they are not
already present:

```sh
sudo apt install libice6 libsm6 libx11-6 libxrandr2 libxfixes3 libxcursor1 libxi6 libgl1 libfontconfig1
```

Minimal desktop sessions may also need `xdg-desktop-portal` and
`xdg-desktop-portal-gtk` for native file pickers.

Extract the archive into an empty folder, retaining executable permissions:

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
- Native and Flatpak Lutris (`pga.db` read-only + YAML fallback, cover art) and Bottles (`bottle.yml` `External_Programs` + Wine `drive_c` mapping) are discovered automatically, with custom directories configurable in Settings.
- Epic installations can be found through Legendary/Heroic, and GOG through Heroic.
- Configured Wine prefixes support Epic (legacy `.item` and `com.epicgames.eglv2`), GOG, Ubisoft Connect (with `uplay_install.state` fallback), EA App and Battle.net discovery.

On first launch, enable the HDD option for games on a mechanical hard drive;
leave it off for SSD or NVMe storage. The initial Deep Scan searches game folders
and remembers DLL locations for later Fast Scans.

Settings lets you set launcher locations, simultaneous game scans, cover loads
and game updates, and the number of game entries added to the screen together.
New scan and cover-loading limits take effect when the next operation starts.

## Manual multi-game import

Use **Add Games** to add a single game, select several individual game folders,
or choose a parent directory to import each game folder immediately inside it.
Duplicate entries are skipped and the imported games are scanned for supported
DLLs.

## Automatic executable detection and batch launch setup

After import, choose launch setup to scan all added games and preselect suggested
executables. Review and save every selection in one window, or adjust native/Wine
executables, arguments and working folders individually.

## Tags, filtering, updates and restoration

Organize large libraries with arbitrary per-game and batch **tags** (**Edit tags…**
from a game's right-click menu or details window, or **Tags…** in the Batch
Selection bar), sort by **Tag (A–Z)**, and filter the library by updates
available, modified backups, DLL/SDK technology, or tags (**Untagged** included).

Open a game or select several games, choose DLL versions, then update or
**Restore backups** across the selected games simultaneously (on Linux, detected
Streamline backups are included automatically in batch restore). The Library
lists versions available to download and packages already downloaded; local
NVIDIA NGX OTA models discovered across native configs plus Proton `compatdata`,
Wine, and Bottles prefixes can be added from the Library's **Import** menu.

For Streamline, choose an SDK release and compare its DLLs with the game's
installed components before upgrading or downgrading. Restore returns to the
original backed-up files; recovery handles interrupted component updates.

Close affected games before writing and keep the adjacent `.dlsss` backups.
For command-line use, start with an update or restore `--dry-run`, then repeat the
chosen operation with `--yes`. See the [CLI reference](DlssSwapper.Linux.Cli/README.md).

## Platform details

Linux provides per-game, global, and batch **DLSS SR/RR/FG preset overrides via `dxvk-nvapi` (`DXVK_NVAPI_DRS_SETTINGS`)**: overrides are merged into Wine/Proton/Provider launches automatically without overwriting unrelated keys, shown as copyable Steam launch options (`DXVK_NVAPI_DRS_SETTINGS="..." %command%`), and can be safely synced directly into Steam `localconfig.vdf` (merging alongside unrelated custom `DXVK_NVAPI_DRS_SETTINGS` keys, keeping the first `.lle-bak` backup safe across repeated syncs, and refusing live writes while Steam is running—`--dry-run` still works when Steam is open) from Game Details, Settings, or `dlss-swapper-linux preset sync-steam`. NVIDIA Windows driver overlays (DLSS indicators) and Windows NVAPI driver logging remain Windows-only.

Downloaded and cached `manifest.json` catalogs are verified for authenticity before use. Startup GitHub release update checks (`ordinarybob/dlss-swapper-lle`) are on by default and open the release page in your browser (never auto-downloading or executing binaries); you can turn them off in Settings.

Authenticated proxy passwords are stored through `libsecret` (`secret-tool` from `libsecret-tools`). Running `dlss-swapper-linux reset --yes` clears app config and caches but leaves keyring entries untouched.

The app reports backing filesystems and warns about NTFS/FUSE game libraries.

The package includes `.NET Runtime`, `SkiaSharp`, `HarfBuzzSharp`, `osslsigncode` (with OpenSSL, zstd, and zlib) for signature verification, plus license notices for read-only Lutris `pga.db` discovery (`SQLite-net`, `SQLitePCLRaw`, and `SourceGear.sqlite3`). Certificates remain app-local. See [verifier sources](Runtime/VERIFIER-SOURCES.md),
[trust bundles](Runtime/trust/README.md) and [acknowledgements](Acknowledgements).

For compilation and packaging, see [building from source](../docs/BUILDING.md).
