#requires -Version 5.1
<#
    Test-Portable.ps1
    Proves the portable zip is usable on a machine where nothing may be installed:
    it extracts to a folder whose path contains a space, checks the payload is the
    one the installer carries, runs the app's own save script from that folder, and
    requires the snapshot to land in the same home the installed app uses.

    The same script runs on a runner and on a desktop, so a failure means the app or
    the zip, never a difference between two copies of the check.

    Examples
      powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\Test-Portable.ps1 -Zip .\dist\SessionRecovery-4.0.1-portable.zip
      pwsh -File .\installer\Test-Portable.ps1 -Zip $zip -KeepExtracted
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Zip,
    # Leaves the extracted folder behind for a person to look at.
    [switch]$KeepExtracted
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $Zip)) { throw "No portable zip at $Zip." }
$Zip = (Resolve-Path -LiteralPath $Zip).Path

$hashFile = "$Zip.sha256"
if (-not (Test-Path -LiteralPath $hashFile)) { throw "The portable zip has no .sha256 beside it: $hashFile" }
$expected = ((Get-Content -LiteralPath $hashFile -Raw) -split '\s+')[0].Trim().ToUpperInvariant()
$actual = (Get-FileHash -LiteralPath $Zip -Algorithm SHA256).Hash
if ($expected -ne $actual) { throw "The .sha256 does not match the zip: $expected vs $actual" }

# A path with a space, under the temp folder, owned by the signed-in user.
$root = Join-Path ([IO.Path]::GetTempPath()) 'portable test'
if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
New-Item -ItemType Directory -Path $root -Force | Out-Null
Expand-Archive -LiteralPath $Zip -DestinationPath $root -Force

$payload = @(
    'SessionRecovery.exe', 'SessionRecovery.psm1', 'Save-Session.ps1', 'Restore-Session.ps1',
    'Tray-SessionRecovery.ps1', 'Watch-Session.ps1', 'Diagnostics.ps1', 'RunHidden.vbs',
    'Studio-SessionRecovery.ps1', 'Strings.ps1', 'StudioTheme.ps1', 'StudioControls.cs',
    'StudioControlsLoader.ps1', 'Control-SessionRecovery.ps1', 'SessionRecovery.ico', 'README.md',
    'PORTABLE.txt'
)
$missing = @($payload | Where-Object { -not (Test-Path -LiteralPath (Join-Path $root $_)) })
if ($missing.Count -ne 0) { throw "The zip is missing: $($missing -join ', ')" }

# Windows must never prompt for elevation to run this copy.
$manifest = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\SessionRecoveryLauncher.manifest'
if (-not (Select-String -LiteralPath $manifest -Pattern 'requestedExecutionLevel level="asInvoker"' -Quiet)) {
    throw 'The launcher manifest no longer requests asInvoker, so Windows could prompt for elevation.'
}

# Nothing may be written outside the user's own profile.
$outside = @($env:ProgramFiles, ${env:ProgramFiles(x86)}, $env:ProgramData) |
    Where-Object { $_ -and (Test-Path -LiteralPath $_) }
$beforeOutside = @{}
foreach ($folder in $outside) {
    $beforeOutside[$folder] = @(Get-ChildItem -LiteralPath $folder -Force -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty Name)
}

$snapshots = Join-Path $env:LOCALAPPDATA 'SessionRecovery\snapshots'
if (Test-Path -LiteralPath $snapshots) { Remove-Item -LiteralPath $snapshots -Recurse -Force }
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Save-Session.ps1') -Force
if (-not $?) { throw 'Save-Session.ps1 failed from the extracted folder.' }

$saved = @(Get-ChildItem -LiteralPath $snapshots -Filter 'session-*.json*' -ErrorAction SilentlyContinue)
if ($saved.Count -eq 0) { throw "No snapshot appeared in $snapshots." }

foreach ($folder in $outside) {
    $now = @(Get-ChildItem -LiteralPath $folder -Force -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Name)
    $added = @($now | Where-Object { $beforeOutside[$folder] -notcontains $_ })
    if ($added.Count -ne 0) { throw "The portable run wrote outside the profile: $folder -> $($added -join ', ')" }
}

Write-Host "PASS portable zip: extracted to $root"
Write-Host "PASS snapshot: $($saved[0].FullName)"
Write-Host 'PASS launcher requests asInvoker and nothing was written outside the profile.'

if (-not $KeepExtracted) { Remove-Item -LiteralPath $root -Recurse -Force }
