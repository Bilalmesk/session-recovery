#requires -Version 7.4
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

if (-not $IsWindows -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:RUNNER_OS -ne 'Windows' -or $env:GITHUB_REPOSITORY -ine 'Bilalmesk/session-recovery' -or
    $env:GITHUB_EVENT_NAME -ne 'pull_request' -or $env:GITHUB_HEAD_REF -cne 'bilalmesk/native-preview-ci' -or
    $env:SR_STUDIO_PR -ne '11' -or $env:SR_STUDIO_EVENT -ne 'synchronize' -or $env:GITHUB_RUN_ATTEMPT -ne '1' -or
    -not [Environment]::UserInteractive -or [Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0) {
    throw 'The comparison requires the exact disposable Session Recovery PR Windows desktop.'
}
$workspace = (Resolve-Path -LiteralPath $env:GITHUB_WORKSPACE).ProviderPath
$candidate = (Resolve-Path -LiteralPath (Join-Path $workspace 'studio-candidate')).ProviderPath
$baseline = (Resolve-Path -LiteralPath (Join-Path $workspace 'studio-baseline')).ProviderPath
if ($candidate -ine (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).ProviderPath) { throw 'Unexpected comparison source.' }
$baseSha = '9348e58d92e90402936e2ef7fa3397628d2d8941'
if ((& git -C $baseline rev-parse HEAD) -cne $baseSha -or
    (& git -C $candidate rev-parse HEAD) -cne $env:SR_STUDIO_HEAD -or
    $env:SR_STUDIO_HEAD -cnotmatch '^[0-9a-f]{40}$' -or
    (& git -C $baseline status --porcelain) -or (& git -C $candidate status --porcelain)) {
    throw 'Comparison requires both clean exact source revisions.'
}
# Allowlist the only edits to the disposable baseline. The visual XAML,
# old search implementation, fixture files and legacy app stay unchanged.
$patch = Join-Path $PSScriptRoot 'legacy-winui-timing.patch'
$expected = @(
    'native/SessionRecovery.Presentation/Timeline.cs',
    'native/SessionRecovery.Preview.Smoke/Program.cs',
    'native/SessionRecovery.Preview/TimelineWindow.xaml.cs'
)
$actual = @(Get-Content -LiteralPath $patch | Where-Object { $_ -cmatch '^diff --git a/.+ b/' } |
    ForEach-Object { ($_ -csplit ' b/', 2)[1] })
if (Compare-Object -ReferenceObject $expected -DifferenceObject $actual) {
    throw 'Unexpected baseline instrumentation files.'
}
& git -C $baseline apply --check --unidiff-zero $patch
& git -C $baseline apply --unidiff-zero $patch
foreach ($relativeFile in @(
    'native/SessionRecovery.Preview/TimelineWindow.Benchmark.cs',
    'native/SessionRecovery.Preview.Smoke/StudioBenchmark.cs'
)) {
    $to = Join-Path $baseline $relativeFile
    if (Test-Path -LiteralPath $to) { throw 'The baseline already has a timing component.' }
    Copy-Item -LiteralPath (Join-Path $candidate $relativeFile) -Destination $to
}
$runnerTemp = (Resolve-Path -LiteralPath $env:RUNNER_TEMP).ProviderPath
$comparisonTemp = Join-Path $runnerTemp 'sr-studio-comparison'
$null = New-Item -Path $comparisonTemp -ItemType Directory -ErrorAction Stop
$env:TEMP = $comparisonTemp
$env:TMP = $comparisonTemp
function Build-Standalone([string]$checkout) {
    $verify = Join-Path $checkout 'native/Verify-Preview.ps1'
    # Build only. Parse the single output directory reported by the verified
    # script, then require it under the disposable runner temp directory.
    $lines = (& $verify -Mode WindowsBuild 6>&1 | ForEach-Object {
        Write-Host $_
        "$_"
    })
    $paths = @($lines | Where-Object { $_ -clike 'Isolated preview output: *' } |
        ForEach-Object { ($_ -csplit ': ', 2)[1] })
    if ($paths.Count -ne 1) { throw 'Could not identify the exact synthetic build.' }
    $root = (Resolve-Path -LiteralPath $paths[0]).ProviderPath
    if (-not $root.StartsWith($runnerTemp.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar,
            [StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected standalone build destination.' }
    $exe = Join-Path $root 'SessionRecovery.Preview.Smoke.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Missing synthetic timing executable.' }
    return $exe
}

Write-Host "STUDIO BASELINE original=$baseSha instrumentation-sha256=$((Get-FileHash -LiteralPath $patch).Hash)"
Write-Host "STUDIO CANDIDATE revision=$env:SR_STUDIO_HEAD pass=flat-rows-and-proven-review"
$baselineSmoke = Build-Standalone $baseline
$candidateSmoke = Build-Standalone $candidate
foreach ($rows in @(2000, 10000)) {
    # Reverse the ordering for the second size to expose host-order effects.
    $order = if ($rows -eq 2000) { @('baseline', 'candidate') } else { @('candidate', 'baseline') }
    foreach ($variant in $order) {
        Write-Host "STUDIO VARIANT name=$variant rows=$rows common-phases"
        if ($variant -eq 'baseline') { & $baselineSmoke --studio-common-bench "$rows" }
        else { & $candidateSmoke --studio-common-bench "$rows" }
    }
}
Write-Host 'STUDIO VARIANT name=candidate rows=2000 new-status-filter'
& $candidateSmoke --studio-bench '2000'
Write-Host 'PASS: single-host synthetic comparison. No installer, screenshots, live capture, restore or uploaded artifact.'
