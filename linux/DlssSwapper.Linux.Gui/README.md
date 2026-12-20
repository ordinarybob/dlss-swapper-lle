# DLSS Swapper LLE Linux desktop

The native Linux desktop scans game libraries, imports several games at once,
automatically suggests launch executables and applies DLL updates across selected
games. It discovers native/Flatpak Steam, Lutris, Bottles, Legendary/Heroic,
and configured Wine prefixes (including Epic v2 and Ubisoft Connect fallbacks),
provides per-game/global/batch `dxvk-nvapi` DLSS preset controls with copyable
Steam launch options, and includes optional GitHub release update notifications.
Streamline controls download SDK releases, compare component versions,
upgrade or downgrade game-local DLLs, and restore original files.

The Avalonia application shares saved games, settings and history with the
Linux command-line tool.

See the [Linux guide](../README.md) for installation, launcher discovery,
game import, updates and platform requirements. The [feature list](../../docs/FEATURE_CLUSTERS.md)
covers the interface and workflows; [building from source](../../docs/BUILDING.md)
covers development and packaging.
