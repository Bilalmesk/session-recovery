# Pure classification; only the hosted proof runner performs the observation.
param(
    [Parameter(Mandatory = $true)][ValidateSet('A','B','C')][string]$Case,
    [int]$UninstallExit,
    [string]$Residue,
    [string]$RemovalLog,
    [bool]$SentinelIntact,
    [bool]$RenderObserved,
    [bool]$OwnedHandleHeld
)
if (@('A','B','C') -cnotcontains $Case -or -not $SentinelIntact -or $UninstallExit -ne 0) { return 'inconclusive' }
if ($Case -ceq 'C') {
    if ($OwnedHandleHeld -and -not $RenderObserved -and
        $Residue -ceq 'status=complete knownNames=0 otherEntries=0' -and
        $RemovalLog -ceq 'msiTargetRemove2327=32') { return 'expected-sharing-violation' }
    return 'inconclusive'
}
if ($OwnedHandleHeld -or ($RenderObserved -ne ($Case -ceq 'B')) -or
    $Residue -cne 'status=absent' -or
    $RemovalLog -cnotmatch '^msiTargetRemove2327=(not-recorded|(?:5|32|145|other)(?:,(?:5|32|145|other))*)$') {
    return 'inconclusive'
}
return 'clean-removal'
