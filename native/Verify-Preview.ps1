#requires -Version 7.4
# Only for an isolated checkout or the source-only preview archive.
# WindowsDesktop starts only the synthetic preview through its UIA smoke harness.
[CmdletBinding()]
param(
    [ValidateSet('Portable', 'WindowsBuild', 'WindowsDesktop')]
    [string]$Mode = 'Portable',
    [switch]$HostedDocImages,
    [switch]$StudioBenchmark,
    [switch]$StudioCompareOnly,
    [switch]$SelectedSnapshotFile,
    [switch]$ControlledWindowsRestore,
    [switch]$OwnedWindowLayout,
    [switch]$LocalCapture,
    # Explicit disposable, standard-user Windows lab only; not called by hosted CI.
    [switch]$LocalCaptureLaunch,
    [ValidateSet(2000, 10000)]
    [int[]]$StudioRows = @(2000, 10000)
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ($HostedDocImages -and ($Mode -ne 'WindowsDesktop' -or -not $IsWindows -or
    $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:RUNNER_OS -ne 'Windows' -or [string]::IsNullOrWhiteSpace($env:RUNNER_TEMP) -or
    $env:GITHUB_REPOSITORY -ine 'Bilalmesk/session-recovery' -or $env:GITHUB_EVENT_NAME -ne 'pull_request' -or
    $env:GITHUB_HEAD_REF -cne 'bilalmesk/native-preview-ci' -or $env:SR_CAPTURE_PR_NUMBER -ne '11' -or
    $env:SR_CAPTURE_EVENT_ACTION -ne 'synchronize' -or $env:GITHUB_RUN_ATTEMPT -ne '1')) {
    throw 'Documentation images require the exact isolated hosted Windows desktop fixture.'
}
if (($StudioBenchmark -or $StudioCompareOnly) -and ($Mode -ne 'WindowsDesktop' -or $HostedDocImages)) {
    throw 'The Studio benchmark requires the isolated desktop mode without screenshot capture.'
}
if ($SelectedSnapshotFile -and ($Mode -ne 'WindowsDesktop' -or $HostedDocImages -or $StudioBenchmark -or $StudioCompareOnly)) {
    throw 'Selected-file smoke requires standalone WindowsDesktop mode without capture/benchmark.'
}
if ($OwnedWindowLayout -and ($Mode -ne 'WindowsDesktop' -or $HostedDocImages -or $StudioBenchmark -or
    $StudioCompareOnly -or $SelectedSnapshotFile -or $ControlledWindowsRestore -or
    $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_REPOSITORY -ine 'Bilalmesk/session-recovery' -or
    $env:GITHUB_EVENT_NAME -ne 'pull_request' -or $env:GITHUB_REF -cne 'refs/pull/11/merge' -or
    $env:GITHUB_RUN_ATTEMPT -cne '1' -or $env:GITHUB_HEAD_REF -cne 'bilalmesk/native-preview-ci')) {
    throw 'The preview window-layout test requires the approved disposable Windows review runner and no artifacts.'
}
if ($ControlledWindowsRestore -and ($Mode -ne 'WindowsDesktop' -or $HostedDocImages -or
    $StudioBenchmark -or $StudioCompareOnly -or $SelectedSnapshotFile -or
    $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_REPOSITORY -ine 'Bilalmesk/session-recovery' -or
    $env:GITHUB_EVENT_NAME -ne 'pull_request' -or $env:GITHUB_REF -cne 'refs/pull/11/merge' -or
    $env:GITHUB_RUN_ATTEMPT -cne '1' -or $env:GITHUB_HEAD_REF -cne 'bilalmesk/native-preview-ci')) {
    throw 'Real Windows capture/restore lab requires the approved disposable hosted draft runner and no image capture.'
}
if ($LocalCapture) {
    $mergeCapture = ($env:GITHUB_HEAD_REF -ceq 'codex/native-recovery-integration' -and
        $env:GITHUB_BASE_REF -ceq 'main' -and $env:GITHUB_JOB -ceq 'integration' -and
        $env:GITHUB_REF -cmatch '^refs/pull/[1-9][0-9]*/merge$' -and
        $env:GITHUB_WORKFLOW_REF -ieq "Bilalmesk/session-recovery/.github/workflows/native-integration.yml@$env:GITHUB_REF") -and
        $env:GITHUB_REF -ceq "refs/pull/$env:SR_NATIVE_CAPTURE_PR/merge" -and
        $env:GITHUB_SHA -ceq $env:SR_NATIVE_CAPTURE_HEAD
    if ($Mode -ne 'WindowsDesktop' -or -not $IsWindows -or $HostedDocImages -or
        $StudioBenchmark -or $StudioCompareOnly -or $SelectedSnapshotFile -or
        $OwnedWindowLayout -or $ControlledWindowsRestore) {
        throw 'Native capture proof requires WindowsDesktop without other fixtures.'
    }
    if ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
        $env:RUNNER_OS -cne 'Windows' -or [string]::IsNullOrWhiteSpace($env:RUNNER_TEMP) -or
        $env:GITHUB_REPOSITORY -ine 'Bilalmesk/session-recovery' -or
        $env:GITHUB_EVENT_NAME -cne 'pull_request' -or
        (-not $mergeCapture -and ($env:GITHUB_REF -cne 'refs/pull/15/merge' -or
        $env:GITHUB_BASE_REF -cne 'bilalmesk/native-preview-ci' -or
        $env:GITHUB_HEAD_REF -cne 'bilalmesk/native-recovery-parity' -or
        $env:SR_NATIVE_CAPTURE_PR -cne '15')) -or $env:SR_NATIVE_CAPTURE_HEAD -cnotmatch '^[0-9a-f]{40}$') {
        throw 'Native capture proof requires draft PR #15 or the exact integration merge on the disposable hosted Windows runner.'
    }
}
if ($LocalCaptureLaunch) {
    if ($Mode -ne 'WindowsDesktop' -or -not $IsWindows -or -not [Environment]::Is64BitProcess -or
        $LocalCapture -or $HostedDocImages -or $StudioBenchmark -or $StudioCompareOnly -or
        $SelectedSnapshotFile -or $OwnedWindowLayout -or $ControlledWindowsRestore) {
        throw 'Native launch proof requires 64-bit WindowsDesktop without other fixtures.'
    }
    if (-not [string]::IsNullOrEmpty($env:GITHUB_ACTIONS) -or
        -not [string]::IsNullOrEmpty($env:RUNNER_ENVIRONMENT) -or
        -not [string]::IsNullOrEmpty($env:GITHUB_REPOSITORY) -or
        -not [string]::IsNullOrEmpty($env:GITHUB_EVENT_NAME) -or
        -not [string]::IsNullOrEmpty($env:GITHUB_REF)) {
        throw 'Native launch proof is not enabled on hosted CI. Use a disposable Windows test VM.'
    }
    if ($env:SR_NATIVE_CAPTURE_LAB -cne '1' -or $env:SR_NATIVE_CAPTURE_PR -cne '15' -or
        $env:SR_NATIVE_CAPTURE_HEAD -cnotmatch '^[0-9a-f]{40}$') {
        throw 'The launch proof requires explicit lab opt-in and the exact PR #15 revision.'
    }
    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        if ([System.Security.Principal.WindowsPrincipal]::new($identity).IsInRole(
            [System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
            throw 'The native launch proof requires a non-administrator Windows user. No launch test ran.'
        }
    } finally {
        $identity.Dispose()
    }
}
if ($LocalCapture -or $LocalCaptureLaunch) {
    $sourceHead = & git -C $PSScriptRoot rev-parse HEAD
    if ($sourceHead -cne $env:SR_NATIVE_CAPTURE_HEAD) {
        throw 'Native capture proof is not running the exact approved checkout.'
    }
    $changes = @(& git -C $PSScriptRoot status --porcelain --untracked-files=all)
    if ($changes.Count -ne 0) {
        throw 'Native capture proof requires a clean checkout.'
    }
    Write-Host "Native capture proof source: $sourceHead"
}
if ($Mode -ne 'Portable' -and -not $IsWindows) {
    throw 'The WinUI gate requires Windows. No Windows test ran.'
}
if ($Mode -eq 'WindowsDesktop') {
    $session = [System.Diagnostics.Process]::GetCurrentProcess().SessionId
    $interactive = [Environment]::UserInteractive
    Write-Host "Windows desktop gate: UserInteractive=$interactive; process session=$session."
    if (-not $interactive -or $session -eq 0) {
        throw 'The UI Automation gate requires an interactive Windows session.'
    }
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
    # Use the installed desktop MSBuild host for WinUI XAML. On the .NET
    # CLI host WinUI 2.7.2 can lose diagnostic resources in XamlCompiler.exe
    # (WMC9999); do not skip XAML compilation or treat a failure as passing.
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path -LiteralPath $vswhere -PathType Leaf)) {
        throw 'Visual Studio WinUI build tools and vswhere are required for Windows preview verification.'
    }
    $msbuild = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild `
        -find 'MSBuild\Current\Bin\amd64\MSBuild.exe' | Select-Object -First 1
    if ([string]::IsNullOrWhiteSpace($msbuild) -or -not (Test-Path -LiteralPath $msbuild -PathType Leaf)) {
        throw 'The x64 Visual Studio MSBuild executable is required for the WinUI XAML build.'
    }
    & $dotnet restore SessionRecovery.Preview --locked-mode
    & $msbuild 'SessionRecovery.Preview/SessionRecovery.Preview.csproj' /nologo /m:1 /nr:false /v:minimal `
        /t:Publish /p:Configuration=Release "/p:PublishDir=$preview"
    $app = Join-Path $preview 'SessionRecovery.Preview.exe'
    $smoke = Join-Path $out 'SessionRecovery.Preview.Smoke.exe'
    foreach ($item in @($app, $smoke)) {
        if (-not (Test-Path -LiteralPath $item -PathType Leaf)) {
            throw 'Missing preview executable after build.'
        }
    }

    # Check the actual isolated payload, not just MSBuild's exit code.
    $standaloneFiles = @(
        'SessionRecovery.Preview.dll', 'SessionRecovery.Preview.deps.json', 'SessionRecovery.Preview.runtimeconfig.json',
        'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'Microsoft.UI.Xaml.dll'
    )
    foreach ($name in $standaloneFiles) {
        $item = Get-Item -LiteralPath (Join-Path $preview $name) -ErrorAction SilentlyContinue
        if ($null -eq $item -or $item.PSIsContainer -or $item.Length -eq 0) {
            throw "Standalone WinUI preview is missing required payload file: $name"
        }
    }

    $resourceIndex = @(Get-ChildItem -LiteralPath $preview -File | Where-Object {
        $_.Name -in @('resources.pri', 'SessionRecovery.Preview.pri') -and $_.Length -gt 0
    })
    if ($resourceIndex.Count -eq 0) { throw 'Missing the WinUI preview app resource index.' }
    if (Get-ChildItem -LiteralPath $preview -Recurse -File | Where-Object {
        $_.Extension -in @('.msi', '.msix', '.msixbundle', '.appx', '.appxbundle')
    } | Select-Object -First 1) { throw 'Expected an unpackaged preview, not an installer payload.' }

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

    Write-Host 'PASS: standalone WinUI publish payload and four exact synthetic fixtures.'
    if ($Mode -eq 'WindowsBuild') {
        Write-Host 'PASS: Windows build only. Interactive UI Automation was not run.'
        return
    }
    if ($StudioBenchmark -or $StudioCompareOnly) {
        $benchMode = if ($StudioCompareOnly) { '--studio-common-bench' } else { '--studio-bench' }
        foreach ($rowCount in ($StudioRows | Select-Object -Unique)) {
            & $smoke $benchMode "$rowCount"
        }
        Write-Host 'PASS: Studio benchmark completed for the requested synthetic histories.'
    }
    if ($HostedDocImages) {
        $images = Join-Path $env:RUNNER_TEMP 'sr-native-doc-images'
        $null = New-Item -Path $images -ItemType Directory -ErrorAction Stop
        & $smoke --doc-images $images
        $expected = @('home.png', 'restore-review.png', 'timeline.png')
        $actual = @(Get-ChildItem -LiteralPath $images -Force | Sort-Object Name | ForEach-Object Name)
        if (Compare-Object -ReferenceObject $expected -DifferenceObject $actual) {
            throw 'Unexpected synthetic documentation image outputs.'
        }
        $head = & git rev-parse HEAD
        if ($head -cnotmatch '^[0-9a-f]{40}$') { throw 'Missing exact native preview source revision.' }
        Set-Content -LiteralPath (Join-Path $images 'source-revision.txt') -Value $head -Encoding ascii
    } else {
        & $smoke
    }
    if ($SelectedSnapshotFile) {
        & $smoke --selected-file-fixture
    }
    if ($OwnedWindowLayout) {
        & $smoke --owned-layout-fixture
    }
    if ($LocalCapture) {
        & $smoke --local-capture-fixture
    }
    if ($LocalCaptureLaunch) {
        & $smoke --local-capture-launch-fixture
    }
    if ($ControlledWindowsRestore) {
        $fixture = Join-Path $PSScriptRoot 'SessionRecovery.Contracts/bin/Release/net10.0/SessionRecovery.Contracts.exe'
        & $fixture --windows-restore-lab
    }
    Write-Host 'PASS: Windows preview UI Automation. No installed app or user session restore was exercised.'
}
finally {
    Pop-Location
}
