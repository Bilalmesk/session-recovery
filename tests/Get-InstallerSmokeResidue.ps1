# Failure-only, read-only probe. Do not descend into or open remaining entries.
param(
    [Parameter(Mandatory = $true)][string]$AppDir,
    [Parameter(Mandatory = $true)][string[]]$KnownNames
)

try {
    $dir = [IO.DirectoryInfo]::new($AppDir)
    # Check from the root down: do not enumerate a redirected program folder.
    $ancestors = [Collections.Generic.Stack[string]]::new()
    for ($p = $dir; $null -ne $p; $p = $p.Parent) { $ancestors.Push($p.FullName) }
    foreach ($path in $ancestors) {
        $attributes = [IO.File]::GetAttributes($path)
        if ($attributes -band [IO.FileAttributes]::ReparsePoint) { return 'status=linked-path' }
        if (-not ($attributes -band [IO.FileAttributes]::Directory)) { return 'status=not-directory' }
    }

    $known = 0
    $other = 0
    $status = 'complete'
    foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($dir.FullName)) {
        if ($known + $other -ge 64) { $status = 'partial'; break }
        if ($KnownNames -contains [IO.Path]::GetFileName($entry)) { $known++ } else { $other++ }
    }
    return "status=$status knownNames=$known otherEntries=$other"
} catch {
    $cause = $_.Exception.GetBaseException()
    if ($cause -is [IO.FileNotFoundException] -or $cause -is [IO.DirectoryNotFoundException]) { return 'status=absent' }
    return 'status=unavailable'
}
