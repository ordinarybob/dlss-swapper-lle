# Packaging

See [building from source](../docs/BUILDING.md) for SDK requirements and commands.
Run the Windows scripts from this directory (settings live in `config.cmd`):

- `build_Portable.cmd` compiles the portable application (stripping `.pdb` symbols).
- `package_Portable.cmd` creates `Output/DLSS.Swapper-LLE-<version>-windows-x64-portable.zip` using PowerShell 7.
- `build_Installer.cmd` compiles the installer's application files (stripping `.pdb` symbols).
- `package_Installer.cmd` creates `Output/DLSS.Swapper-LLE-<version>-windows-x64-installer.exe` using PowerShell 7 and NSIS (`makensis.exe` on `PATH`).

Avoid `build_all.cmd` for routine packaging—it runs `extras/update_manifest.cmd`
first, which downloads and verifies the upstream catalog before replacing
`src/Assets/static_manifest.json`.

## Windows installer behavior

- Refuses to install over a folder containing a portable `StoredData` library or an
  existing `DLSS Swapper LLE.exe` without `uninstall.log` (silent exit code `3`).
- Checks those guards before and after appending `\DLSS Swapper LLE` to paths
  that don't contain `dlss`, and refuses to install/uninstall while running
  (silent exit code `2`).
- Upgrades remove only files listed in `uninstall.log`.
- Uninstalling asks before removing shared `%LOCALAPPDATA%\DLSS Swapper` data
  (defaulting to **No**) and always keeps it on silent uninstall.

## Linux packaging and version bumps

The [Linux packaging script](../linux/Package-Portable.ps1) reads `app_version`
from `config.cmd`, creates one archive containing the desktop application, CLI,
and shared runtime, rewrites relative README links for the extracted archive, and
verifies all seven required notice files (`SkiaSharp`, `HarfBuzzSharp`,
`.NET Runtime`, and `osslsigncode`).

When bumping the version, update all six stamped locations together (CI checks
them against `config.cmd`):

1. `package/config.cmd` (`app_version`)
2. `src/DLSS Swapper.csproj` (`<Version>`)
3. `src/app.manifest` (`version`)
4. `linux/DlssSwapper.Linux.Cli/DlssSwapper.Linux.Cli.csproj` (`<Version>`)
5. `linux/DlssSwapper.Linux.Gui/DlssSwapper.Linux.Gui.csproj` (`<Version>`)
6. `package/NSIS/Installer.nsi` (`MUI_VERSION`, `VIProductVersion`, `FileVersion`, `DisplayVersion`)

Also add a matching `## V<version>` section in `CHANGELOG-LLE.md` before pushing
the `v<version>` tag (otherwise release publishing falls back to auto-generated
notes). See the [changelog](../CHANGELOG-LLE.md) and
[GitHub Releases](https://github.com/ordinarybob/dlss-swapper-lle/releases).
Pushing a matching `v<version>` tag runs all four test suites, builds and
smoke-tests the Windows and Linux artifacts, generates `SHA256SUMS.txt`, and
publishes the GitHub Release from
[`.github/workflows/build-lle.yml`](../.github/workflows/build-lle.yml).
