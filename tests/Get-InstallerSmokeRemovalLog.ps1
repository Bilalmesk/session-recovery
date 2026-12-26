# Failure-only diagnostic for the runner's just-completed verbose MSI uninstall log.
# 2327's second and third fields are GetLastError and the directory, respectively.
# A missing record is not evidence of a successful removal or a particular lock holder.
param(
    [Parameter(Mandatory = $true)][string]$LogPath,
    [Parameter(Mandatory = $true)][string]$AppDir
)

$stream = $reader = $null
try {
    $stream = [IO.File]::Open($LogPath, 'Open', 'Read', 'Read')
    if ($stream.Length -gt 8MB) { return 'msiTargetRemove2327=oversize' }
    $reader = [IO.StreamReader]::new($stream, [Text.Encoding]::UTF8, $true)
    $target = $AppDir.TrimEnd('\')
    $codes = @{}
    while ($null -ne ($line = $reader.ReadLine())) {
        if ($line -notmatch '^MSI \(s\) \([a-f0-9]+:[a-f0-9]+\) \[\d\d:\d\d:\d\d:\d{3}\]: Note: 1: 2327 2: (\d{1,10}) 3: (.+)$') { continue }
        if (-not [string]::Equals($Matches[2].TrimEnd().TrimEnd('\'), $target, [StringComparison]::OrdinalIgnoreCase)) { continue }
        $code = $Matches[1]
        if ($code -notin @('5', '32', '145')) { $code = 'other' }
        $codes[$code] = $true
    }
    if (-not $codes.Count) { return 'msiTargetRemove2327=not-recorded' }
    $observed = @('5', '32', '145', 'other') | Where-Object { $codes.ContainsKey($_) }
    return ('msiTargetRemove2327=' + ($observed -join ','))
} catch {
    return 'msiTargetRemove2327=unavailable'
} finally {
    if ($null -ne $reader) { $reader.Dispose() }
    if ($null -ne $stream) { $stream.Dispose() }
}
