@echo off
setlocal
set "current_directory=%~dp0"
set "target_manifest=%current_directory%..\src\Assets\static_manifest.json"
set "temp_manifest=%target_manifest%.tmp"

if exist "%temp_manifest%" del /f /q "%temp_manifest%"

curl.exe --fail --location --silent --show-error --output "%temp_manifest%" --url "https://beeradmoore.github.io/dlss-swapper/manifest.json"
if errorlevel 1 goto :error

pwsh.exe -NoProfile -ExecutionPolicy Bypass -Command ^
  "$ErrorActionPreference='Stop';" ^
  "$text=[IO.File]::ReadAllText('%temp_manifest%');" ^
  "$verifier=[IO.File]::ReadAllText('%current_directory%..\shared\DlssSwapper.Shared\ManifestSignatureVerifier.cs');" ^
  "$pemLines=[regex]::Matches($verifier,'\"([^\"]+)\"') | Where-Object { $_.Groups[1].Value -match 'BEGIN PUBLIC KEY|END PUBLIC KEY|^[A-Za-z0-9+/=]{20,}' } | ForEach-Object { $_.Groups[1].Value.Replace('\n','') };" ^
  "$pem=($pemLines -join [Environment]::NewLine);" ^
  "$m=[regex]::Matches($text,'\"manifest_signature_ecdsa\"\s*:\s*\"([^\"]*)\"');" ^
  "if ($m.Count -ne 1 -or [string]::IsNullOrWhiteSpace($m[0].Groups[1].Value)) { throw 'Missing manifest_signature_ecdsa field.'; }" ^
  "$g=$m[0].Groups[1];" ^
  "$sig=[Convert]::FromBase64String((ConvertFrom-Json ('\"' + $g.Value + '\"')));" ^
  "$unsigned=[Text.Encoding]::UTF8.GetBytes($text.Remove($g.Index,$g.Length));" ^
  "$ecdsa=[System.Security.Cryptography.ECDsa]::Create();" ^
  "try { $ecdsa.ImportFromPem($pem); if (-not $ecdsa.VerifyData($unsigned,$sig,[System.Security.Cryptography.HashAlgorithmName]::SHA384)) { throw 'ECDSA signature verification failed.'; } } finally { $ecdsa.Dispose(); }"
if errorlevel 1 goto :error

move /y "%temp_manifest%" "%target_manifest%" >nul
if errorlevel 1 goto :error
echo Updated and verified static_manifest.json.
exit /b 0

:error
if exist "%temp_manifest%" del /f /q "%temp_manifest%"
echo ERROR: Failed to update static_manifest.json safely.
exit /b 1
