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
     ($env:GITHUB_HEAD_REF -cne 'bilalmesk/native-preview-ci' -and -not ($env:GITHUB_HEAD_REF -ceq 'codex/native-recovery-integration' -and
        $env:GITHUB_BASE_REF -ceq 'main' -and $env:GITHUB_JOB -ceq 'integration' -and
        $env:GITHUB_REF -cmatch '^refs/pull/[1-9][0-9]*/merge$' -and
        $env:GITHUB_WORKFLOW_REF -ieq "Bilalmesk/session-recovery/.github/workflows/native-integration.yml@$env:GITHUB_REF")) -or -not [Environment]::UserInteractive)) {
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

function Wait-PreviewUninstall([string]$Uninstaller) {
    # Inno Setup's second uninstall phase tells the first process to exit,
    # then waits briefly before deleting that executable. Returning from the
    # original process is not proof that its install directory is empty.
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $waited = $false
    while ($true) {
        try {
            $root = Get-Item -LiteralPath $preview -Force -ErrorAction Stop
            if (-not $root.PSIsContainer -or ($root.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw 'Preview root is not a direct directory after removal.'
            }
            $remaining = @(Get-ChildItem -LiteralPath $preview -Force -ErrorAction Stop)
        }
        catch [System.Management.Automation.ItemNotFoundException] {
            # The second phase can remove the now-empty directory while testing.
            if (Test-Path -LiteralPath $preview) { throw }
            break
        }
        if ($remaining.Count -eq 0) { break }
        if ($remaining.Count -ne 1 -or $remaining[0].PSIsContainer -or
            $remaining[0].FullName -ine $Uninstaller -or
            ($remaining[0].Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Unexpected content remained after uninstall; no files were removed by the test.'
        }
        Assert ($timer.Elapsed.TotalSeconds -lt 15) 'The original uninstaller executable did not disappear after normal cleanup.'
        $waited = $true
        Start-Sleep -Milliseconds 150
    }
    if ($waited) { Write-Host 'Observed normal delayed removal of the original uninstaller executable.' }
}

function Read-SetupFailure([string]$Log) {
    # Never print paths, process command lines, or arbitrary log contents.
    if (-not (Test-Path -LiteralPath $Log -PathType Leaf)) { return 'no Setup log' }
    try {
        $failure = Get-Content -LiteralPath $Log -Tail 80 -ErrorAction Stop |
            Where-Object { $_ -cmatch '^\d{4}-\d{2}-\d{2} .* PrepareToInstall failed:' } | Select-Object -Last 1
    }
    catch { return 'Setup log could not be read' }
    if (-not $failure) { return 'Setup log has no PrepareToInstall failure marker' }
    if ($failure.Contains('The preview folder already contains files.') -or
        $failure.Contains('يحتوي مجلد المعاينة على ملفات.')) { return 'PrepareToInstall: destination is not empty' }
    if ($failure.Contains('Setup or removal cannot continue because the preview folder was changed or includes a link.') -or
        $failure.Contains('يتعذر متابعة التثبيت أو الإزالة لأن مجلد المعاينة تغيّر أو يحتوي على رابط.')) {
        return 'PrepareToInstall: destination is not direct'
    }
    return 'Setup log reports another PrepareToInstall failure'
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
# Count starts, including processes that exit before inspecting the desktop.
# Keep the same observer across the silent negative and interactive positives.
$observer = "sr-finish-$([guid]::NewGuid())"
function Get-PreviewStarts {
    @(Get-Event -SourceIdentifier $observer -ErrorAction SilentlyContinue |
        ForEach-Object { $_.SourceEventArgs.NewEvent.ProcessID })
}
if ($HostedSmokeHarness) {
    Register-CimIndicationEvent -Query "SELECT * FROM Win32_ProcessStartTrace WHERE ProcessName='SessionRecovery.Preview.exe'" -SourceIdentifier $observer | Out-Null
}
try {
$result = Run-Setup $setupExe ($argsIn + @("/LOG=$testRoot\install.log"))
if ($HostedSmokeHarness) {
    Start-Sleep -Seconds 3
    Assert (@(Get-PreviewStarts).Count -eq 0) 'Silent Setup started a preview process.'
}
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

if ($HostedSmokeHarness) {
    # The retained export was proved above. Move only this exact test-owned
    # sentinel, so subsequent Setup runs start with an empty destination.
    $kept = Join-Path $testRoot 'retained-export.srkit'
    [IO.File]::Move($exportSentinel, $kept)
    # The earlier installed smoke intentionally opened the preview once per
    # language. Fail closed if the trace missed those positive controls.
    $prior = 2
    Assert (@(Get-PreviewStarts).Count -eq $prior) 'The process observer did not see exactly two smoke launches.'
    foreach ($language in @('en', 'ar')) {
        foreach ($choice in @('unchecked', 'checked')) {
            $case = "$language-$choice"
            Wait-PreviewUninstall $uninstaller
            Assert (-not (Test-Path -LiteralPath $appReg)) 'Apps entry persisted between Finish cases.'
            Assert ($null -eq (Get-Process -Name SessionRecovery.Preview -ErrorAction SilentlyContinue)) 'Preview still running.'
            Assert (@(Get-PreviewStarts).Count -eq $prior) 'Unexpected start between Finish cases.'
            $start = [Diagnostics.ProcessStartInfo]::new($setupExe)
            $start.UseShellExecute = $false
            $caseLog = Join-Path $testRoot "$case.log"
            foreach ($arg in @('/SP-', '/NORESTART', "/LANG=$language", "/LOG=$caseLog")) {
                $start.ArgumentList.Add($arg)
            }
            $loader = [Diagnostics.Process]::Start($start)
            try {
                $timer = [Diagnostics.Stopwatch]::StartNew()
                do {
                    Assert (-not $loader.HasExited) 'Setup loader exited before showing the wizard.'
                    $children = @(Get-CimInstance -ClassName Win32_Process -Filter "ParentProcessId=$($loader.Id) AND Name='Setup.tmp'")
                    if ($children.Count -gt 0) { break }
                    Start-Sleep -Milliseconds 150
                } while ($timer.Elapsed.TotalSeconds -lt 30)
                Assert ($children.Count -eq 1 -and $children[0].SessionId -eq $loader.SessionId) 'Missing unique direct Setup.tmp wizard child.'
                & $harness.FullName --hosted-wizard $children[0].ProcessId $language $choice
                Assert ($LASTEXITCODE -eq 0) 'Hosted Finish wizard failed.'
                Assert ($loader.WaitForExit(30000) -and $loader.ExitCode -eq 0) 'Setup loader failed to exit cleanly.'
            }
            catch {
                Write-Host "Wizard failed ($case): $(Read-SetupFailure $caseLog)."
                throw
            }
            finally { $loader.Dispose() }
            Start-Sleep -Seconds 5
            $starts = @(Get-PreviewStarts)
            $wanted = $prior + [int]($choice -eq 'checked')
            Assert ($starts.Count -eq $wanted) "Unexpected preview start count for $case."
            if ($choice -eq 'checked') {
                & $harness.FullName --hosted-launched-home $starts[-1]
                Assert ($LASTEXITCODE -eq 0) 'Finish did not open exactly the installed preview Home.'
            }
            Assert ($null -eq (Get-Process -Name SessionRecovery.Preview -ErrorAction SilentlyContinue)) 'Preview did not exit.'
            Assert ((Get-FileHash -LiteralPath $exe).Hash -eq (Get-FileHash -LiteralPath (Join-Path $expectedRoot 'SessionRecovery.Preview.exe')).Hash) 'Wrong installed preview image.'
            Assert ((Get-ItemPropertyValue -LiteralPath $appReg -Name UninstallString) -eq $registered) 'Uninstaller registration changed.'
            Assert (-not (Test-PathAttribute $uninstaller ReparsePoint)) 'Unexpected uninstaller link.'
            $result = Run-Setup $uninstaller ($argsOut + @("/LOG=$testRoot\remove-$case.log"))
            Assert ($result -eq 0 -and -not (Test-Path -LiteralPath $exe) -and -not (Test-Path -LiteralPath $shortcut) -and
                -not (Test-Path -LiteralPath $appReg)) 'Finish fixture uninstall failed.'
            Wait-PreviewUninstall $uninstaller
            Assert (@(Get-PreviewStarts).Count -eq $wanted) 'An extra launch was observed during cleanup.'
            Assert ((Get-FileHash -LiteralPath $legacySentinel).Hash -eq $legacyHash -and
                (Get-FileHash -LiteralPath $dataSentinel).Hash -eq $dataHash -and
                (Get-FileHash -LiteralPath $kept).Hash -eq $exportHash -and
                @(Get-ChildItem -LiteralPath $legacy -Force).Count -eq 1 -and
                @(Get-ChildItem -LiteralPath $previewData -Force).Count -eq 1 -and
                -not (Test-Path -LiteralPath $legacyKey)) 'Fixture data changed during interactive testing.'
            Write-Host "PASS: localized Finish $case; observed $($wanted - $prior) preview start(s), successful removal and retained data."
            $prior = $wanted
        }
    }
}
}
finally {
    if ($HostedSmokeHarness) {
        Unregister-Event -SourceIdentifier $observer
        Remove-Event -SourceIdentifier $observer -ErrorAction SilentlyContinue
    }
}
