# Read-only metadata checks; never launch, save or edit a shortcut.
function Assert-SRUninstallShortcutTable {
    param([string]$Target, [string]$Arguments, [string]$WorkingDirectory)
    if ($Target -cne '[SystemFolder]msiexec.exe' -or $Arguments -cne '/x [ProductCode]' -or
        $WorkingDirectory -cne 'SystemFolder') {
        throw 'MSI uninstall shortcut row has unexpected metadata.'
    }
}

function Assert-SRInstalledUninstallShortcut {
    param([string]$Target, [string]$Arguments, [string]$WorkingDirectory, [string]$ProductCode,
        [string[]]$SystemDirectories)
    if ($Arguments -ine "/x $ProductCode") { throw 'Installed uninstall shortcut has unexpected arguments.' }
    foreach ($directory in $SystemDirectories) {
        if ([string]::IsNullOrWhiteSpace($directory)) { continue }
        $folder = $directory.TrimEnd('\')
        if ($Target -ieq ($folder + '\msiexec.exe') -and $WorkingDirectory.TrimEnd('\') -ieq $folder) {
            return
        }
    }
    throw 'Installed uninstall shortcut must use the matching Windows system executable and working directory.'
}

# Programs can be redirected to a network location. Refuse before walking it.
function Assert-SRShortcutProgramsLocal {
    param([string]$Programs, [scriptblock]$GetDriveType = {
        param($root)
        ([IO.DriveInfo]::new($root)).DriveType
    })
    if ($Programs -notmatch '^[A-Za-z]:\\[^\\]') {
        throw 'Programs folder is not an ordinary drive path.'
    }
    foreach ($part in $Programs.Substring(3).TrimEnd('\').Split('\')) {
        if ([string]::IsNullOrWhiteSpace($part) -or $part.EndsWith('.') -or $part.EndsWith(' ') -or
            $part -match '[/:*?"<>|\x00-\x1f]') {
            throw 'Programs folder is not an ordinary drive path.'
        }
    }
    if ((& $GetDriveType $Programs.Substring(0,3)) -ne [IO.DriveType]::Fixed) {
        throw 'Programs folder is not on a fixed local drive.'
    }
}

function Assert-SRUninstallShortcutMetadata {
    param($Database, [string]$ProductCode)
    try {
        $view = $Database.OpenView('SELECT `Target`, `Arguments`, `WkDir` FROM `Shortcut` WHERE `Shortcut` = ''UninstallStartMenu''')
        try {
            [void]$view.Execute()
            $record = $view.Fetch()
            if ($null -eq $record) { throw 'Missing uninstall shortcut row.' }
            Assert-SRUninstallShortcutTable ([string]$record.StringData(1)) ([string]$record.StringData(2)) ([string]$record.StringData(3))
            if ($null -ne $view.Fetch()) { throw 'Duplicate uninstall shortcut row.' }
        } finally { [void]$view.Close() }
    } catch { throw 'MSI uninstall shortcut row could not be verified.' }

    try {
        $programs = [Environment]::GetFolderPath([Environment+SpecialFolder]::Programs, [Environment+SpecialFolderOption]::DoNotVerify)
        Assert-SRShortcutProgramsLocal $programs
        $linkPath = Join-Path $programs 'Session Recovery\Uninstall Session Recovery.lnk'
        # Inspect only the known link under the Programs folder; don't follow redirected paths.
        $paths = [Collections.Generic.Stack[string]]::new()
        $paths.Push($linkPath)
        for ($p = ([IO.FileInfo]::new($linkPath)).Directory; $null -ne $p; $p = $p.Parent) {
            $paths.Push($p.FullName)
        }
        foreach ($path in $paths) {
            $attributes = [IO.File]::GetAttributes($path)
            if (($attributes -band [IO.FileAttributes]::ReparsePoint) -or
                ($path -eq $linkPath -and ($attributes -band [IO.FileAttributes]::Directory))) {
                throw 'Uninstall shortcut path is not an ordinary file.'
            }
        }
        $shell = New-Object -ComObject WScript.Shell
        $shortcut = $shell.CreateShortcut($linkPath) # Loads the existing .lnk; never call Save.
        $systemDirectories = @(
            [Environment]::GetFolderPath([Environment+SpecialFolder]::System),
            [Environment]::GetFolderPath([Environment+SpecialFolder]::SystemX86)
        )
        Assert-SRInstalledUninstallShortcut $shortcut.TargetPath $shortcut.Arguments $shortcut.WorkingDirectory $ProductCode $systemDirectories
    } catch { throw 'Installed uninstall shortcut could not be verified.' }
}
