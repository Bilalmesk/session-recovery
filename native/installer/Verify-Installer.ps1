#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Setup,
    [Parameter(Mandatory)][string]$ExpectedPayload,
    [Parameter(Mandatory)][switch]$DisposableWindowsVm,
    [string]$HostedSmokeHarness
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or -not $DisposableWindowsVm) {
    throw 'Run only in a fresh disposable x64 Windows VM and explicitly pass -DisposableWindowsVm.'
}

if ($HostedSmokeHarness -and
    ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
     $env:GITHUB_REPOSITORY -ine 'Bilalmesk/session-recovery' -or $env:GITHUB_EVENT_NAME -ne 'pull_request' -or
     $env:GITHUB_HEAD_REF -cne 'bilalmesk/native-preview-ci' -or -not [Environment]::UserInteractive)) {
    throw 'The installed-preview harness requires the exact interactive hosted fixture.'
}

function Assert([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

function Run-Setup([string]$File, [string[]]$Arguments) {
    $launch = [Diagnostics.ProcessStartInfo]::new($File)
    $launch.UseShellExecute = $false
    foreach ($item in $Arguments) { $launch.ArgumentList.Add($item) }
    $process = [Diagnostics.Process]::Start($launch)
    try {
        if (-not $process.WaitForExit(180000)) {
            throw 'Setup or Uninstall timed out. Stop this disposable VM; no process was force-stopped.'
        }
        return $process.ExitCode
    }
    finally { $process.Dispose() }
}

function Test-PathAttribute([string]$Path, [IO.FileAttributes]$Attribute) {
    return ((Get-Item -LiteralPath $Path -Force).Attributes -band $Attribute) -ne 0
}

$setupExe = (Get-Item -LiteralPath $Setup).FullName
$expectedRoot = (Get-Item -LiteralPath $ExpectedPayload).FullName
Assert (Test-Path -LiteralPath $expectedRoot -PathType Container) 'Expected an isolated staging payload.'
Assert (-not (Test-PathAttribute $expectedRoot ReparsePoint)) 'The staging payload directory is not direct.'
$expected = @(Get-ChildItem -LiteralPath $expectedRoot -File -Recurse -Force)
Assert ($expected.Count -gt 0) 'The staging payload is empty.'
$local = [Environment]::GetFolderPath('LocalApplicationData')
$preview = Join-Path $local 'Bilalmesk/Session Recovery Preview'
$previewData = Join-Path $local 'Bilalmesk/Session Recovery Preview Data'
$legacy = Join-Path $local 'SessionRecovery'
$programs = [Environment]::GetFolderPath('Programs')
$shortcut = Join-Path $programs 'Session Recovery Preview.lnk'
$appReg = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{4B746EB3-A4AE-4A38-8B33-EB20C67C9543}_is1'
$exe = Join-Path $preview 'SessionRecovery.Preview.exe'
$legacyKey = 'HKCU:\Software\SessionRecovery'
foreach ($path in @($preview, $previewData, $legacy, $shortcut, $appReg, $legacyKey)) {
    Assert (-not (Test-Path -LiteralPath $path)) "Fresh-account prerequisite not met: $path"
}
Assert ($null -eq (Get-Process -Name 'SessionRecovery.Preview' -ErrorAction SilentlyContinue)) 'A preview process is already running.'

$testRoot = [IO.Directory]::CreateTempSubdirectory('sr-preview-installer-').FullName
$redirect = Join-Path $testRoot 'redirect'
$exportSentinel = Join-Path $preview 'export-untouched.srkit'
[void][IO.Directory]::CreateDirectory($redirect)
[void][IO.Directory]::CreateDirectory($legacy)
[void][IO.Directory]::CreateDirectory($previewData)
$legacySentinel = Join-Path $legacy 'keep-existing-session.json'
$dataSentinel = Join-Path $previewData 'keep-preview-settings.json'
[IO.File]::WriteAllText($legacySentinel, 'synthetic legacy sentinel')
[IO.File]::WriteAllText($dataSentinel, 'synthetic separate preview data sentinel')
$legacyHash = (Get-FileHash -LiteralPath $legacySentinel).Hash
$dataHash = (Get-FileHash -LiteralPath $dataSentinel).Hash
$argsIn = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-','/LANG=en')
$argsOut = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART')

$result = Run-Setup $setupExe ($argsIn + @("/DIR=$redirect", "/LOG=$testRoot\redirect.log"))
Assert ($result -ne 0) 'Setup did not refuse a redirected destination.'
Assert (@(Get-ChildItem -LiteralPath $redirect -Force).Count -eq 0) 'Setup wrote to the redirected destination.'
Assert (-not (Test-Path -LiteralPath $appReg)) 'Refused setup registered an install.'

# Plant an installer destination junction into a sentinel tree. Remove just
# the test-owned junction itself after the refusal, never its target.
[void][IO.Directory]::CreateDirectory((Split-Path -Parent $preview))
[void](New-Item -ItemType Junction -Path $preview -Target $legacy)
try {
    $result = Run-Setup $setupExe ($argsIn + @("/LOG=$testRoot\junction.log"))
    Assert ($result -ne 0) 'Setup did not refuse a redirected preview root.'
    Assert (@(Get-ChildItem -LiteralPath $legacy -Force).Count -eq 1) 'Setup wrote through the junction.'
}
finally {
    if (Test-PathAttribute $preview ReparsePoint) { [IO.Directory]::Delete($preview) }
}

Write-Host 'PASS: custom destination and legacy redirection were refused before writing any payload.'
$result = Run-Setup $setupExe ($argsIn + @("/LOG=$testRoot\install.log"))
Assert ($result -eq 0) "Setup failed: exit $result"
Assert (Test-Path -LiteralPath $exe -PathType Leaf) 'The preview app was not installed.'
Assert (Test-Path -LiteralPath $shortcut -PathType Leaf) 'The standalone preview shortcut is missing.'
$displayName = Get-ItemPropertyValue -LiteralPath $appReg -Name DisplayName
Assert ($displayName -ceq 'Session Recovery Preview') 'The preview must have its own exact Apps entry.'
Write-Host 'PASS: separate per-user Session Recovery Preview Apps entry and Start shortcut.'
Assert ($null -eq (Get-Process -Name 'SessionRecovery.Preview' -ErrorAction SilentlyContinue)) 'Setup unexpectedly started the preview.'

# Verify the actual installed payload and installer-owned additions before
# constructing the retained export. Paths come only from the staged manifest.
$owned = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($file in $expected) {
    $relative = [IO.Path]::GetRelativePath($expectedRoot, $file.FullName)
    Assert (-not $relative.StartsWith('..') -and -not [IO.Path]::IsPathRooted($relative)) 'Invalid staged payload path.'
    Assert ($owned.Add($relative)) 'Duplicate staged payload path.'
    Assert (-not (Test-PathAttribute $file.FullName ReparsePoint)) 'Staged payload must not contain file links.'
    $copy = Join-Path $preview $relative
    Assert (Test-Path -LiteralPath $copy -PathType Leaf) 'Setup omitted a staged file.'
    Assert (-not (Test-PathAttribute $copy ReparsePoint)) 'Setup wrote a file link.'
    Assert ((Get-FileHash -LiteralPath $copy).Hash -eq (Get-FileHash -LiteralPath $file.FullName).Hash) 'Setup changed staged payload bytes.'
}
foreach ($file in Get-ChildItem -LiteralPath $preview -File -Recurse -Force) {
    $relative = [IO.Path]::GetRelativePath($preview, $file.FullName)
    Assert ($owned.Contains($relative) -or $relative -match '^unins[0-9]{3}\.(exe|dat|msg)$') 'Setup wrote an unexpected file.'
}
Write-Host 'PASS: installed preview bytes match the isolated staged payload.'
if ($HostedSmokeHarness) {
    $harness = Get-Item -LiteralPath $HostedSmokeHarness
    $isolatedRoot = Split-Path -Parent (Split-Path -Parent $expectedRoot)
    $buildRoot = Join-Path $isolatedRoot 'build'
    $buildRun = Split-Path -Parent $harness.FullName
    Assert ((Split-Path -Parent $buildRun) -ieq $buildRoot -and
        (Split-Path -Leaf $buildRun) -match '^sr-preview-gate-[a-zA-Z0-9._-]+$') 'The harness did not come from the exact fixture build root.'
    foreach ($direct in @($isolatedRoot, $buildRoot, $buildRun)) {
        Assert (-not (Test-PathAttribute $direct ReparsePoint)) 'The hosted harness ancestry is not direct.'
    }
    Assert (-not $harness.PSIsContainer -and $harness.Name -ceq 'SessionRecovery.Preview.Smoke.exe' -and
        -not (Test-PathAttribute $harness.FullName ReparsePoint)) 'Invalid hosted smoke harness.'
    & $harness.FullName --hosted-installed-preview
    Assert ($LASTEXITCODE -eq 0) 'The verified installed preview did not pass a real interactive Home and Studio launch.'
    Assert ($null -eq (Get-Process -Name 'SessionRecovery.Preview' -ErrorAction SilentlyContinue)) 'Installed sample app did not close.'
    Assert ((Get-FileHash -LiteralPath $legacySentinel).Hash -eq $legacyHash) 'Launching the preview changed legacy data.'
    Assert ((Get-FileHash -LiteralPath $dataSentinel).Hash -eq $dataHash) 'Launching the preview changed separate preview data.'
    Assert (@(Get-ChildItem -LiteralPath $legacy -Force).Count -eq 1) 'The launched preview wrote into the legacy directory.'
    Assert (@(Get-ChildItem -LiteralPath $previewData -Force).Count -eq 1) 'The launched preview wrote into the reserved data directory.'
    Assert (-not (Test-Path -LiteralPath $legacyKey)) 'The launched preview registered itself as the legacy app.'
}

[IO.File]::WriteAllText($exportSentinel, 'synthetic export left beside app binaries')
$exportHash = (Get-FileHash -LiteralPath $exportSentinel).Hash

$registered = Get-ItemPropertyValue -LiteralPath $appReg -Name UninstallString
if ($registered -notmatch '^"([^"]+)"$') { throw 'Could not verify Apps uninstaller registration.' }
$uninstaller = $Matches[1]
Assert ((Split-Path -Parent $uninstaller) -eq $preview) 'Apps entry points outside the preview folder.'
Assert ((Split-Path -Leaf $uninstaller) -match '^unins[0-9]{3}\.exe$') 'Unrecognized uninstaller registration.'

$samples = Join-Path $preview 'Samples'
$originalSamples = Join-Path $testRoot 'original-installed-samples'
Move-Item -LiteralPath $samples -Destination $originalSamples
[void](New-Item -ItemType Junction -Path $samples -Target $legacy)
try {
    $result = Run-Setup $uninstaller ($argsOut + @("/LOG=$testRoot\unins-refused.log"))
    Assert ($result -ne 0) 'Uninstall did not reject the substituted samples directory.'
    Assert (Test-Path -LiteralPath $exe -PathType Leaf) 'Refused uninstall touched the preview binaries.'
    Assert (Test-Path -LiteralPath $appReg) 'Refused uninstall removed the Apps entry.'
}
finally {
    if (Test-PathAttribute $samples ReparsePoint) { [IO.Directory]::Delete($samples) }
    Move-Item -LiteralPath $originalSamples -Destination $samples
}

$result = Run-Setup $uninstaller ($argsOut + @("/LOG=$testRoot\uninstall.log"))
Assert ($result -eq 0) "Uninstaller failed: exit $result"
Assert (-not (Test-Path -LiteralPath $exe)) 'The uninstaller left the preview app.'
Assert (-not (Test-Path -LiteralPath $shortcut)) 'The uninstaller left the shortcut.'
Assert (-not (Test-Path -LiteralPath $appReg)) 'The uninstaller left the Apps entry.'
Assert (-not (Test-Path -LiteralPath $legacyKey)) 'The preview wrote the legacy registry key.'
Assert ((Get-FileHash -LiteralPath $legacySentinel).Hash -eq $legacyHash) 'Legacy fallback data changed.'
Assert ((Get-FileHash -LiteralPath $dataSentinel).Hash -eq $dataHash) 'Separate preview data changed.'
Assert ((Get-FileHash -LiteralPath $exportSentinel).Hash -eq $exportHash) 'A file not installed by Setup was removed or changed.'
Write-Host "PASS: per-user synthetic preview installation, redirected path refusal, Apps removal and retained data. Logs: $testRoot"
