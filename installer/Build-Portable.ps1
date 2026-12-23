#requires -Version 5.1
<#
    Build-Portable.ps1
    Packs the exact payload the MSI installs into one zip, so the app can be
    tested on a machine where installing anything is forbidden by policy.

    Run it after Build-MSI.ps1 in the same job: it refuses to build from a
    launcher that is missing, so the zip always carries the binaries that were
    packaged, not a second build of them.

    Examples
      powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\Build-Portable.ps1 -Version 4.0.1
#>
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+(\.\d+)?$')]
    [string]$Version = '4.0.1'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dist = Join-Path $root 'dist'
$launcher = Join-Path $dist 'SessionRecovery.exe'

if (-not (Test-Path -LiteralPath $launcher)) {
    throw "No launcher at $launcher. Build the MSI first: the portable zip carries the same binaries."
}
$launcherVersion = (Get-Item -LiteralPath $launcher).VersionInfo.FileVersion
if ($launcherVersion -notlike "$Version*") {
    throw ("Launcher FileVersion {0} does not match the release version {1}." -f $launcherVersion, $Version)
}

# The MSI payload, file for file (installer/Package.wxs). A portable copy that
# carried anything else would not prove the packaged app.
$payload = @(
    $launcher,
    (Join-Path $root 'src\SessionRecovery.psm1'),
    (Join-Path $root 'src\Save-Session.ps1'),
    (Join-Path $root 'src\Restore-Session.ps1'),
    (Join-Path $root 'src\Tray-SessionRecovery.ps1'),
    (Join-Path $root 'src\Watch-Session.ps1'),
    (Join-Path $root 'src\Diagnostics.ps1'),
    (Join-Path $root 'src\RunHidden.vbs'),
    (Join-Path $root 'src\Studio-SessionRecovery.ps1'),
    (Join-Path $root 'src\Strings.ps1'),
    (Join-Path $root 'src\StudioTheme.ps1'),
    (Join-Path $root 'src\StudioControls.cs'),
    (Join-Path $root 'src\StudioControlsLoader.ps1'),
    (Join-Path $root 'src\Control-SessionRecovery.ps1'),
    (Join-Path $root 'assets\SessionRecovery.ico'),
    (Join-Path $root 'README.md')
)
foreach ($file in $payload) {
    if (-not (Test-Path -LiteralPath $file)) { throw "Missing payload file: $file" }
}

$stagingRoot = Join-Path $dist 'portable'
$folderName = "SessionRecovery-$Version"
$stage = Join-Path $stagingRoot $folderName
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage -Force | Out-Null
foreach ($file in $payload) { Copy-Item -LiteralPath $file -Destination $stage -Force }

$readme = @"
Session Recovery $Version (portable)
====================================

This is the same payload the installer carries, unpacked. Nothing is written
to Program Files, no service or scheduled task is registered by unpacking, and
no administrator rights are needed.

To run it:
  1. Unblock the zip before extracting if Windows marked it as downloaded:
       Unblock-File .\SessionRecovery-$Version-portable.zip
  2. Extract the whole folder somewhere you can write, for example
       %LOCALAPPDATA%\SessionRecovery-portable
  3. Start SessionRecovery.exe from that folder.

Where it keeps its data: %LOCALAPPDATA%\SessionRecovery, the same home the
installed app uses. Snapshots, settings and logs therefore survive switching
between the portable copy and an installed copy, and removing this folder does
not remove your snapshots.

What is different from the installed copy:
  - No Start menu or desktop shortcut, and no uninstall entry. Delete the
    folder to remove it.
  - The scheduled snapshot task is only registered if you ask the app to
    register it, exactly as in the installed copy.
  - Automatic updates still download the installer; they do not update this
    folder.

Session Recovery $Version
"@
Set-Content -LiteralPath (Join-Path $stage 'PORTABLE.txt') -Value $readme -Encoding UTF8

$zip = Join-Path $dist ("SessionRecovery-{0}-portable.zip" -f $Version)
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal
if (-not (Test-Path -LiteralPath $zip)) { throw "The portable zip was not created: $zip" }

$hash = Get-FileHash -LiteralPath $zip -Algorithm SHA256
("{0}  {1}" -f $hash.Hash, (Split-Path $zip -Leaf)) | Set-Content -LiteralPath "$zip.sha256" -Encoding ASCII
Write-Host ("Portable build ready: {0} ({1:N1} MB)" -f $zip, ((Get-Item -LiteralPath $zip).Length / 1MB))
