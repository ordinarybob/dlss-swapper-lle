# Packaging

See [building from source](../docs/BUILDING.md) for SDK requirements and build
commands. Run the Windows scripts from this directory; shared paths and the app
version live in `config.cmd`:

- `build_Portable.cmd` compiles the portable app without `.pdb` debug symbols.
- `package_Portable.cmd` creates `Output/DLSS.Swapper-LLE-<version>-windows-x64-portable.zip` using PowerShell 7.
- `build_Installer.cmd` compiles the installer app files without `.pdb` debug symbols.
- `package_Installer.cmd` creates `Output/DLSS.Swapper-LLE-<version>-windows-x64-installer.exe` using PowerShell 7 and NSIS.

Skip `build_all.cmd` for routine packaging. It runs `extras/update_manifest.cmd`
first, which downloads and verifies the latest upstream catalog and overwrites
`src/Assets/static_manifest.json`.

## Windows installer behavior

- Refuses to install over a folder containing a portable `StoredData` library or
  an existing `DLSS Swapper LLE.exe` without `uninstall.log`, returning exit code
  `3` in silent mode.
- Checks those guards both before and after appending `\DLSS Swapper LLE` to
  paths that do not contain `dlss`.
- Refuses to install or uninstall while the app is running, returning exit code
  `2` in silent mode.
- Upgrades remove only files recorded in `uninstall.log`.
- Uninstalling asks before deleting `%LOCALAPPDATA%\DLSS Swapper` and defaults
  to **No**. Silent uninstalls always keep that folder.

## Linux packaging and version bumps

The [Linux packaging script](../linux/Package-Portable.ps1) reads `app_version`
from `config.cmd`, bundles the desktop app, CLI, and shared runtime into one
archive, updates relative README links for the extracted folder, and checks that
all seven required license notice files are present.

When bumping the version, update all six locations together so CI passes:

1. `package/config.cmd` (`app_version`)
2. `src/DLSS Swapper.csproj` (`<Version>`)
3. `src/app.manifest` (`version`)
4. `linux/DlssSwapper.Linux.Cli/DlssSwapper.Linux.Cli.csproj` (`<Version>`)
5. `linux/DlssSwapper.Linux.Gui/DlssSwapper.Linux.Gui.csproj` (`<Version>`)
6. `package/NSIS/Installer.nsi` (`MUI_VERSION`, `VIProductVersion`, `FileVersion`, `DisplayVersion`)

Add a matching `## V<version>` section in `CHANGELOG-LLE.md` before pushing the
`v<version>` tag so release notes are pulled from the changelog instead of
auto-generated. Pushing the tag runs all four test suites, builds and checks the
Windows and Linux packages, generates `SHA256SUMS.txt`, and publishes the
GitHub Release via
[`.github/workflows/build-lle.yml`](../.github/workflows/build-lle.yml).
