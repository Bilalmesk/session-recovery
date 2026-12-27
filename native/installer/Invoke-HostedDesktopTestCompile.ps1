#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ExpectedRevision,
    [Parameter(Mandatory)][string]$ExpectedTree
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

function Assert-SourceScope([string]$Repository, [string]$Revision, [string]$Tree, [switch]$Fresh) {
    if ((& git -C $Repository rev-parse HEAD) -cne $Revision -or
        (& git -C $Repository rev-parse 'HEAD^{tree}') -cne $Tree) {
        throw 'Desktop Test source does not match the exact reviewed commit and tree.'
    }
    if (@(& git -C $Repository status --porcelain=v1 --untracked-files=all).Count -ne 0) {
        throw 'Desktop Test source has tracked or untracked changes.'
    }
    if ($Fresh -and @(& git -C $Repository status --porcelain=v1 --ignored=matching --untracked-files=all).Count -ne 0) {
        throw 'Desktop Test source contains preexisting output or ignored files. Use a clean checkout.'
    }
}

function Get-Sha256([string]$File) {
    return (Get-FileHash -Algorithm SHA256 -LiteralPath $File).Hash.ToLowerInvariant()
}

function Get-DesktopTestAssemblyStamp([string]$File, [string]$Revision) {
    # Read assembly identity and the emitted SDK version resource without
    # loading or running the application or any of its dependencies.
    $identity = [Reflection.AssemblyName]::GetAssemblyName($File)
    $stamp = [Diagnostics.FileVersionInfo]::GetVersionInfo($File).ProductVersion
    $shape = [Regex]::Match([string]$stamp,
        '\A(?<version>(?:0|[1-9][0-9]{0,3})(?:\.(?:0|[1-9][0-9]{0,3})){2,3})\+(?<revision>[0-9a-f]{40})\z')
    if ($identity.Name -cne 'SessionRecovery.DesktopTest' -or
        -not $shape.Success -or $shape.Groups['revision'].Value -cne $Revision) {
        throw 'Published Desktop Test assembly does not carry the reviewed build revision.'
    }
    $version = $identity.Version
    if ($null -eq $version -or
        ($shape.Groups['version'].Value -cne $version.ToString(4) -and
         ($version.Revision -ne 0 -or $shape.Groups['version'].Value -cne $version.ToString(3)))) {
        throw 'Published Desktop Test assembly version and SDK version resource disagree.'
    }
    return $version.ToString(4)
}

function Get-RequiredStudio18Version([string]$ReportedVersion) {
    if ($ReportedVersion -cnotmatch '\A[0-9]{1,2}(?:\.[0-9]{1,7}){1,3}\z') {
        throw 'The selected Visual Studio or MSBuild did not report a valid numeric product version.'
    }
    $parsed = [Version]::Parse($ReportedVersion)
    if ($parsed.Major -ne 18) {
        throw 'Desktop Test net10.0 requires the reviewed Visual Studio and MSBuild 18.x pairing.'
    }
    return $parsed
}

function Invoke-PinnedToolExtraction([string]$File, [string]$Destination) {
    # This is only the already hashed vendor compiler archive, never the
    # Desktop Test Setup. Portable extraction has no Apps registration.
    $launch = [Diagnostics.ProcessStartInfo]::new($File)
    $launch.UseShellExecute = $false
    foreach ($option in @('/PORTABLE=1', '/CURRENTUSER', '/VERYSILENT', '/SUPPRESSMSGBOXES',
                         '/NORESTART', '/SP-', '/NOICONS', "/DIR=$Destination")) {
        $launch.ArgumentList.Add($option)
    }
    $process = [Diagnostics.Process]::Start($launch)
    try {
        if (-not $process.WaitForExit(180000)) {
            throw 'Portable Inno compiler extraction timed out. No process was force-stopped.'
        }
        if ($process.ExitCode -ne 0) {
            throw "Portable Inno compiler extraction failed: exit $($process.ExitCode)."
        }
    }
    finally { $process.Dispose() }
}

# Keep the manual main proof separate from read-only branch and PR builds.
$integrationBuild = $env:GITHUB_JOB -ceq 'integration' -and
    $env:GITHUB_WORKFLOW_REF -ieq "Bilalmesk/session-recovery/.github/workflows/native-integration.yml@$env:GITHUB_REF" -and
    (($env:GITHUB_EVENT_NAME -ceq 'push' -and $env:GITHUB_REF -ceq 'refs/heads/codex/native-recovery-integration') -or
     ($env:GITHUB_EVENT_NAME -ceq 'pull_request' -and $env:GITHUB_REF -cmatch '^refs/pull/[1-9][0-9]*/merge$' -and
      $env:GITHUB_HEAD_REF -ceq 'codex/native-recovery-integration' -and $env:GITHUB_BASE_REF -ceq 'main'))

$labBuild = $env:GITHUB_JOB -ceq 'desktop-lab' -and $env:GITHUB_EVENT_NAME -ceq 'pull_request' -and
    ($env:GITHUB_HEAD_REF -cin @('codex/native-desktop-checks','codex/desktop-checkpoints','codex/desktop-privacy','codex/desktop-observation','codex/native-protection','dot/session-recovery-layout-evidence','dot/session-recovery-thumbnail-evidence') -or
     ($env:GITHUB_HEAD_REF -ceq 'dot/verified-prelogon-recovery-offer' -and $env:GITHUB_REF -ceq 'refs/pull/70/merge') -or
     ($env:GITHUB_HEAD_REF -ceq 'dot/preview-preference-departure' -and $env:GITHUB_REF -ceq 'refs/pull/68/merge') -or
     ($env:GITHUB_HEAD_REF -ceq 'dot/verified-capture-storage-evidence' -and $env:GITHUB_REF -ceq 'refs/pull/67/merge') -or
     ($env:GITHUB_HEAD_REF -ceq 'dot/undo-receipt-binding' -and $env:GITHUB_REF -ceq 'refs/pull/66/merge') -or
     ($env:GITHUB_HEAD_REF -ceq 'dot/no-launch-drill-policy' -and $env:GITHUB_REF -ceq 'refs/pull/59/merge')) -and
    $env:GITHUB_BASE_REF -ceq 'main' -and
    $env:GITHUB_REF -cmatch '^refs/pull/[1-9][0-9]*/merge$' -and
    $env:GITHUB_WORKFLOW_REF -ieq "Bilalmesk/session-recovery/.github/workflows/desktop-lab.yml@$env:GITHUB_REF"

if (-not $IsWindows -or -not [Environment]::Is64BitProcess -or
    [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne [Runtime.InteropServices.Architecture]::X64 -or
    $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:RUNNER_OS -cne 'Windows' -or $env:GITHUB_REPOSITORY -ine 'Bilalmesk/session-recovery' -or
    (-not $integrationBuild -and -not $labBuild -and ($env:GITHUB_EVENT_NAME -cne 'workflow_dispatch' -or $env:GITHUB_REF -cne 'refs/heads/main' -or
    $env:GITHUB_JOB -cne 'compile-desktop-test' -or
    $env:GITHUB_WORKFLOW_REF -ine 'Bilalmesk/session-recovery/.github/workflows/native-desktop-test-compile.yml@refs/heads/main'))) {
    throw 'This compile-only check requires the approved Session Recovery GitHub-hosted x64 Windows workflow.'
}
if ($ExpectedRevision -cnotmatch '^[0-9a-f]{40}$' -or $ExpectedTree -cnotmatch '^[0-9a-f]{40}$' -or
    $env:GITHUB_SHA -cne $ExpectedRevision) {
    throw 'The build must name the full reviewed event commit and exact tree.'
}

$runnerImageOs = [string]$env:ImageOS
$runnerImageVersion = [string]$env:ImageVersion
if ($runnerImageOs -cnotmatch '\A[a-zA-Z0-9][a-zA-Z0-9._-]{0,31}\z' -or
    $runnerImageVersion -cnotmatch '\A[0-9]{8}\.[0-9]{1,7}(?:\.[0-9]{1,7})?\z' -or
    $env:GITHUB_RUN_ID -cnotmatch '\A[1-9][0-9]{0,19}\z' -or
    $env:GITHUB_RUN_ATTEMPT -cnotmatch '\A[1-9][0-9]{0,5}\z') {
    throw 'The approved hosted build must identify the exact runner image and workflow run.'
}

$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$workspace = [IO.Path]::GetFullPath($env:GITHUB_WORKSPACE)
if ($repository -ine $workspace) { throw 'The checked-in script is not under the event checkout root.' }
Assert-SourceScope $repository $ExpectedRevision $ExpectedTree -Fresh

$expectedSdk = '10.0.405'
$expectedPython = '3.13.11'
$sdkRoot = [IO.Path]::GetFullPath((Join-Path $env:RUNNER_TEMP 'sr-desktop-dotnet'))
$dotnet = Join-Path $sdkRoot 'dotnet.exe'
$sdkDirectory = Join-Path $sdkRoot "sdk/$expectedSdk/Sdks"
if (-not (Test-Path -LiteralPath $dotnet -PathType Leaf) -or
    -not (Test-Path -LiteralPath $sdkDirectory -PathType Container)) {
    throw 'The isolated .NET SDK was not installed by the pinned Windows build action.'
}
$env:DOTNET_ROOT = $sdkRoot
$env:DOTNET_ROOT_X64 = $sdkRoot
$env:DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR = $sdkRoot
$env:DOTNET_MSBUILD_SDK_RESOLVER_SDKS_DIR = $sdkDirectory
$env:DOTNET_MSBUILD_SDK_RESOLVER_SDKS_VER = $expectedSdk
$python = (Get-Command python -CommandType Application | Select-Object -First 1).Source
if ((& $dotnet --version) -cne $expectedSdk -or
    (& $python -c 'import sys; print(".".join(map(str, sys.version_info[:3])))') -cne $expectedPython) {
    throw 'The selected .NET SDK or Python does not match the pinned toolchain.'
}
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere -PathType Leaf)) {
    throw 'Visual Studio x64 MSBuild for the WinUI XAML compiler is missing.'
}
# Query the actual installed instance, not a label-to-version assumption.
# Use a bounded major range because this gate has reviewed only the 18.x matrix.
$instancesJson = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild `
    -version '[18.0,19.0)' -format json
$instances = @(($instancesJson -join "`n") | ConvertFrom-Json)
if ($instances.Count -ne 1) {
    throw 'No unambiguous Visual Studio 18.x MSBuild installation was found; do not fall back to an older host.'
}
$instance = $instances[0]
$studioVersion = Get-RequiredStudio18Version ([string]$instance.installationVersion)
$installation = [string]$instance.installationPath
if ($instance.isComplete -ne $true -or -not [IO.Path]::IsPathFullyQualified($installation)) {
    throw 'The selected Visual Studio installation is incomplete or does not report an absolute installation path.'
}
$msbuild = Join-Path $installation 'MSBuild\Current\Bin\amd64\MSBuild.exe'
if (-not (Test-Path -LiteralPath $msbuild -PathType Leaf)) {
    throw 'The selected Visual Studio instance has no x64 MSBuild executable.'
}
$msbuildVersionLines = @(& $msbuild /nologo /version | ForEach-Object { $_.Trim() } | Where-Object { $_ })
if ($msbuildVersionLines.Count -ne 1) { throw 'The exact x64 MSBuild executable did not report one version.' }
$msbuildVersion = Get-RequiredStudio18Version $msbuildVersionLines[0]

$runnerTemp = Get-Item -LiteralPath $env:RUNNER_TEMP
if (-not $runnerTemp.PSIsContainer -or ($runnerTemp.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
    throw 'The hosted temporary root is not a direct directory.'
}
$isolated = Join-Path $runnerTemp.FullName ('sr-desktop-compile-' + [Guid]::NewGuid().ToString('N'))
# CreateDirectory is idempotent; forbid prior directories instead of reusing
# an output. The hosted scratch tree must remain private to this job.
if (Test-Path -LiteralPath $isolated) { throw 'Unexpected existing compiler scratch.' }
[void][IO.Directory]::CreateDirectory($isolated)
$publish = Join-Path $isolated 'publish'
$project = Join-Path $repository 'native/SessionRecovery.Preview/SessionRecovery.Preview.csproj'
$msbuildSdk = & $msbuild $project /nologo /getProperty:NETCoreSdkVersion /p:SessionRecoveryDesktopTest=true
if ($msbuildSdk -isnot [string] -or $msbuildSdk -cne $expectedSdk) {
    throw 'The admitted x64 Visual Studio MSBuild host did not resolve the exact SDK.'
}
Write-Host "Admitted hosted image $runnerImageOs $runnerImageVersion; Visual Studio $studioVersion; x64 MSBuild $msbuildVersion; .NET SDK $msbuildSdk."
& $dotnet restore $project --locked-mode -p:SessionRecoveryDesktopTest=true
& $msbuild $project /nologo /m:1 /nr:false /v:minimal `
    /t:Publish /p:Configuration=Release /p:SessionRecoveryDesktopTest=true `
    /p:ContinuousIntegrationBuild=true /p:Deterministic=true /p:IncludeSourceRevisionInInformationalVersion=true `
    "/p:SourceRevisionId=$ExpectedRevision" "/p:PublishDir=$publish"
Assert-SourceScope $repository $ExpectedRevision $ExpectedTree

$desktopAssembly = Join-Path $publish 'SessionRecovery.DesktopTest.dll'
$assemblyVersion = Get-DesktopTestAssemblyStamp $desktopAssembly $ExpectedRevision
$manifest = Join-Path $isolated 'payload-inventory.json'
$stage = Join-Path $isolated 'stage'
$stager = Join-Path $PSScriptRoot 'stage_desktop_test.py'
# PowerShell 7.4+ preserves native stdout bytes when redirecting to the file.
& $python $stager inventory --publish $publish --revision $ExpectedRevision > $manifest
$inventorySha = Get-Sha256 $manifest
& $python $stager stage --publish $publish --revision $ExpectedRevision --inventory $manifest `
    --inventory-sha256 $inventorySha --stage $stage

$toolVersion = '7.1.1'
# Exact public official binary also used by the separate Preview fixture.
$toolSha = '8a5a6711c3766a6e5fb74f280ba0e3551e719ce94538d901fdbd1f8f9920b3f0'
$toolUrl = 'https://github.com/jrsoftware/issrc/releases/download/is-7_1_1/innosetup-7.1.1-x64.exe'
$download = Join-Path $isolated 'inno-compiler-download.exe'
$tools = Join-Path $isolated 'compiler'
Invoke-WebRequest -Uri $toolUrl -OutFile $download -TimeoutSec 120
# Verify pinned Inno compiler archive before executing anything from it.
if ((Get-Sha256 $download) -cne $toolSha) {
    throw 'Official Inno Setup compiler archive did not match the pinned hash; it was not opened.'
}
Invoke-PinnedToolExtraction $download $tools

$iscc = Join-Path $tools 'ISCC.exe'
if (-not (Test-Path -LiteralPath $iscc -PathType Leaf)) { throw 'Pinned portable ISCC is missing.' }
$setupSource = Join-Path $stage 'DesktopTestSetup.iss'
$setup = Join-Path $stage 'artifact/SessionRecovery-DesktopTest-Setup.exe'
$stagedPayload = Join-Path $stage 'payload'
$controlFile = Join-Path $stagedPayload 'SessionRecovery.DesktopTest.runtimeconfig.json'
$controlDigest = Get-Sha256 $controlFile
if ((Get-Item -LiteralPath $controlFile).Length -gt 1048576) { throw 'Compiler control exceeds its size budget.' }
$originalBytes = [IO.File]::ReadAllBytes($controlFile)
try {
    [IO.File]::AppendAllText($controlFile, "`nSynthetic compiler rejection control`n")
    $oldNativePreference = $PSNativeCommandUseErrorActionPreference
    try {
        $PSNativeCommandUseErrorActionPreference = $false
        $negativeOutput = (& $iscc /Qp $setupSource 2>&1 | Out-String)
        $negativeExit = $LASTEXITCODE
    }
    finally { $PSNativeCommandUseErrorActionPreference = $oldNativePreference }
    if ($negativeExit -ne 2 -or (Test-Path -LiteralPath $setup) -or
        -not $negativeOutput.Contains('Pinned Desktop Test payload changed: SessionRecovery.DesktopTest.runtimeconfig.json')) {
        throw 'The altered staged file did not produce the expected compiler rejection.'
    }
}
finally { [IO.File]::WriteAllBytes($controlFile, $originalBytes) }

if ((Get-Sha256 $controlFile) -cne $controlDigest) { throw 'Could not restore exact compiler-control bytes.' }
$stagedInventory = Join-Path $isolated 'revalidated-stage.json'
& $python $stager inventory --publish $stagedPayload --revision $ExpectedRevision > $stagedInventory
if ((Get-Sha256 $stagedInventory) -cne $inventorySha) { throw 'Revalidated stage does not match the pinned inventory.' }
& $iscc /Qp $setupSource
if (-not (Test-Path -LiteralPath $setup -PathType Leaf)) { throw 'The compiler did not produce the expected Desktop Test Setup.' }
$compiled = Get-Item -LiteralPath $setup -Force
if ($compiled.Length -le 0 -or ($compiled.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
    throw 'The compiler output is empty or linked.'
}
Assert-SourceScope $repository $ExpectedRevision $ExpectedTree

$receipt = [ordered]@{
    ProofKind = "compile-only-v1"
    Revision = $ExpectedRevision
    Tree = $ExpectedTree
    OutputAssemblyVersion = $assemblyVersion
    GitHubRunId = $env:GITHUB_RUN_ID
    GitHubRunAttempt = $env:GITHUB_RUN_ATTEMPT
    GitHubJob = $env:GITHUB_JOB
    RunnerImageOS = $runnerImageOs
    RunnerImageVersion = $runnerImageVersion
    WindowsHostedBuild = [Environment]::OSVersion.Version.Build
    VisualStudioInstanceVersion = $studioVersion.ToString()
    VisualStudioMsbuildVersion = $msbuildVersion.ToString()
    DotnetSdk = $expectedSdk
    ResolvedDotnetSdk = $msbuildSdk
    Python = $expectedPython
    VisualStudioMsbuildSha256 = Get-Sha256 $msbuild
    InnoVersion = $toolVersion
    InnoArchiveSha256 = $toolSha
    InnoCompilerSha256 = Get-Sha256 $iscc
    PayloadInventorySha256 = $inventorySha
    SetupSha256 = Get-Sha256 $setup
    SetupBytes = $compiled.Length
    CompilerChangedInputRefusal = 'passed'
    Cancellation = 'not-run'
    InstalledBytes = 'not-run'
    FinishedUnchecked = 'not-run'
    FinishedChecked = 'not-run'
    QuietInstall = 'not-run'
    Uninstall = 'not-run'
    OwnerRestore = 'not-run'
}
$receiptJson = $receipt | ConvertTo-Json -Compress
[IO.File]::WriteAllText((Join-Path $isolated 'compile-proof.json'), $receiptJson + "`n")
Write-Host "SR_DESKTOP_TEST_COMPILE_RECEIPT=$receiptJson"
Write-Host 'Compile-only proof. Setup was not started, no executable is exported, and no install or restore behavior was tested.'
