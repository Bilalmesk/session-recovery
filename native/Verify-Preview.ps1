#requires -Version 7.4
# Only for an isolated checkout or the source-only preview archive.
# WindowsDesktop starts only the synthetic preview through its UIA smoke harness.
[CmdletBinding()]
param(
    [ValidateSet('Portable', 'WindowsBuild', 'WindowsDesktop')]
    [string]$Mode = 'Portable'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ($Mode -ne 'Portable' -and -not $IsWindows) {
    throw 'The WinUI gate requires Windows. No Windows test ran.'
}
if ($Mode -eq 'WindowsDesktop' -and (-not [Environment]::UserInteractive -or
        [System.Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0)) {
    throw 'The UI Automation gate requires an interactive Windows session.'
}
$dotnet = (Get-Command 'dotnet' -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
Push-Location -LiteralPath $PSScriptRoot
try {
    & $dotnet --version
    foreach ($project in @('SessionRecovery.Contracts', 'SessionRecovery.Presentation.Tests')) {
        & $dotnet restore $project --locked-mode
        & $dotnet build $project --no-restore --disable-build-servers -m:1 -c Release
        & $dotnet (Join-Path $PSScriptRoot "$project/bin/Release/net10.0/$project.dll")
    }

    if ($Mode -eq 'Portable') {
        Write-Host 'PASS: portable checks only. WinUI build and UI Automation were not run.'
        return
    }

    $out = [System.IO.Directory]::CreateTempSubdirectory('sr-preview-gate-').FullName
    Write-Host "Isolated preview output: $out"
    $preview = Join-Path $out 'preview'
    & $dotnet restore SessionRecovery.Preview.Smoke --locked-mode
    & $dotnet publish SessionRecovery.Preview.Smoke --no-restore -m:1 -c Release -o $out
    & $dotnet restore SessionRecovery.Preview --locked-mode
    & $dotnet publish SessionRecovery.Preview --no-restore -m:1 -c Release -o $preview
    $app = Join-Path $preview 'SessionRecovery.Preview.exe'
    $smoke = Join-Path $out 'SessionRecovery.Preview.Smoke.exe'
    foreach ($item in @($app, $smoke)) {
        if (-not (Test-Path -LiteralPath $item -PathType Leaf)) {
            throw 'Missing preview executable after build.'
        }
    }

    $samples = @(Get-ChildItem -LiteralPath 'SessionRecovery.Presentation/Samples' -File)
    $dest = Join-Path $preview 'Samples'
    if ($samples.Count -ne 4 -or @(Get-ChildItem -LiteralPath $dest -File).Count -ne 4) {
        throw 'Expected four bundled synthetic samples.'
    }
    foreach ($sample in $samples) {
        $copy = Join-Path $dest $sample.Name
        if ((Get-FileHash -LiteralPath $copy).Hash -ne (Get-FileHash -LiteralPath $sample.FullName).Hash) {
            throw 'Published sample mismatch.'
        }
    }

    if ($Mode -eq 'WindowsBuild') {
        Write-Host 'PASS: Windows build only. Interactive UI Automation was not run.'
        return
    }
    & $smoke
    Write-Host 'PASS: Windows preview UI Automation. No installed app or restore was exercised.'
}
finally {
    Pop-Location
}
