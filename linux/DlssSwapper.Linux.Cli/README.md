# DLSS Swapper LLE Linux CLI

Discover and scan games, select DLL versions, update game files and restore
originals from the Linux terminal. Streamline commands inspect, replace, restore
and recover game-local components. The command-line tool shares saved games and
settings with the Linux desktop application.
Use `--help` to see the available commands; starting without arguments also
shows help. See the [Linux guide](../README.md) for installation and requirements.

Do not run it with `sudo`. Close every selected game before updating or
restoring files.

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

Selector and option details (some options apply only to specific commands):

- `--app-id ID` selects a game found by Steam discovery (`preset sync-steam` accepts at most one `--app-id`, and also checks saved per-App-ID preset overrides if the game isn't currently discovered).
- `--path PATH` selects one explicit game directory.
- `--root PATH` selects each immediate child directory, never the root itself
  or grandchildren.
- `--steam-root PATH` adds a Steam root, `steamapps` directory, or
  `libraryfolders.vdf`.
- `--tag TAG` filters or selects games by persisted user tag across `discover`,
  `scan`, `update`, `restore`, and `tag`.
- `--all` selects the saved library, including Steam, manual games and supported
  launcher sources, while respecting exclusions. It cannot be combined with
  `--app-id`, `--path`, or `--root`, though `--tag` can still filter `--all`.
- `--family KEY` limits update or restore to a DLL type. Valid keys are `dlss`,
  `dlss_d`, `dlss_g`, `fsr_31_dx12`, `fsr_31_vk`, `xess`, `xell`, `xess_fg`,
  and `xess_dx11`.
- `--version KEY=VERSION` chooses an exact catalog version. If that version
  has multiple builds, use `KEY=VERSION@MD5PREFIX`.
- `--manifest PATH` overrides the active catalog (`~/.config/dlss-swapper-lle/manifest.json`
  or bundled `Assets/static_manifest.json`) on `scan`, `update`, and `catalog import`.
  Default catalog loading and refresh verify signatures and automatically refresh
  an older saved `manifest.json` when a newer signed bundled catalog ships; an
  explicit `--manifest PATH` skips signature verification so custom catalogs work.

`scan` with no game selector scans the saved library. DLL `update` and `restore`
commands require an explicit selector, `--tag`, or `--all`, and require `--yes`
unless run with `--dry-run`. Filesystem roots such as `/` are rejected.

## How updates and restoration work

- Only DLL types actually detected in each game are selected for changes.
- Latest selection picks eligible non-development, signature-valid releases
  (including eligible imported DLLs). Most families sort by `version_number`,
  while FSR 3.1 (`fsr_31_dx12` and `fsr_31_vk`) ranks by its public version
  (`internal_name`, so `3.1.4` beats `3.1.2`) before `version_number`.
- DLSS 1.x cannot be replaced with a 2.x-or-newer DLL, or vice versa.
- Files whose MD5 already matches the selected build are not downloaded or rewritten.
- Each DLL type/version is downloaded at most once per run and reused from
  `${XDG_CACHE_HOME:-~/.cache}/dlss-swapper-lle`.
- The ZIP size and MD5 and extracted DLL size and MD5 are checked against the
  manifest.
- Before replacing a DLL, the original is copied beside it as
  `<filename>.dlsss` only when that backup does not already exist.
- Restore moves the adjacent `.dlsss` file over the live DLL, consuming the backup.
- `--dry-run` uses the normal selection, scan, eligibility, compatibility, and
  planning logic, but performs no downloads, cache writes, backups, updates, or
  restores.

## Saved library and launcher locations

Steam discovery checks native, XDG and Flatpak locations and additional
libraries from `libraryfolders.vdf`. State lives under
`${XDG_CONFIG_HOME:-~/.config}/dlss-swapper-lle/state.json`. The GUI and `state`
commands share manual games, launcher locations, exclusions, tags, scan patterns,
and history; however, the CLI always scans all configured launchers (ignoring
GUI launcher visibility toggles).

Trust and debug toggles saved by the GUI affect specific CLI commands:
`catalog import` honors both untrusted and debug DLL toggles, while `update`
and `streamline update` honor the untrusted-DLL setting for signature checks.

Use `state add-provider-prefix` for Wine installations, `add-legendary-config`
for Legendary and `add-heroic-config` for Heroic (the folder name must end in
`heroic`). Matching `remove-...` commands remove those locations.
`state set-heroic-executable PATH` chooses Heroic's executable;
`state clear-heroic-executable` clears that override. Paths must be absolute,
and `state add-game` / `add-steam-root` require the directory to exist.
`state restore-steam` and `state restore-providers` clear the respective
launcher exclusions.

`filesystems` reports the backing filesystem and warns about NTFS/FUSE libraries.

Lutris (`pga.db` read-only + YAML fallback) and Bottles (`bottle.yml`) are discovered automatically alongside Steam, Legendary, Heroic, and configured Wine prefixes (including Epic v2 and Ubisoft `uplay_install.state` fallbacks). Configure extra directories via `state add-lutris-dir`/`remove-lutris-dir` and `state add-bottles-dir`/`remove-bottles-dir` or the GUI Settings page.

## Catalog management & tags

- `catalog refresh` downloads and ECDSA-verifies the latest signed manifest into local state (`manifest.json`).
- `catalog import PATH ... [--manifest PATH]` validates and imports local `.dll` or `.zip` files into the shared DLL cache (entries not already in the catalog are also recorded in `state.json`).
- `tag list [--json]`, `tag show`, `tag add`, `tag remove`, and `tag clear` manage arbitrary user tags shared with the Linux desktop app.

## DLSS presets (`dxvk-nvapi`)

Manage per-game and global `DXVK_NVAPI_DRS_SETTINGS` overrides shared with the Linux desktop app:

- **SR (`--sr`):** `default`, `a`–`f`, `j`–`m`, `latest` (or `inherit` per game)
- **RR (`--rr`):** `default`, `a`–`f`, `latest` (or `inherit` per game)
- **FG (`--fg`):** `default`, `a`–`c`, `latest` (or `inherit` per game)

For `<game>`, pass the game's full install directory path (so the GUI and
`preset sync-steam` match it), or a Steam App ID if you only want a fallback
override for `preset sync-steam`. `preset set` accepts `inherit` or `unset` to
clear individual values.

`preset show <game|global>` prints effective values and the
`DXVK_NVAPI_DRS_SETTINGS` string; for a specific `<game>` with active
overrides, it also prints copyable Steam launch options
(`DXVK_NVAPI_DRS_SETTINGS="..." %command%`). `preset clear <game|global>`
removes saved overrides. `preset sync-steam [--dry-run] [--app-id ID] [--steam-root PATH ...]`
safely syncs effective presets directly into Steam
`userdata/*/config/localconfig.vdf` (merging alongside unrelated custom
`DXVK_NVAPI_DRS_SETTINGS` keys, keeping the first `.lle-bak` backup safe across
repeated syncs, preserving wrappers like `mangohud`/`gamemoderun`/`%command%`
args, and refusing live writes while Steam is running—`--dry-run` still runs
while Steam is open).

## Streamline components

The CLI can inspect, update, restore, and recover installed Streamline components.
Its `--package` option accepts an **extracted NVIDIA production DLL folder**
(the SDK's `bin/x64` directory), not development binaries or a ZIP. Older SDK
folders without `package-components.json` must contain all 11 supported
Streamline DLLs. The Linux GUI also provides SDK downloads and version selection.

```sh
dlss-swapper-linux streamline inspect --path "/games/My Game"
dlss-swapper-linux streamline update --path "/games/My Game" --package "/packages/streamline/bin/x64" --dry-run
dlss-swapper-linux streamline update --path "/games/My Game" --package "/packages/streamline/bin/x64" --yes
dlss-swapper-linux streamline restore --path "/games/My Game" --dry-run
dlss-swapper-linux streamline restore --path "/games/My Game" --yes
dlss-swapper-linux streamline recover --path "/games/My Game" --dry-run
dlss-swapper-linux streamline recover --path "/games/My Game" --yes
```

Only already-installed supported components are replaced. Close the game before
updating or restoring. Dry-run lists the current components and recovery status;
it does not validate package contents, check signatures, create backups, or
write game/cache/state files. The Linux GUI exposes the same operations via the
**Streamline (experimental)** button inside a game's Details window, with SDK
version selection and component comparison. Updates, restore and recovery
require confirmation.

## Reset application data

`dlss-swapper-linux reset --yes` removes LLE's Linux configuration and application
cache, including the saved game library and settings. Artwork cached beside a
SteamLibrary, keyring proxy passwords, and game-local backups are preserved.
