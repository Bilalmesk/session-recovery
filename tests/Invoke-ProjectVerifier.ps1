#requires -Version 5.1
<#
    Invoke-ProjectVerifier.ps1
    Whole-project static verifier. It does not replace Pester or the UI audit;
    it proves the pieces those suites cannot see:

      * every PowerShell source parses
      * every non-ASCII source has a UTF-8 BOM
      * every literal T 'Key' used by a UI exists in all nine languages and
        keeps the same {n} placeholders
      * every SessionRecovery.Studio control instantiated by the UI exists in
        StudioControls.cs
      * the module imports and its read-only surface works against a clean
        temporary profile

    Examples:
      .\tests\Invoke-ProjectVerifier.ps1
      .\tests\Invoke-ProjectVerifier.ps1 -OutputRoot D:\Temp\sr-verify
#>
[CmdletBinding()]
param(
    [string]$OutputRoot = (Join-Path ([System.IO.Path]::GetTempPath()) ('sr-project-verify-' + [guid]::NewGuid().ToString('N')))
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$failures = New-Object System.Collections.Generic.List[string]
$notes = New-Object System.Collections.Generic.List[string]

function Add-Failure([string]$Message) {
    $script:failures.Add($Message)
    Write-Host ('FAIL  ' + $Message) -ForegroundColor Red
}
function Add-Note([string]$Message) {
    $script:notes.Add($Message)
    Write-Host ('  ' + $Message)
}

New-Item -ItemType Directory -Path $OutputRoot -Force | Out-Null
$OutputRoot = (Resolve-Path -LiteralPath $OutputRoot).Path

# --- 1. Parse every PowerShell source --------------------------------------
Write-Host 'Parsing PowerShell sources...'
$psFiles = @(
    Get-ChildItem -LiteralPath $repo -Recurse -File |
        Where-Object {
            $_.Extension -in '.ps1', '.psm1' -and
            $_.FullName -notmatch '[\\/](\.git|node_modules|dist|installer-smoke|ui-audit|\.tmp|audit-[a-z]{2}|shots-[a-z]+|screenshots)[\\/]'
        }
)
$parseErrors = 0
foreach ($file in $psFiles) {
    $tokens = $null
    $errors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) {
        $parseErrors += $errors.Count
        Add-Failure ("Parse: {0}:{1}: {2}" -f $file.FullName.Substring($repo.Length + 1), $errors[0].Extent.StartLineNumber, $errors[0].Message)
    }
}
Add-Note ("{0} PowerShell files parsed, {1} parse error(s)" -f $psFiles.Count, $parseErrors)

# --- 2. UTF-8 BOM for non-ASCII sources ------------------------------------
Write-Host 'Checking source encoding...'
$encodingFailures = 0
foreach ($file in $psFiles) {
    $bytes = [System.IO.File]::ReadAllBytes($file.FullName)
    $hasBom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)
    $nonAscii = @($bytes | Where-Object { $_ -gt 127 }).Count -gt 0
    if ($nonAscii -and -not $hasBom) {
        $encodingFailures++
        Add-Failure ('Encoding: missing UTF-8 BOM: ' + $file.FullName.Substring($repo.Length + 1))
    }
}
Add-Note ("{0} encoding failure(s)" -f $encodingFailures)

# --- 3. Translation coverage ------------------------------------------------
Write-Host 'Checking every literal UI string key in nine languages...'
. (Join-Path $repo 'src\Strings.ps1')
$languages = @('en', 'ar', 'fr', 'es', 'de', 'pt', 'ru', 'zh', 'tr')
$tables = @{}
foreach ($language in $languages) { $tables[$language] = Get-SRStrings -Language $language -RawOverlay }

$studioSources = @('src\Studio-SessionRecovery.ps1', 'src\Restore-Session.ps1', 'src\Tray-SessionRecovery.ps1')
$usedKeys = New-Object System.Collections.Generic.HashSet[string]
foreach ($relative in $studioSources) {
    $path = Join-Path $repo $relative
    if (-not (Test-Path -LiteralPath $path)) { continue }
    $text = [System.IO.File]::ReadAllText($path)
    foreach ($match in [regex]::Matches($text, "\bT\s+'([A-Za-z0-9_]+)'")) {
        [void]$usedKeys.Add($match.Groups[1].Value)
    }
    foreach ($match in [regex]::Matches($text, '\bT\s+"([A-Za-z0-9_]+)"')) {
        [void]$usedKeys.Add($match.Groups[1].Value)
    }
}
$missingByLanguage = 0
$placeholderMismatches = 0
$english = $tables['en']
$placeholderPattern = '\{(\d+)\}'
foreach ($key in @($usedKeys | Sort-Object)) {
    $englishValue = [string]$english[$key]
    if ([string]::IsNullOrWhiteSpace($englishValue)) {
        Add-Failure ("String: key used by the UI is missing from English: $key")
        $missingByLanguage++
        continue
    }
    $englishPh = @([regex]::Matches($englishValue, $placeholderPattern) | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
    foreach ($language in $languages) {
        $value = [string]$tables[$language][$key]
        if ([string]::IsNullOrWhiteSpace($value)) {
            Add-Failure ("String: $language is missing key used by the UI: $key")
            $missingByLanguage++
            continue
        }
        $ph = @([regex]::Matches($value, $placeholderPattern) | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
        if (($englishPh -join ',') -ne ($ph -join ',')) {
            $placeholderMismatches++
            Add-Failure ("String: $language placeholder mismatch for ${key}: en={$($englishPh -join ',')} $language={$($ph -join ',')}")
        }
    }
}
Add-Note ("{0} literal UI keys checked across {1} languages; {2} missing, {3} placeholder mismatch(es)" -f $usedKeys.Count, $languages.Count, $missingByLanguage, $placeholderMismatches)

# --- 4. Custom control inventory -------------------------------------------
Write-Host 'Checking Studio control inventory...'
$controlsText = [System.IO.File]::ReadAllText((Join-Path $repo 'src\StudioControls.cs'))
$definedTypes = New-Object System.Collections.Generic.HashSet[string]
foreach ($match in [regex]::Matches($controlsText, 'public\s+class\s+(\w+)')) {
    [void]$definedTypes.Add($match.Groups[1].Value)
}
$instantiated = New-Object System.Collections.Generic.HashSet[string]
foreach ($relative in @('src\Studio-SessionRecovery.ps1', 'src\Restore-Session.ps1')) {
    $text = [System.IO.File]::ReadAllText((Join-Path $repo $relative))
    foreach ($match in [regex]::Matches($text, 'New-Object\s+SessionRecovery\.Studio\.(\w+)')) {
        [void]$instantiated.Add($match.Groups[1].Value)
    }
}
$missingControls = 0
foreach ($type in @($instantiated | Sort-Object)) {
    if (-not $definedTypes.Contains($type)) {
        $missingControls++
        Add-Failure ("Control: instantiated but not defined: $type")
    }
}
Add-Note ("{0} control classes defined, {1} instantiated, {2} missing" -f $definedTypes.Count, $instantiated.Count, $missingControls)

# --- 5. Module import and read-only smoke ----------------------------------
Write-Host 'Importing the module against a clean temporary profile...'
$homeDir = Join-Path $OutputRoot 'home'
New-Item -ItemType Directory -Path $homeDir -Force | Out-Null
$oldHome = $env:SESSIONRECOVERY_HOME
$env:SESSIONRECOVERY_HOME = $homeDir
try {
    $modulePath = Join-Path $repo 'src\SessionRecovery.psm1'
    Import-Module $modulePath -Force -ErrorAction Stop
    $commands = @(Get-Command -Module SessionRecovery -CommandType Function)
    Add-Note ("{0} exported functions" -f $commands.Count)
    $smoke = [ordered]@{
        'Get-SRRoot' = { Get-SRRoot }
        'Get-SRDefaultConfig' = { Get-SRDefaultConfig }
        'Get-SRConfig' = { Get-SRConfig }
        'Get-SRSnapshots (empty)' = { @(Get-SRSnapshots).Count }
        'Get-SRSnapshotFiles (empty)' = { @(Get-SRSnapshotFiles).Count }
        'Get-SRWorkspaces (empty)' = { @(Get-SRWorkspaces).Count }
        'Get-SRRestoreHistory (empty)' = { @(Get-SRRestoreHistory -Limit 5).Count }
        'Get-SRSnapshotPause' = { Get-SRSnapshotPause }
        'Get-SRStorageHealth (empty)' = { Get-SRStorageHealth }
        'Get-SRRecoveryInsights (empty)' = { Get-SRRecoveryInsights -Entries @() -Config (Get-SRDefaultConfig) }
        'Get-SRRecoveryReadinessContext (empty)' = { Get-SRRecoveryReadinessContext -SnapshotFileCount 0 -ScheduleMode 'Not running' }
        'Get-SRRecoveryTimeline' = { Get-SRRecoveryTimeline -Days 1 -MaxEvents 1 }
    }
    foreach ($name in $smoke.Keys) {
        try {
            $null = & $smoke[$name]
        } catch {
            Add-Failure ("Smoke: $name failed: {0}" -f $_.Exception.Message)
        }
    }
} catch {
    Add-Failure ('Module: import failed: ' + $_.Exception.Message)
} finally {
    if ($null -eq $oldHome) { Remove-Item Env:\SESSIONRECOVERY_HOME -ErrorAction SilentlyContinue } else { $env:SESSIONRECOVERY_HOME = $oldHome }
    Remove-Module SessionRecovery -Force -ErrorAction SilentlyContinue
}

# --- Summary ----------------------------------------------------------------
Write-Host ''
$summary = [ordered]@{
    psFiles = $psFiles.Count
    parseErrors = $parseErrors
    encodingFailures = $encodingFailures
    uiKeys = $usedKeys.Count
    missingKeys = $missingByLanguage
    placeholderMismatches = $placeholderMismatches
    controlClasses = $definedTypes.Count
    missingControls = $missingControls
    failures = $failures.Count
}
$summary | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $OutputRoot 'verify-summary.json') -Encoding UTF8
if ($failures.Count -gt 0) {
    Write-Host ("PROJECT VERIFIER: {0} failure(s). Output: {1}" -f $failures.Count, $OutputRoot) -ForegroundColor Red
    exit 1
}
Write-Host ("PROJECT VERIFIER: OK. Output: {0}" -f $OutputRoot) -ForegroundColor Green
exit 0
