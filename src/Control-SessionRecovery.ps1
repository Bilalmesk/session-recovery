#requires -Version 5.1
<#
    Control-SessionRecovery.ps1
    Command-line API for Session Recovery: trigger snapshots and restores
    from scripts, shortcuts and other tools.

    Commands reach the running tray app through the SessionRecoveryControl
    named pipe. When no tray app is listening, snapshot/status still run
    locally so scripts keep working on a clean boot.

    Examples
      powershell -NoProfile -ExecutionPolicy Bypass -File Control-SessionRecovery.ps1 -Command snapshot
      powershell ... -Command status
      powershell ... -Command restore-latest
      powershell ... -Command workspace-save -Name Work
      powershell ... -Command workspace-restore -Name Work
      powershell ... -Command workspace-delete -Name Work
      powershell ... -Command workspaces
      powershell ... -Command undo-restore
      powershell ... -Command storage-health
      powershell ... -Command storage-cleanup
      powershell ... -Command confidence
      powershell ... -Command drill
      powershell ... -Command verify
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('snapshot', 'pause', 'resume', 'status', 'restore-latest', 'undo-restore', 'workspace-save', 'workspace-restore', 'workspace-delete', 'workspaces', 'storage-health', 'storage-cleanup', 'confidence', 'drill', 'verify')]
    [string]$Command,
    [string]$Name = ''
)

$ErrorActionPreference = 'Stop'
$modulePath = Join-Path $PSScriptRoot 'SessionRecovery.psm1'
Import-Module $modulePath -Force -ErrorAction Stop

$pipeCommands = @('snapshot', 'pause', 'resume', 'restore-latest', 'undo-restore', 'workspace-save', 'workspace-restore', 'workspace-delete')
$exitCode = 0

if ($pipeCommands -contains $Command) {
    $reached = $false
    try {
        $reply = Send-SRControl -Command $Command -Name $Name -TimeoutMilliseconds 2500
        Write-Output ('Accepted by the running tray app: {0}' -f $Command)
        $reached = $true
    } catch {
        # No tray app is listening. Snapshot can still run locally.
        if ($Command -eq 'snapshot') {
            try {
                $path = Save-SRSnapshot -Force
                if ($path) {
                    Write-Output ('Snapshot saved: {0}' -f $path)
                    $reached = $true
                } else {
                    Write-Output 'Snapshot skipped (idle, fullscreen or another capture running).'
                    $reached = $true
                }
            } catch {
                Write-Error ('Snapshot failed: {0}' -f $_.Exception.Message)
                $exitCode = 1
                $reached = $true
            }
        }
        if (-not $reached) {
            Write-Output ('The Session Recovery tray app is not running, so "{0}" could not be delivered.' -f $Command)
            Write-Output 'Start it with: SessionRecovery.exe --tray'
            $exitCode = 2
        }
    }
    if ($exitCode -eq 0 -and $reached) { exit 0 }
    exit $exitCode
}

switch ($Command) {
    'status' {
        $diag = Get-SRDiagnostics
        Write-Output ('Session Recovery status')
        Write-Output ('  Snapshots:       {0} ({1:N1} MB)' -f $diag.SnapshotCount, ($diag.SnapshotBytes / 1MB))
        if ($null -ne $diag.LatestSnapshotAgeMinutes) {
            Write-Output ('  Latest snapshot: {0} minute(s) ago' -f $diag.LatestSnapshotAgeMinutes)
        } else {
            Write-Output ('  Latest snapshot: none yet')
        }
        Write-Output ('  Background:      {0}' -f $diag.ScheduleMode)
        Write-Output ('  Config valid:    {0}' -f $diag.ConfigValid)
        Write-Output ('  Data folder:     {0}' -f $diag.Root)
        $checkpoint = Get-SRRestoreCheckpoint
        if ($null -ne $checkpoint) {
            Write-Output ('  Safety snapshot: {0}' -f $checkpoint.SnapshotName)
        }
        Write-Output ('  Workspaces:      {0}' -f @(Get-SRWorkspaces).Count)
    }
    'workspaces' {
        $saved = @(Get-SRWorkspaces)
        if ($saved.Count -eq 0) {
            Write-Output 'No named workspaces have been saved yet.'
        } else {
            foreach ($workspace in $saved) {
                Write-Output ('{0}  -  saved {1:yyyy-MM-dd HH:mm}  -  {2} app(s), {3} folder(s), {4} tab(s)' -f $workspace.Name, $workspace.At, $workspace.Apps, $workspace.Folders, $workspace.Tabs)
            }
        }
    }
    'storage-health' {
        $health = Get-SRStorageHealth
        Write-Output 'Session Recovery storage health'
        Write-Output ('  Snapshots:        {0} ({1:N1} MB)' -f $health.SnapshotCount, ($health.SnapshotBytes / 1MB))
        Write-Output ('  Unreadable:       {0}' -f $health.UnreadableCount)
        Write-Output ('  Orphan thumbnails:{0}' -f $health.OrphanedCount)
        Write-Output ('  Temp files:       {0}' -f $health.TempCount)
        Write-Output ('  Reclaimable:      {0:N1} KB' -f ($health.ReclaimableBytes / 1KB))
        foreach ($item in @($health.UnreadableSnapshots)) { Write-Output ('    unreadable: {0}' -f $item.Path) }
        foreach ($item in @($health.OrphanedThumbnails)) { Write-Output ('    orphan:     {0}' -f $item.Path) }
        foreach ($item in @($health.TempFiles)) { Write-Output ('    temp:       {0}' -f $item.Path) }
    }
    'storage-cleanup' {
        $result = Invoke-SRStorageCleanup
        Write-Output ('Cleanup finished: {0} removed, {1} quarantined, {2} old snapshot(s) retired by retention, {3:N1} KB freed.' -f $result.RemovedCount, $result.QuarantinedCount, $result.RetentionRemoved, ($result.BytesFreed / 1KB))
    }
    'confidence' {
        $diag = Get-SRDiagnostics
        $readiness = $diag.RecoveryReadiness
        Write-Output 'Session Recovery confidence'
        Write-Output ('  Score: {0}' -f [int]$readiness.Score)
        Write-Output ('  Grade: {0}' -f [string]$readiness.Grade)
        foreach ($finding in @($readiness.Findings)) {
            if ($null -eq $finding) { continue }
            Write-Output ('  {0}: {1}' -f $finding.Severity, $finding.Code)
        }
        if ($null -ne $diag.CrashInsight -and [bool]$diag.CrashInsight.IsRecent) {
            if ([bool]$diag.CrashInsight.Available) {
                Write-Output ('  Last crash: recovery point up to {0} minute(s) before it (event time written at next boot).' -f [double]$diag.CrashInsight.LossMinutes)
            } elseif ([string]$diag.CrashInsight.Reason -eq 'NoSnapshotBeforeCrash') {
                Write-Output '  Last crash: no snapshot before it (event time written at next boot).'
            }
        }
    }
    'drill' {
        $drill = Get-SRRecoveryDrill
        Write-Output 'Session Recovery recovery drill'
        if (-not $drill.Ready) {
            if (@($drill.Blockers | Where-Object { $_.Code -eq 'NoReadableSnapshot' }).Count -gt 0) {
                Write-Output '  No readable snapshot is available to check.'
            } else {
                Write-Output '  Not ready.'
            }
        } else {
            Write-Output '  Ready.'
        }
        Write-Output ('  Restorable: {0} of {1} item(s); {2} blocked; {3} warning(s)' -f [int]$drill.Restorable, [int]$drill.Total, [int]$drill.Blocked, [int]$drill.Warnings)
        Write-Output ('  Data-loss exposure: about {0} minute(s) since the snapshot.' -f [double]$drill.DataLossMinutes)
        if ([bool]$drill.NewerUnreadable -and -not [string]::IsNullOrWhiteSpace([string]$drill.SkippedFile)) {
            Write-Output ('  The newest snapshot file is unreadable; using the newest readable one instead ({0}).' -f (Split-Path -Leaf ([string]$drill.SkippedFile)))
        }
        if ([bool]$drill.ImportedNeedsConfirmation) {
            Write-Output '  Imported snapshot: confirm it before an unattended restore.'
        }
        foreach ($blocker in @($drill.Blockers)) {
            if ($null -ne $blocker) { Write-Output ('  blocker: {0}' -f $blocker.Reason) }
        }
        foreach ($item in @($drill.Items | Where-Object { ($_.State -ne 'ready' -and $_.State -ne 'already-running') -or [int]$_.MissingDocuments -gt 0 } | Select-Object -First 8)) {
            $detail = [string]$item.Reason
            if ([int]$item.MissingDocuments -gt 0) { $detail = ('{0}; {1} document(s) missing' -f $detail, [int]$item.MissingDocuments) }
            Write-Output ('  {0}: {1} ({2})' -f $item.State, $item.Name, $detail)
        }
    }
    'verify' {
        $store = Get-SRSnapshotStoreVerification
        Write-Output 'Session Recovery snapshot verification'
        Write-Output ('  Snapshots: {0}' -f [int]$store.Total)
        Write-Output ('  {0} verified, {1} warning(s), {2} corrupt' -f [int]$store.Verified, [int]$store.Warnings, [int]$store.Corrupt)
        foreach ($item in @($store.Items | Where-Object { $_.Status -ne 'verified' })) {
            if ($null -eq $item) { continue }
            Write-Output ('  {0}: {1}' -f $item.Status, $item.Name)
        }
    }
}

exit $exitCode
