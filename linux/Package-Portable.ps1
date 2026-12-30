param(
    [string]$Dotnet = 'dotnet',
    [string]$OutputPath,
    [string]$SourceRevisionId,
    [switch]$SkipRestore
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (!$Dotnet) {
    $Dotnet = 'dotnet'
}
$output = if ($OutputPath) { [IO.Path]::GetFullPath($OutputPath) } else {
    $configPath = Join-Path $repo 'package/config.cmd'
    $versionLine = Get-Content -LiteralPath $configPath | Where-Object { $_ -match '^\s*set\s+app_version=(.+)$' } | Select-Object -First 1
    if (-not $versionLine) { throw "Could not read app_version from $configPath" }
    $appVersion = ($versionLine -replace '^\s*set\s+app_version=', '').Trim()
    [IO.Path]::GetFullPath((Join-Path $repo "package/Output/DLSS.Swapper-LLE-$appVersion-linux-x64.tar.gz"))
}
$stageRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'obj'))
$stage = Join-Path $stageRoot ('package-' + [Guid]::NewGuid().ToString('N'))
$temporary = $output + '.tmp'
if (Test-Path -LiteralPath $temporary) { throw "Existing package operation or unfinished archive: $temporary" }
[void](New-Item -ItemType Directory -Path $stage)
try {
    if (!$SkipRestore) {
        $guiProject = Join-Path $PSScriptRoot 'DlssSwapper.Linux.Gui/DlssSwapper.Linux.Gui.csproj'
        & $Dotnet restore $guiProject -r linux-x64
        if ($LASTEXITCODE -ne 0) { throw "Restore failed: $guiProject" }
    }
    foreach ($app in @(@('Cli', 'cli'), @('Gui', 'app'))) {
        $project = Join-Path $PSScriptRoot "DlssSwapper.Linux.$($app[0])/DlssSwapper.Linux.$($app[0]).csproj"
        [string[]]$revisionArguments = @()
        if ($SourceRevisionId) { $revisionArguments = @("-p:SourceRevisionId=$SourceRevisionId") }
        & $Dotnet publish $project -c Release -r linux-x64 --self-contained true --no-restore '-p:LlePackageFormat=tar.gz' @revisionArguments -o (Join-Path $stage $app[1]) -v minimal
        if ($LASTEXITCODE -ne 0) { throw "Publish failed: $($app[0])" }
    }
    $package = Join-Path $stage 'app'
    # Keep one shared runtime. Never silently choose between different dependencies.
    $duplicates = 0
    $duplicateBytes = 0L
    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $stage 'cli') -Recurse -File -Force) {
        if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link: $($file.FullName)" }
        $name = [IO.Path]::GetRelativePath((Join-Path $stage 'cli'), $file.FullName)
        $target = Join-Path $package $name
        if (Test-Path -LiteralPath $target) {
            if ((Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {
                throw "Conflicting CLI and GUI dependency: $name"
            }
            $duplicates++
            $duplicateBytes += $file.Length
        } else {
            [void](New-Item -ItemType Directory -Force -Path (Split-Path $target -Parent))
            Move-Item -LiteralPath $file.FullName -Destination $target
        }
    }
    Write-Output "Shared $duplicates identical files ($duplicateBytes bytes)."
    foreach ($asset in @('tools/osslsigncode', 'tools/lib/libcrypto.so.3', 'tools/lib/libssl.so.3',
            'tools/lib/libz.so.1', 'tools/lib/libzstd.so.1', 'trust/code-signing.pem', 'trust/timestamp-signing.pem',
            'dlss-swapper-linux', 'dlss-swapper-linux-gui')) {
        if (!(Test-Path -LiteralPath (Join-Path $package $asset) -PathType Leaf)) { throw "Missing $asset" }
    }
    $linuxReadme = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'README.md'))
    $linuxReadme = $linuxReadme.Replace('(DlssSwapper.Linux.Cli/README.md)', '(CLI-README.md)')
    $linuxReadme = $linuxReadme.Replace('(Runtime/VERIFIER-SOURCES.md)', '(VERIFIER-SOURCES.md)')
    $linuxReadme = $linuxReadme.Replace('(Runtime/trust/README.md)', '(trust/README.md)')
    $linuxReadme = $linuxReadme.Replace('(../docs/BUILDING.md)', '(https://github.com/ordinarybob/dlss-swapper-lle/blob/main/docs/BUILDING.md)')
    [IO.File]::WriteAllText((Join-Path $package 'README.md'), $linuxReadme)

    $cliReadme = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'DlssSwapper.Linux.Cli/README.md'))
    $cliReadme = $cliReadme.Replace('(../README.md)', '(README.md)')
    [IO.File]::WriteAllText((Join-Path $package 'CLI-README.md'), $cliReadme)
    # Notices cover the entire archive, including the CLI/runtime.
    $requiredNotices = @(
        'Acknowledgements/SkiaSharp/license.txt',
        'Acknowledgements/SkiaSharp/third-party-notices.txt',
        'Acknowledgements/HarfBuzzSharp/license.txt',
        'Acknowledgements/HarfBuzzSharp/third-party-notices.txt',
        'Acknowledgements/.NET Runtime/license.txt',
        'Acknowledgements/.NET Runtime/third-party-notices.txt',
        'Acknowledgements/osslsigncode/COPYING.txt')
    foreach ($notice in $requiredNotices) {
        if (!(Test-Path -LiteralPath (Join-Path $package $notice) -PathType Leaf)) {
            throw "Required notice file was not published: $notice"
        }
    }
    [void](New-Item -ItemType Directory -Force -Path (Split-Path $output -Parent))
    $stream = [IO.File]::Create($temporary)
    $gzip = [IO.Compression.GZipStream]::new($stream, [IO.Compression.CompressionLevel]::Optimal)
    $writer = [System.Formats.Tar.TarWriter]::new($gzip, $true)
    try {
        # Include hidden/dot-prefixed directories on Linux (e.g. Acknowledgements/.NET Runtime).
        foreach ($file in Get-ChildItem -LiteralPath $package -Recurse -Force | Sort-Object FullName) {
            if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link: $($file.FullName)" }
            $name = [IO.Path]::GetRelativePath($package, $file.FullName).Replace('\', '/')
            $type = if ($file.PSIsContainer) { [System.Formats.Tar.TarEntryType]::Directory } else { [System.Formats.Tar.TarEntryType]::RegularFile }
            $entry = [System.Formats.Tar.PaxTarEntry]::new($type, $name)
            $executable = $file.PSIsContainer -or $name -match '^(dlss-swapper-linux|dlss-swapper-linux-gui|tools/osslsigncode)$'
            $entry.Mode = [IO.UnixFileMode]$(if ($executable) { 493 } else { 420 }) # 0755 / 0644
            if ($file.PSIsContainer) { $writer.WriteEntry($entry); continue }
            $payloadStream = [IO.File]::OpenRead($file.FullName)
            try { $entry.DataStream = $payloadStream; $writer.WriteEntry($entry) } finally { $payloadStream.Dispose() }
        }
    } finally { $writer.Dispose(); $gzip.Dispose(); $stream.Dispose() }
    # Verify required notice entries (including dot-prefixed directories) were written to the tarball.
    $archivedEntries = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $verifyStream = [IO.File]::OpenRead($temporary)
    $verifyGzip = [IO.Compression.GZipStream]::new($verifyStream, [IO.Compression.CompressionMode]::Decompress)
    $verifyReader = [System.Formats.Tar.TarReader]::new($verifyGzip, $true)
    try {
        while ($null -ne ($tarEntry = $verifyReader.GetNextEntry($false))) {
            [void]$archivedEntries.Add($tarEntry.Name.TrimStart('./'))
        }
    } finally { $verifyReader.Dispose(); $verifyGzip.Dispose(); $verifyStream.Dispose() }
    foreach ($notice in $requiredNotices) {
        if (!$archivedEntries.Contains($notice)) {
            throw "Required notice file is missing from generated archive: $notice"
        }
    }
    # Only replace the stable archive after publish and archive generation succeed.
    [IO.File]::Move($temporary, $output, $true)
    Get-FileHash -LiteralPath $output -Algorithm SHA256
    Write-Output "Published $output; native Linux verification is still required."
} finally {
    # This invocation owns only its new staging directory and temporary archive.
    $resolvedStage = [IO.Path]::GetFullPath($stage)
    if ([IO.Path]::GetDirectoryName($resolvedStage) -ne $stageRoot -or
        [IO.Path]::GetFileName($resolvedStage) -notmatch '^package-[0-9a-f]{32}$') {
        throw "Refusing cleanup outside package staging: $resolvedStage"
    }
    Remove-Item -LiteralPath $resolvedStage -Recurse -Force
    if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary -Force }
}
