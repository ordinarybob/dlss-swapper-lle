# Building DLSS Swapper LLE

Use the .NET 10 SDK selected by [global.json](../global.json).

## Windows

Build on Windows x64:

```powershell
dotnet publish "src/DLSS Swapper.csproj" -c Release_Portable -r win-x64 --self-contained true
```

To create the portable ZIP, run these scripts from the `package` directory
with PowerShell 7 installed:

```powershell
Set-Location package
.\build_Portable.cmd
.\package_Portable.cmd
```

The archive is written to `package/Output`. Windows Release packaging strips `.pdb`
debug symbols automatically. NSIS is required only for the separate installer scripts.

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

The four xUnit test suites are executed via `dotnet test`:

```sh
dotnet test tests/DllRegistry.Tests/DllRegistry.Tests.csproj -c Release
dotnet test tests/DialogLifecycle.Tests/DialogLifecycle.Tests.csproj -c Release
dotnet test linux/DlssSwapper.Linux.Tests/DlssSwapper.Linux.Tests.csproj -c Release
dotnet test linux/DlssSwapper.Linux.Gui.Tests/DlssSwapper.Linux.Gui.Tests.csproj -c Release
```

`DlssSwapper.Linux.StateWorker` is a test-support subprocess helper built transitively by `DlssSwapper.Linux.Tests`.

The [Linux guide](../linux/README.md) lists desktop dependencies and runtime requirements.
