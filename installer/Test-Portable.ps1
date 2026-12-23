#requires -Version 5.1
<#
    Test-Portable.ps1
    Proves the portable zip is usable on a machine where nothing may be installed:
    it extracts to a folder whose path contains a space, checks the payload is the
    one the installer carries, runs the app's own save script from that folder, and
    requires the snapshot to land in the same home the installed app uses.

    The same script runs on a runner and on a desktop, so a failure means the app or
    the zip, never a difference between two copies of the check.

    Every step prints its own PASS line, the first failure prints FAIL and stops the
    script with a non-zero exit code, and each native call's own exit code is checked
    where it happens rather than read once at the end.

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

$script:step = 0
function Step([string]$name, [scriptblock]$body) {
    $script:step++
    $number = $script:step
    try {
        & $body
        Write-Host ("PASS {0}. {1}" -f $number, $name)
    }
    catch {
        Write-Host ("FAIL {0}. {1}: {2}" -f $number, $name, $_.Exception.Message)
        throw
    }
}

# A native call's exit code belongs to that call, so it is read immediately and never
# carried over to the next one.
function Invoke-Native([string]$exe, [string[]]$arguments) {
    & $exe @arguments
    $code = $LASTEXITCODE
    if ($code -ne 0) { throw "$exe exited with $code." }
}

$root = Join-Path ([IO.Path]::GetTempPath()) 'portable test'
$snapshots = Join-Path $env:LOCALAPPDATA 'SessionRecovery\snapshots'
$outside = @($env:ProgramFiles, ${env:ProgramFiles(x86)}, $env:ProgramData) |
    Where-Object { $_ -and (Test-Path -LiteralPath $_) }
$beforeOutside = @{}
$saved = @()

Step 'the zip exists where it was asked for' {
    if (-not (Test-Path -LiteralPath $Zip -PathType Leaf)) { throw "No portable zip at $Zip." }
    $script:Zip = (Resolve-Path -LiteralPath $Zip).Path
}

Step 'the checksum beside it describes this zip' {
    $hashFile = "$script:Zip.sha256"
    if (-not (Test-Path -LiteralPath $hashFile)) { throw "The portable zip has no .sha256 beside it: $hashFile" }
    $expected = ((Get-Content -LiteralPath $hashFile -Raw) -split '\s+')[0].Trim().ToUpperInvariant()
    $actual = (Get-FileHash -LiteralPath $script:Zip -Algorithm SHA256).Hash
    if ($expected -ne $actual) { throw "The .sha256 does not match the zip: $expected vs $actual" }
}

Step 'the extraction folder is empty before anything is unpacked' {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
    if (Test-Path -LiteralPath $root) { throw "Could not clear the old extraction at $root, so a stale copy could pass." }
    New-Item -ItemType Directory -Path $root -Force | Out-Null
    $existing = @(Get-ChildItem -LiteralPath $root -Force)
    if ($existing.Count -ne 0) { throw "The extraction folder is not empty: $root" }
}

Step 'the zip extracts into a path with a space' {
    Expand-Archive -LiteralPath $script:Zip -DestinationPath $root -Force
}

Step 'the extracted payload is the one the installer carries' {
    $payload = @(
        'SessionRecovery.exe', 'SessionRecovery.psm1', 'Save-Session.ps1', 'Restore-Session.ps1',
        'Tray-SessionRecovery.ps1', 'Watch-Session.ps1', 'Diagnostics.ps1', 'RunHidden.vbs',
        'Studio-SessionRecovery.ps1', 'Strings.ps1', 'StudioTheme.ps1', 'StudioControls.cs',
        'StudioControlsLoader.ps1', 'Control-SessionRecovery.ps1', 'SessionRecovery.ico', 'README.md',
        'PORTABLE.txt'
    )
    $missing = @($payload | Where-Object { -not (Test-Path -LiteralPath (Join-Path $root $_)) })
    if ($missing.Count -ne 0) { throw "The zip is missing: $($missing -join ', ')" }
}

Step 'the launcher asks Windows for no elevation' {
    $manifest = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\SessionRecoveryLauncher.manifest'
    if (-not (Test-Path -LiteralPath $manifest)) { throw "No launcher manifest at $manifest." }
    if (-not (Select-String -LiteralPath $manifest -Pattern 'requestedExecutionLevel level="asInvoker"' -Quiet)) {
        throw 'The launcher manifest no longer requests asInvoker, so Windows could prompt for elevation.'
    }
}

Step 'the run starts with nothing outside the profile and no earlier snapshot' {
    foreach ($folder in $outside) {
        $beforeOutside[$folder] = @(Get-ChildItem -LiteralPath $folder -Force -ErrorAction SilentlyContinue |
            Select-Object -ExpandProperty Name)
    }
    if (Test-Path -LiteralPath $snapshots) { Remove-Item -LiteralPath $snapshots -Recurse -Force }
}

Step "the app's own save script runs from the extracted folder" {
    Invoke-Native 'powershell' @('-NoProfile', '-ExecutionPolicy', 'Bypass',
        '-File', (Join-Path $root 'Save-Session.ps1'), '-Force')
}

Step "a snapshot lands in the home the installed app uses" {
    $script:saved = @(Get-ChildItem -LiteralPath $snapshots -Filter 'session-*.json*' -ErrorAction SilentlyContinue)
    if ($script:saved.Count -eq 0) { throw "No snapshot appeared in $snapshots." }
}

Step 'nothing was written outside the profile' {
    foreach ($folder in $outside) {
        $now = @(Get-ChildItem -LiteralPath $folder -Force -ErrorAction SilentlyContinue |
            Select-Object -ExpandProperty Name)
        $added = @($now | Where-Object { $beforeOutside[$folder] -notcontains $_ })
        if ($added.Count -ne 0) { throw "The portable run wrote outside the profile: $folder -> $($added -join ', ')" }
    }
}

Write-Host "Portable copy: $root"
Write-Host "Snapshot: $($script:saved[0].FullName)"

if (-not $KeepExtracted) { Remove-Item -LiteralPath $root -Recurse -Force }
