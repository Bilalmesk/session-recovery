#requires -Version 7.4
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (-not $IsWindows -or
    $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_REPOSITORY -ine 'Bilalmesk/session-recovery' -or
    $env:GITHUB_EVENT_NAME -ne 'pull_request' -or ($env:GITHUB_HEAD_REF -cne 'bilalmesk/native-preview-ci' -and -not ($env:GITHUB_HEAD_REF -ceq 'codex/native-recovery-integration' -and
        $env:GITHUB_BASE_REF -ceq 'main' -and $env:GITHUB_JOB -ceq 'integration' -and
        $env:GITHUB_REF -cmatch '^refs/pull/[1-9][0-9]*/merge$' -and
        $env:GITHUB_WORKFLOW_REF -ieq "Bilalmesk/session-recovery/.github/workflows/native-integration.yml@$env:GITHUB_REF")) -or
    [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne [Runtime.InteropServices.Architecture]::X64) {
    throw 'This automatic fixture installer gate only runs on the approved disposable GitHub-hosted x64 Windows PR runner.'
}

function Invoke-ToolProvisioning([string]$File, [string[]]$Arguments) {
    $launch = [Diagnostics.ProcessStartInfo]::new($File)
    $launch.UseShellExecute = $false
    foreach ($argument in $Arguments) { $launch.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($launch)
    try {
        if (-not $process.WaitForExit(180000)) {
            throw 'Portable tool provisioning timed out. No process was force-stopped.'
        }
        if ($process.ExitCode -ne 0) {
            throw "Portable tool provisioning failed: exit $($process.ExitCode)."
        }
    }
    finally { $process.Dispose() }
}

$toolVersion = '7.1.1'
# Fixed vendor asset from github.com/jrsoftware/issrc/releases/expanded_assets/is-7_1_1.
$toolHash = '8a5a6711c3766a6e5fb74f280ba0e3551e719ce94538d901fdbd1f8f9920b3f0'
$toolUrl = 'https://github.com/jrsoftware/issrc/releases/download/is-7_1_1/innosetup-7.1.1-x64.exe'
$isolated = [IO.Directory]::CreateTempSubdirectory('sr-hosted-fixture-').FullName
$buildRoot = Join-Path $isolated 'build'
[void][IO.Directory]::CreateDirectory($buildRoot)
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
try {
    # The child PowerShell process receives an empty disposable temp root,
    # so no stale, previously installed or manually selected binaries enter Setup.
    $env:TEMP = $buildRoot
    $env:TMP = $buildRoot
    $verifyPreview = Join-Path $PSScriptRoot '../Verify-Preview.ps1'
    $pwsh = (Get-Command pwsh -CommandType Application | Select-Object -First 1).Source
    & $pwsh -NoLogo -NoProfile -NonInteractive -File $verifyPreview -Mode WindowsBuild
}
finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
}
$builds = @(Get-ChildItem -LiteralPath $buildRoot -Filter 'sr-preview-gate-*' -Directory)
if ($builds.Count -ne 1) { throw 'Expected one verified native publish directory for Setup staging.' }
$publish = Join-Path $builds[0].FullName 'preview'
$stage = Join-Path $isolated 'stage'
$stager = Join-Path $PSScriptRoot 'stage_preview.py'
$python = (Get-Command python -CommandType Application | Select-Object -First 1).Source
& $python $stager --publish $publish --stage $stage

$download = Join-Path $isolated 'compiler-download.exe'
$tools = Join-Path $isolated 'compiler'
Invoke-WebRequest -Uri $toolUrl -OutFile $download -TimeoutSec 120
if ((Get-FileHash -Algorithm SHA256 -LiteralPath $download).Hash -ine $toolHash) {
    throw 'Pinned Inno Setup compiler download SHA-256 mismatch; nothing was executed.'
}
Write-Host "Verified official Inno Setup $toolVersion x64 download."
# The vendor's portable mode avoids Apps registration/shortcuts for tooling.
Invoke-ToolProvisioning $download @(
    '/PORTABLE=1', '/CURRENTUSER', '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', '/NOICONS', "/DIR=$tools"
)
$iscc = Join-Path $tools 'ISCC.exe'
if (-not (Test-Path -LiteralPath $iscc -PathType Leaf)) { throw 'Portable Inno compiler is missing.' }
& $iscc (Join-Path $stage 'Setup.iss')
$setup = Join-Path $stage 'artifact/Setup.exe'
if (-not (Test-Path -LiteralPath $setup -PathType Leaf)) { throw 'The compiler did not produce fixture Setup.exe.' }
$fingerprint = (Get-FileHash -Algorithm SHA256 -LiteralPath $setup).Hash
$size = (Get-Item -LiteralPath $setup).Length
$signature = (Get-AuthenticodeSignature -LiteralPath $setup).Status
Write-Host "Compiled disposable fixture Setup.exe; bytes=$size; SHA-256 $fingerprint; Authenticode=$signature. No binaries will be uploaded."

$verifyInstaller = Join-Path $PSScriptRoot 'Verify-Installer.ps1'
$smokeHarness = Join-Path $builds[0].FullName 'SessionRecovery.Preview.Smoke.exe'
& $verifyInstaller -Setup $setup -ExpectedPayload (Join-Path $stage 'payload') -DisposableWindowsVm -HostedSmokeHarness $smokeHarness

if ((Get-FileHash -Algorithm SHA256 -LiteralPath $setup).Hash -cne $fingerprint -or
    (Get-Item -LiteralPath $setup).Length -ne $size) {
    throw 'The fixture installer bytes changed during testing.'
}
Write-Host 'PASS: tested Setup.exe digest and byte length retained; no binary exported.'
