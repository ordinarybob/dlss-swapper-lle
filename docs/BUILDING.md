# Building DLSS Swapper LLE

Install the .NET 10 SDK selected by [global.json](../global.json).

## Windows

Publish on Windows x64:

```powershell
dotnet publish "src/DLSS Swapper.csproj" -c Release_Portable -r win-x64 --self-contained true -p:PublishDir=bin\publish\portable\ -p:SourceRevisionId=<git-sha>
```

Use `-c Release` and `bin\publish\installer\` for the installer build. Restore
uses the feed configured in `nuget.config`.

To create the portable ZIP or installer, run these scripts from the `package`
directory with PowerShell 7 installed. The installer script also needs NSIS on
`PATH`.

```powershell
Set-Location package
.\build_Portable.cmd
.\package_Portable.cmd
.\build_Installer.cmd
.\package_Installer.cmd
```

Output goes to `package/Output`. Release packaging strips `.pdb` files and
includes `LICENSE` and `SkiaSharp` third-party notices. Skip `build_all.cmd`
unless you want to refresh `src/Assets/static_manifest.json` from upstream.

## Linux

On a source ZIP download or NTFS checkout, restore the execute bit on the
bundled verifier first:

```sh
chmod +x linux/Runtime/tools/osslsigncode
```

Build the CLI first, then restore and build the GUI for `linux-x64` to match CI:

```sh
dotnet build linux/DlssSwapper.Linux.Cli/DlssSwapper.Linux.Cli.csproj -c Release
dotnet restore linux/DlssSwapper.Linux.Gui/DlssSwapper.Linux.Gui.csproj -r linux-x64
dotnet build linux/DlssSwapper.Linux.Gui/DlssSwapper.Linux.Gui.csproj -c Release -r linux-x64 --no-restore
dotnet run --project linux/DlssSwapper.Linux.Cli -c Release --no-build -- --help
dotnet run --project linux/DlssSwapper.Linux.Gui -c Release --no-build
```

Package the desktop app and CLI together using PowerShell 7.4 or newer:

```sh
pwsh -File linux/Package-Portable.ps1 -Dotnet dotnet -SourceRevisionId <git-sha>
```

This script reads the version from `package/config.cmd`, writes
`package/Output/DLSS.Swapper-LLE-<version>-linux-x64.tar.gz`, rewrites archive
README links, and checks that all required third-party notices are included.

## Tests

Run each test suite with `scripts/Invoke-TestSuite.ps1`, which builds in
`Release` and reports hung tests. Pass `-HangTimeoutSeconds 90` to match CI:

```powershell
# Windows
pwsh -File scripts/Invoke-TestSuite.ps1 -Project tests/DllRegistry.Tests/DllRegistry.Tests.csproj -HangTimeoutSeconds 90
pwsh -File scripts/Invoke-TestSuite.ps1 -Project tests/DialogLifecycle.Tests/DialogLifecycle.Tests.csproj -HangTimeoutSeconds 90

# Linux
pwsh -File scripts/Invoke-TestSuite.ps1 -Project linux/DlssSwapper.Linux.Tests/DlssSwapper.Linux.Tests.csproj -HangTimeoutSeconds 90
pwsh -File scripts/Invoke-TestSuite.ps1 -Project linux/DlssSwapper.Linux.Gui.Tests/DlssSwapper.Linux.Gui.Tests.csproj -HangTimeoutSeconds 90
```

## CI and releases

GitHub Actions runs both Windows test suites, builds and checks the Windows
packages, runs both Linux test suites, and smoke-tests the Linux archive and
CLI. It does not execute the Windows installer or launch either desktop window.
Pushing a matching `v<version>` tag publishes the GitHub Release with
`SHA256SUMS.txt` and notes from `CHANGELOG-LLE.md`.

See the [Linux guide](../linux/README.md) for runtime dependencies.
