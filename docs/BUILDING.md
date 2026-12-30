# Building DLSS Swapper LLE

Use the .NET 10 SDK selected by [global.json](../global.json).

## Windows

Build on Windows x64 (restore pulls `CommunityToolkit.Labs` from the feed
configured in `nuget.config`):

```powershell
dotnet publish "src/DLSS Swapper.csproj" -c Release_Portable -r win-x64 --self-contained true -p:PublishDir=bin\publish\portable\ -p:SourceRevisionId=<git-sha>
```

Use `-c Release` when publishing for the installer (`bin\publish\installer\`).
To create the portable ZIP or NSIS installer, run these scripts from the `package`
directory with PowerShell 7 installed (and NSIS on `PATH` for the installer):

```powershell
Set-Location package
.\build_Portable.cmd
.\package_Portable.cmd
.\build_Installer.cmd
.\package_Installer.cmd
```

Artifacts are written to `package/Output`. Windows Release packaging strips `.pdb`
debug symbols automatically and includes `LICENSE` and `SkiaSharp` third-party
notices. Avoid running `build_all.cmd` unless you intend to overwrite
`src/Assets/static_manifest.json` via `extras/update_manifest.cmd`.

## Linux

If building from a source ZIP download or an NTFS-mounted checkout, restore the
execute bit on the bundled verifier first (`git clone` on Linux keeps it):

```sh
chmod +x linux/Runtime/tools/osslsigncode
```

Build the CLI first, then restore and build the GUI for `linux-x64` (matching CI
so RID-specific assets do not collide with the CLI build):

```sh
dotnet build linux/DlssSwapper.Linux.Cli/DlssSwapper.Linux.Cli.csproj -c Release
dotnet restore linux/DlssSwapper.Linux.Gui/DlssSwapper.Linux.Gui.csproj -r linux-x64
dotnet build linux/DlssSwapper.Linux.Gui/DlssSwapper.Linux.Gui.csproj -c Release -r linux-x64 --no-restore
dotnet run --project linux/DlssSwapper.Linux.Cli -c Release --no-build -- --help
dotnet run --project linux/DlssSwapper.Linux.Gui -c Release --no-build
```

Package the desktop application and CLI with one shared runtime using PowerShell 7.4 or newer:

```sh
pwsh -File linux/Package-Portable.ps1 -Dotnet dotnet -SourceRevisionId <git-sha>
```

`linux/Package-Portable.ps1` automatically runs `dotnet restore` for
`DlssSwapper.Linux.Gui.csproj -r linux-x64` unless `-SkipRestore` is supplied,
reads the version from `package/config.cmd`, writes
`package/Output/DLSS.Swapper-LLE-<version>-linux-x64.tar.gz` by default
(override with `-OutputPath`), stages `CLI-README.md` with tarball-safe links,
and verifies seven required license notice files (`SkiaSharp`, `HarfBuzzSharp`,
`.NET Runtime`, and `osslsigncode`).

## Tests

The four xUnit test suites run via `scripts/Invoke-TestSuite.ps1` (which wraps
`dotnet test` in `Release` with `--blame-hang` detection and `Sequence*.xml`
hung-test reporting). Its default hang timeout is `45s`; pass
`-HangTimeoutSeconds 90` to match CI and allow the `60s` Linux GUI watchdog to
finish:

```powershell
# Run on Windows
pwsh -File scripts/Invoke-TestSuite.ps1 -Project tests/DllRegistry.Tests/DllRegistry.Tests.csproj -HangTimeoutSeconds 90
pwsh -File scripts/Invoke-TestSuite.ps1 -Project tests/DialogLifecycle.Tests/DialogLifecycle.Tests.csproj -HangTimeoutSeconds 90

# Run on Linux
pwsh -File scripts/Invoke-TestSuite.ps1 -Project linux/DlssSwapper.Linux.Tests/DlssSwapper.Linux.Tests.csproj -HangTimeoutSeconds 90
pwsh -File scripts/Invoke-TestSuite.ps1 -Project linux/DlssSwapper.Linux.Gui.Tests/DlssSwapper.Linux.Gui.Tests.csproj -HangTimeoutSeconds 90
```

`DlssSwapper.Linux.StateWorker` is a test-support subprocess helper built transitively by `DlssSwapper.Linux.Tests`.

## CI and releases

GitHub Actions (`.github/workflows/build-lle.yml`) runs the two Windows suites,
builds and inspects the Windows portable ZIP and NSIS installer (it does not
execute the installer or launch the Windows GUI), runs the two Linux suites
(including headless GUI tests), and smoke-tests the Linux CLI and packaged
archive (it does not launch the live Linux desktop window). Pushing a matching
`v<version>` tag publishes the GitHub Release with `SHA256SUMS.txt` and notes
from `CHANGELOG-LLE.md`.

The [Linux guide](../linux/README.md) lists desktop dependencies and runtime requirements.
