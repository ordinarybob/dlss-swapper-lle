param(
    [Parameter(Mandatory)]
    [string]$Project,
    [string]$Configuration = 'Release',
    [int]$HangTimeoutSeconds = 45,
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'

if ($HangTimeoutSeconds -lt 5) {
    throw "HangTimeoutSeconds must be at least 5 seconds (received $HangTimeoutSeconds)."
}

$resultsDir = Join-Path ([IO.Path]::GetTempPath()) ('lle-testresults-' + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $resultsDir -Force)

try {
    $dotnetArgs = @(
        'test'
        '--configuration', $Configuration
        '--blame-hang'
        '--blame-hang-timeout', "${HangTimeoutSeconds}s"
        '--blame-hang-dump-type', 'none'
        '--results-directory', $resultsDir
        '--logger', 'console;verbosity=normal'
    )
    if ($NoRestore) {
        $dotnetArgs += '--no-restore'
    }
    $dotnetArgs += $Project

    Write-Host "Running test suite '$Project' (hang timeout: ${HangTimeoutSeconds}s)..."
    & dotnet @dotnetArgs
    $exitCode = $LASTEXITCODE

    $sequenceFiles = @(Get-ChildItem -LiteralPath $resultsDir -Recurse -Filter 'Sequence*.xml' -File -ErrorAction SilentlyContinue)
    $hungDetected = $false

    foreach ($seqFile in $sequenceFiles) {
        try {
            $raw = Get-Content -LiteralPath $seqFile.FullName -Raw
            if ([string]::IsNullOrWhiteSpace($raw)) { continue }
            $doc = [xml]$raw
            $allTests = @($doc.SelectNodes('//Test'))
            $unfinished = @($allTests | Where-Object { $_.GetAttribute('IsCompleted') -eq 'false' })
            if ($unfinished.Count -gt 0) {
                $hungDetected = $true
                $completed = @($allTests | Where-Object { $_.GetAttribute('IsCompleted') -eq 'true' } | Select-Object -Last 5)
                foreach ($hung in $unfinished) {
                    $name = $hung.GetAttribute('Name')
                    $source = $hung.GetAttribute('Source')
                    $msg = "Test '$name' ($source) hung past ${HangTimeoutSeconds}s and was terminated by Invoke-TestSuite.ps1."
                    Write-Host "::error title=Hung Test Detected::$msg"
                    [Console]::Error.WriteLine("[HUNG-TEST-RESOLVER] $msg")
                }
                if ($completed.Count -gt 0) {
                    Write-Host "[HUNG-TEST-RESOLVER] Last $($completed.Count) completed test(s) before hang:"
                    foreach ($c in $completed) {
                        Write-Host "  - $($c.GetAttribute('Name'))"
                    }
                }
            }
        }
        catch {
            Write-Warning "Failed to parse VSTest blame sequence file '$($seqFile.FullName)': $_"
        }
    }

    if ($hungDetected -and $exitCode -eq 0) {
        $exitCode = 124
    }

    exit $exitCode
}
finally {
    if (Test-Path -LiteralPath $resultsDir) {
        Remove-Item -LiteralPath $resultsDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
