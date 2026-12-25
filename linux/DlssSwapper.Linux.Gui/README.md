# DLSS Swapper LLE Linux desktop

The native Linux desktop scans game libraries, imports several games at once,
automatically suggests launch executables, organizes libraries with arbitrary
per-game and batch **tags**, sorts by name/DLSS version/tag, filters by updates
available, modified backups, DLL/SDK technology, or tags, and applies DLL updates
or **Restore backups** across selected games in parallel. It discovers
native/Flatpak Steam, Lutris, Bottles, Legendary/Heroic, and configured Wine
prefixes (including Epic v2 and Ubisoft Connect fallbacks), discovers NVIDIA NGX
OTA models across native configs and Proton/Wine/Bottles prefixes, provides
per-game/global/batch `dxvk-nvapi` DLSS preset controls with safe Steam
`localconfig.vdf` Launch Options sync, and includes optional GitHub release
update notifications. Streamline controls download SDK releases, compare
component versions, upgrade or downgrade game-local DLLs, and restore original
files.

The Avalonia application shares saved games, settings and history with the
Linux command-line tool.

See the [Linux guide](../README.md) for installation, launcher discovery,
game import, updates and platform requirements. The [feature list](../../docs/FEATURE_CLUSTERS.md)
covers the interface and workflows; [building from source](../../docs/BUILDING.md)
covers development and packaging.
