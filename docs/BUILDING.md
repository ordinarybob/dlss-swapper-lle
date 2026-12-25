# Building DLSS Swapper LLE

Use the .NET 10 SDK selected by [global.json](../global.json).

## Windows

Build on Windows x64:

```powershell
dotnet publish "src/DLSS Swapper.csproj" -c Release_Portable -r win-x64 --self-contained true
```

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
debug symbols automatically. GitHub Actions (`.github/workflows/build-lle.yml`)
builds and smoke-tests both the portable ZIP and the NSIS installer automatically.

## Linux

```sh
dotnet restore linux/DlssSwapper.Linux.Gui/DlssSwapper.Linux.Gui.csproj -r linux-x64
dotnet build linux/DlssSwapper.Linux.Cli/DlssSwapper.Linux.Cli.csproj -c Release
dotnet build linux/DlssSwapper.Linux.Gui/DlssSwapper.Linux.Gui.csproj -c Release -r linux-x64 --no-restore
dotnet run --project linux/DlssSwapper.Linux.Cli -- --help
dotnet run --project linux/DlssSwapper.Linux.Gui
```

Package the desktop application and CLI with one shared runtime using PowerShell 7.4 or newer:

```sh
pwsh -File linux/Package-Portable.ps1 -Dotnet dotnet
```

`linux/Package-Portable.ps1` automatically runs `dotnet restore` for `DlssSwapper.Linux.Gui.csproj -r linux-x64` unless `-SkipRestore` is supplied, and writes the archive to `package/Output/DLSS.Swapper-LLE-<version>-linux-x64.tar.gz` by default (override with `-OutputPath`).

## Tests

The four xUnit test suites are executed via `scripts/Invoke-TestSuite.ps1` (which
wraps `dotnet test` with `--blame-hang` detection and automatic `Sequence.xml`
hung-test reporting) or directly via `dotnet test`:

```sh
pwsh -File scripts/Invoke-TestSuite.ps1 -Project tests/DllRegistry.Tests/DllRegistry.Tests.csproj
pwsh -File scripts/Invoke-TestSuite.ps1 -Project tests/DialogLifecycle.Tests/DialogLifecycle.Tests.csproj
pwsh -File scripts/Invoke-TestSuite.ps1 -Project linux/DlssSwapper.Linux.Tests/DlssSwapper.Linux.Tests.csproj
pwsh -File scripts/Invoke-TestSuite.ps1 -Project linux/DlssSwapper.Linux.Gui.Tests/DlssSwapper.Linux.Gui.Tests.csproj
```

`DlssSwapper.Linux.StateWorker` is a test-support subprocess helper built transitively by `DlssSwapper.Linux.Tests`.

The [Linux guide](../linux/README.md) lists desktop dependencies and runtime requirements.
