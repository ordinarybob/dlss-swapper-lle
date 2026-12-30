# DLSS Swapper LLE Linux CLI

Discover and scan games, pick DLL versions, update game files, and restore
originals from the Linux terminal. Streamline commands inspect, replace,
restore, and recover game-local Streamline files. The CLI shares saved games and
settings with the Linux desktop app.

Run with no arguments or `--help` to list commands. See the
[Linux guide](../README.md) for installation and requirements.

Do not run with `sudo`. Close every selected game before updating or restoring
files.

## Commands

```text
dlss-swapper-linux discover [--steam-root PATH ...] [--tag TAG ...]
dlss-swapper-linux filesystems [--path PATH ...] [--root PATH ...] [--steam-root PATH ...]

dlss-swapper-linux state show
dlss-swapper-linux state add-game /games/Example
dlss-swapper-linux state remove-game /games/Example
dlss-swapper-linux state add-steam-root /games/SteamLibrary
dlss-swapper-linux state remove-steam-root /games/SteamLibrary
dlss-swapper-linux state add-pattern 'Engine/Plugins/*/Binaries/Win64'
dlss-swapper-linux state remove-pattern 'Engine/Plugins/*/Binaries/Win64'
dlss-swapper-linux state restore-steam
dlss-swapper-linux state (add-provider-prefix|remove-provider-prefix) /games/wine-prefix
dlss-swapper-linux state (add-legendary-config|remove-legendary-config) /path/to/legendary
dlss-swapper-linux state (add-heroic-config|remove-heroic-config) /path/to/heroic
dlss-swapper-linux state set-heroic-executable /path/to/heroic-bin
dlss-swapper-linux state clear-heroic-executable
dlss-swapper-linux state (add-lutris-dir|remove-lutris-dir) /path/to/lutris
dlss-swapper-linux state (add-bottles-dir|remove-bottles-dir) /path/to/bottles
dlss-swapper-linux state restore-providers

dlss-swapper-linux catalog refresh
dlss-swapper-linux catalog import /path/to/nvngx_dlss.dll /path/to/dlss.zip [--manifest PATH]

dlss-swapper-linux tag list [--json]
dlss-swapper-linux tag show (--app-id ID ... | --path PATH ... | --root PATH ... | --tag TAG ... | --all | /games/Example) [--steam-root PATH ...] [--json]
dlss-swapper-linux tag (add|remove) (--app-id ID ... | --path PATH ... | --root PATH ... | --tag TAG ... | --all) [--steam-root PATH ...] RPG Multiplayer
dlss-swapper-linux tag (add|remove) /games/Example RPG Multiplayer
dlss-swapper-linux tag clear (--app-id ID ... | --path PATH ... | --root PATH ... | --tag TAG ... | --all | /games/Example) [--steam-root PATH ...]

dlss-swapper-linux preset show <game|global>
dlss-swapper-linux preset set <game|global> [--sr VAL] [--rr VAL] [--fg VAL]
dlss-swapper-linux preset clear <game|global>
dlss-swapper-linux preset sync-steam [--dry-run] [--app-id ID] [--steam-root PATH ...]

dlss-swapper-linux scan [--app-id ID ...] [--path PATH ...] [--root PATH ...] [--tag TAG ...] [--all] [--steam-root PATH ...] [--manifest PATH]

dlss-swapper-linux update --app-id 123 --dry-run
dlss-swapper-linux update --tag RPG --yes
dlss-swapper-linux update --path /games/Example --family dlss \
  --version dlss=310.4.0.0 [--manifest PATH] --dry-run

dlss-swapper-linux restore (--app-id ID ... | --path PATH ... | --root PATH ... | --tag TAG ... | --all) [--family KEY ...] [--steam-root PATH ...] (--dry-run | --yes)
dlss-swapper-linux restore --tag RPG --yes
```

## Options

- `--app-id ID` selects a Steam game. `preset sync-steam` accepts at most one
  `--app-id`.
- `--path PATH` selects one game folder.
- `--root PATH` selects each immediate child folder inside `PATH`.
- `--steam-root PATH` adds a Steam folder, `steamapps` folder, or
  `libraryfolders.vdf`.
- `--tag TAG` filters or selects games by saved tag across `discover`, `scan`,
  `update`, `restore`, and `tag`.
- `--all` selects the full saved library, respecting exclusions. It cannot be
  combined with `--app-id`, `--path`, or `--root`, but works with `--tag`.
- `--family KEY` limits updates or restores to specific DLL types: `dlss`,
  `dlss_d`, `dlss_g`, `fsr_31_dx12`, `fsr_31_vk`, `xess`, `xell`, `xess_fg`,
  `xess_dx11`.
- `--version KEY=VERSION` picks an exact catalog version. Use
  `KEY=VERSION@MD5PREFIX` when a version has multiple builds.
- `--manifest PATH` uses a custom catalog file on `scan`, `update`, and
  `catalog import`. Custom catalogs skip signature checks.

`scan` with no selector scans the full saved library. `update` and `restore`
require a selector, `--tag`, or `--all`, plus `--yes` unless `--dry-run` is
passed. Filesystem roots like `/` are rejected.

## How updates and restoration work

- Only DLL types actually found in each game are changed.
- Latest picks skip development builds and invalid signatures, and include
  eligible imported DLLs. FSR 3.1 compares public FSR versions before raw build
  numbers so `3.1.4` ranks above `3.1.2`.
- DLSS 1.x is never replaced with DLSS 2.x or newer, or vice versa.
- Files that already match the selected build are skipped.
- Downloads are cached once per run in `${XDG_CACHE_HOME:-~/.cache}/dlss-swapper-lle`
  and checked for matching size and MD5.
- Original files are copied beside the live DLL as `<filename>.dlsss` the first
  time they are replaced.
- Restore moves the `.dlsss` backup back into place and removes the backup file.
- `--dry-run` previews the full plan without downloading or changing files.

## Saved library and launcher locations

Saved state lives in `${XDG_CONFIG_HOME:-~/.config}/dlss-swapper-lle/state.json`.
Steam, Lutris, Bottles, Legendary, Heroic, and Wine prefixes are discovered
automatically where configured. The CLI always scans all configured launchers,
even if one is hidden in the desktop app.

Desktop trust and debug overrides apply selectively in the CLI:
`catalog import` honors both, while `update` and `streamline update` honor the
untrusted-DLL toggle during signature verification.

Use the `state` commands to add or remove Wine prefixes, Legendary, Heroic,
Lutris, or Bottles folders, or to set a custom Heroic executable. All configured
paths must be absolute, and Heroic config folders must end in `heroic`.
`state add-game` and `add-steam-root` require the directory to exist.
`state restore-steam` and `state restore-providers` clear exclusions.

`filesystems` reports backing drives and warns about NTFS or FUSE libraries.

## Catalog and tags

- `catalog refresh` downloads and verifies the latest official catalog into
  local state. Default loading refreshes an older saved catalog automatically
  when a newer bundled catalog ships.
- `catalog import PATH ... [--manifest PATH]` validates and imports local `.dll`
  or `.zip` files into the shared cache.
- `tag list`, `tag show`, `tag add`, `tag remove`, and `tag clear` manage custom
  tags shared with the desktop app.

## DLSS presets

Manage global and per-game `dxvk-nvapi` preset overrides shared with the desktop
app:

- **SR (`--sr`):** `default`, `a`–`f`, `j`–`m`, `latest`, or `inherit`
- **RR (`--rr`):** `default`, `a`–`f`, `latest`, or `inherit`
- **FG (`--fg`):** `default`, `a`–`c`, `latest`, or `inherit`

Pass a game's full install folder path for `<game>` so both the desktop app and
`preset sync-steam` recognize it. For `preset sync-steam` fallback overrides, a
Steam App ID also works.

`preset show <game|global>` prints effective values and the raw settings string.
For a specific game with active overrides, it also prints copyable Steam launch
options. `preset clear <game|global>` removes overrides.

`preset sync-steam` updates Steam `localconfig.vdf` files while Steam is closed.
It keeps unrelated wrappers and custom keys, preserves the first `.lle-bak`
backup across repeated runs, and accepts `--dry-run` even while Steam is open.

## Streamline components

The Streamline commands accept an extracted NVIDIA production DLL folder
(`bin/x64`), not development binaries or a ZIP. Older folders without
`package-components.json` need all 11 supported Streamline DLLs.

```sh
dlss-swapper-linux streamline inspect --path "/games/My Game"
dlss-swapper-linux streamline update --path "/games/My Game" --package "/packages/streamline/bin/x64" --dry-run
dlss-swapper-linux streamline update --path "/games/My Game" --package "/packages/streamline/bin/x64" --yes
dlss-swapper-linux streamline restore --path "/games/My Game" --dry-run
dlss-swapper-linux streamline restore --path "/games/My Game" --yes
dlss-swapper-linux streamline recover --path "/games/My Game" --dry-run
dlss-swapper-linux streamline recover --path "/games/My Game" --yes
```

Only already-installed Streamline files are replaced. Close the game before
updating or restoring. Dry-run shows current files and recovery status without
checking packages or writing files. In the Linux desktop app, open Game Details
and click **Streamline (experimental)** for the same actions.

## Reset application data

`dlss-swapper-linux reset --yes` removes Linux config and cache files, including
your saved library and settings. Cached Steam artwork, keyring proxy passwords,
and game-local backups are kept.
