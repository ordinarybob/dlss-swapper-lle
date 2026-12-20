# Packaging

See [building from source](../docs/BUILDING.md) for SDK requirements and commands.
Run the Windows scripts from this directory:

- `build_Portable.cmd` compiles the portable application.
- `package_Portable.cmd` creates its ZIP in `Output/`, using PowerShell 7.
- `build_Installer.cmd` compiles the installer's application files;
  `package_Installer.cmd` creates the installer using NSIS.

The [Linux packaging script](../linux/Package-Portable.ps1) creates one archive
containing the desktop application, CLI and shared runtime.

See the [changelog](../CHANGELOG-LLE.md) and [GitHub Releases](https://github.com/ordinarybob/dlss-swapper-lle/releases).
Pushing a matching `v<version>` tag automatically runs tests, builds, packaged-binary
smoke tests, generates `SHA256SUMS.txt`, and publishes the GitHub Release directly
from [`.github/workflows/build-lle.yml`](../.github/workflows/build-lle.yml).
