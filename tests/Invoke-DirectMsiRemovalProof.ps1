#requires -Version 5.1
# Disposable GitHub-hosted Server matrix only. Do not run on a personal PC.
[CmdletBinding()]
param([Parameter(Mandatory = $true)][ValidateSet('A','B','C')][string]$Case)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Refuse before reading profile state or invoking MSI/Win32.
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:RUNNER_OS -cne 'Windows' -or $env:RUNNER_ARCH -cne 'X64' -or
    $env:GITHUB_REPOSITORY -cne 'Bilalmesk/session-recovery' -or
    $env:GITHUB_EVENT_NAME -cne 'pull_request' -or
    $env:GITHUB_HEAD_REF -cne 'dot/direct-msi-removal-proof' -or
    @('A','B','C') -cnotcontains $Case -or $env:USERNAME -ine 'runneradmin') {
    throw 'This diagnostic is limited to its disposable hosted x64 proof branch.'
}
$source = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
if ($source -ine [IO.Path]::GetFullPath($env:GITHUB_WORKSPACE)) { throw 'Unexpected source root.' }
if ([IO.FileInfo]::new($env:GITHUB_EVENT_PATH).Length -gt 1MB) { throw 'Oversized event.' }
$event = Get-Content -LiteralPath $env:GITHUB_EVENT_PATH -Raw | ConvertFrom-Json
$pr = $event.pull_request
if ($pr.draft -ne $true -or $pr.head.ref -cne 'dot/direct-msi-removal-proof' -or
    $pr.head.repo.full_name -cne $env:GITHUB_REPOSITORY -or
    $pr.base.repo.full_name -cne $env:GITHUB_REPOSITORY -or $pr.base.ref -cne 'main') {
    throw 'Unexpected proof PR identity.'
}
foreach ($sha in @($env:GITHUB_SHA, $pr.head.sha, $pr.base.sha)) {
    if ($sha -cnotmatch '^[0-9a-f]{40}$') { throw 'Missing exact revision.' }
}
$actual = & git -C $source rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $actual -cne $env:GITHUB_SHA) { throw 'Wrong CI checkout.' }
$commit = @(& git -C $source cat-file -p HEAD)
if ($LASTEXITCODE -ne 0 -or $commit.Count -lt 4 -or
    $commit[0] -cnotmatch '^tree [0-9a-f]{40}$' -or
    $commit[1] -cne "parent $($pr.base.sha)" -or $commit[2] -cne "parent $($pr.head.sha)" -or
    $commit[3].StartsWith('parent ')) { throw 'Wrong event-time merge parents.' }
$headTree = & git -C $source rev-parse ($pr.head.sha + '^{tree}')
if ($LASTEXITCODE -ne 0 -or $commit[0] -cne "tree $headTree") {
    throw 'Proof requires an exact refreshed branch; build and comparison trees differ.'
}
$os = Get-CimInstance -ClassName Win32_OperatingSystem
if ($os.ProductType -ne 3 -or $os.Caption -notmatch 'Windows Server 2025' -or
    -not [Environment]::Is64BitProcess) { throw 'Not the intended x64 Windows Server 2025 host.' }
if ($env:USERPROFILE -ine (Join-Path $env:SystemDrive 'Users\runneradmin') -or
    $env:LOCALAPPDATA -ine (Join-Path $env:USERPROFILE 'AppData\Local')) { throw 'Unexpected disposable profile.' }

function Assert-OrdinaryDirectory([string]$Path) {
    $info = [IO.DirectoryInfo]::new($Path)
    if ([IO.DriveInfo]::new($info.Root.FullName).DriveType -ne [IO.DriveType]::Fixed) {
        throw 'Fixture must be on a fixed local drive.'
    }
    $stack = [Collections.Generic.Stack[string]]::new()
    for ($node = $info; $null -ne $node; $node = $node.Parent) { $stack.Push($node.FullName) }
    foreach ($ancestor in $stack) {
        $attrs = [IO.File]::GetAttributes($ancestor)
        if (($attrs -band [IO.FileAttributes]::ReparsePoint) -or
            -not ($attrs -band [IO.FileAttributes]::Directory)) { throw 'Nonordinary fixture directory.' }
    }
}
function Assert-Absent([string]$Path) {
    try { [void][IO.File]::GetAttributes($Path) } catch {
        $underlying = $_.Exception.GetBaseException()
        if ($underlying -is [IO.FileNotFoundException] -or $underlying -is [IO.DirectoryNotFoundException]) {
            return
        }
        throw
    }
    throw 'Unexpected existing fixture; refusing to delete or reuse it.'
}
function Assert-OrdinaryFile([string]$Path, [long]$Maximum) {
    Assert-OrdinaryDirectory (Split-Path -Parent $Path)
    $attrs = [IO.File]::GetAttributes($Path)
    if ($attrs -band ([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::Directory -bor
        [IO.FileAttributes]::Device -bor [IO.FileAttributes]::Offline)) { throw 'Nonordinary fixture file.' }
    if ([IO.FileInfo]::new($Path).Length -gt $Maximum) { throw 'Oversized fixture file.' }
}
function Assert-NoTasks {
    # Read only, no Stop-ScheduledTask or task deletion.
    $names = @(Get-ScheduledTask -ErrorAction Stop | Where-Object {
        $_.TaskName -in @('SessionRecovery-Snapshot','SessionRecovery-RestorePrompt')
    })
    if ($names.Count -ne 0) { throw 'Unexpected existing recovery task.' }
}
Assert-OrdinaryDirectory $env:LOCALAPPDATA
Assert-OrdinaryDirectory $env:RUNNER_TEMP
$programRoot = Join-Path $env:LOCALAPPDATA 'SessionRecovery'
$appDir = Join-Path $programRoot 'app'
Assert-Absent $programRoot
if (Test-Path -LiteralPath 'HKCU:\Software\SessionRecovery') { throw 'Unexpected existing user registration.' }
Assert-NoTasks

# All three jobs download this single current-run immutable build artifact.
$dist = Join-Path $source 'dist'
Assert-OrdinaryDirectory $dist
$packages = @(Get-ChildItem -LiteralPath $dist -Filter 'SessionRecovery-*.msi' -File)
if ($packages.Count -ne 1) { throw 'Expected exactly one built MSI.' }
$msi = $packages[0].FullName
$manifest = $msi + '.sha256'
Assert-OrdinaryFile $msi 256MB
Assert-OrdinaryFile $manifest 4096
$description = (Get-Content -LiteralPath $manifest -Raw).Trim()
if ($description -notmatch '^([0-9a-fA-F]{64})  (SessionRecovery-[0-9.]+\.msi)$' -or
    $Matches[2] -cne $packages[0].Name) { throw 'Bad MSI artifact manifest.' }
$expectedHash = $Matches[1].ToLowerInvariant()
$hash = (Get-FileHash -LiteralPath $msi -Algorithm SHA256).Hash.ToLowerInvariant()
if ($hash -cne $expectedHash) { throw 'MSI artifact hash differs.' }

Add-Type -Path (Join-Path $PSScriptRoot 'DirectMsiRemovalHandle.cs')
function Read-MsiProperty($Database, [ValidateSet('ProductCode','UpgradeCode')][string]$Name) {
    $view = $record = $null
    try {
        $view = $Database.OpenView("SELECT Value FROM Property WHERE Property='$Name'")
        [void]$view.Execute()
        $record = $view.Fetch()
        if ($null -eq $record) { throw 'Missing MSI identity.' }
        return [string]$record.StringData(1)
    } finally {
        if ($null -ne $record) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($record) }
        if ($null -ne $view) {
            [void]$view.Close()
            [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($view)
        }
    }
}
$installer = $database = $null
try {
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = $installer.OpenDatabase($msi, 0)
    $product = Read-MsiProperty $database 'ProductCode'
    $upgrade = Read-MsiProperty $database 'UpgradeCode'
} finally {
    if ($null -ne $database) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($database) }
    if ($null -ne $installer) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer) }
}
$productGuid = [Guid]::Empty
if (-not [Guid]::TryParseExact($product,'B',[ref]$productGuid) -or
    $upgrade -ine '{F5EB7542-42D4-46AC-AF74-084FD32DF210}' -or
    -not [DirectMsiRemovalHandle]::ProductAbsent($product) -or
    -not [DirectMsiRemovalHandle]::NoRelatedProducts($upgrade)) {
    throw 'Existing or ambiguous MSI installation; refusing diagnostic.'
}

# Neutral working directory, separate synthetic renderer home, owned sentinel
# outside app. No pre-uninstall, recursive deletion, retries, or process kills.
$work = Join-Path $env:RUNNER_TEMP ('sr-direct-msi-' + [guid]::NewGuid().ToString('N'))
Assert-Absent $work
[void][IO.Directory]::CreateDirectory($work)
Assert-OrdinaryDirectory $work
$homeDir = Join-Path $work 'render-home'
$outDir = Join-Path $work 'render-out'
[void][IO.Directory]::CreateDirectory($homeDir)
[void][IO.Directory]::CreateDirectory($outDir)
[ordered]@{ language='fr' } | ConvertTo-Json |
    Set-Content -LiteralPath (Join-Path $homeDir 'config.json') -Encoding UTF8
[void][IO.Directory]::CreateDirectory($programRoot)
Assert-OrdinaryDirectory $programRoot
$sentinel = Join-Path $programRoot 'direct-msi-proof-sentinel.bin'
Assert-Absent $sentinel
$bytes = [Text.Encoding]::ASCII.GetBytes('Disposable direct MSI evidence only.')
$stream = [IO.File]::Open($sentinel,'CreateNew','Write','None')
try { $stream.Write($bytes,0,$bytes.Length) } finally { $stream.Dispose() }
$sentinelHash = (Get-FileHash -LiteralPath $sentinel -Algorithm SHA256).Hash
function SentinelIntact {
    try {
        Assert-OrdinaryFile $sentinel $bytes.Length
        return ([IO.FileInfo]::new($sentinel).Length -eq $bytes.Length -and
            (Get-FileHash -LiteralPath $sentinel -Algorithm SHA256).Hash -ceq $sentinelHash)
    } catch { return $false }
}
$env:SESSIONRECOVERY_HOME = $homeDir
$env:SESSIONRECOVERY_RENDER_CHECK = '1'
$env:SESSIONRECOVERY_RENDER_TREE = '1'
$env:SESSIONRECOVERY_RENDER_MS = '1100'
$env:SESSIONRECOVERY_RENDER_SIZE = '1024x661'
$env:SESSIONRECOVERY_RENDER_SCROLL = 'bottom'
function Invoke-Msi([string[]]$MsiArgs, [string]$Log) {
    Assert-Absent $Log
    $arguments = @($MsiArgs) + @('/qn','/norestart','/l*v',('"' + $Log + '"'))
    $proc = Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\msiexec.exe') -ArgumentList $arguments -WorkingDirectory $work -PassThru
    try {
        if (-not $proc.WaitForExit(180000)) { throw 'Owned MSI process timed out; no retry or kill.' }
        return $proc.ExitCode
    } finally { $proc.Dispose() }
}
Write-Host "directMsiCase=$Case msiSha256=$hash"
$installExit = Invoke-Msi @('/i',('"' + $msi + '"')) (Join-Path $work 'install.log')
Write-Host "directMsiInstallExit=$installExit"
if ($installExit -ne 0) { throw 'MSI installation failed.' }
Assert-OrdinaryDirectory $appDir
if ((Get-ItemProperty -LiteralPath 'HKCU:\Software\SessionRecovery' -Name InstallDir).InstallDir.TrimEnd('\') -ine $appDir -or
    -not [DirectMsiRemovalHandle]::ProductInstalled($product) -or -not (SentinelIntact)) {
    throw 'Installed target or synthetic data identity differs.'
}
Assert-OrdinaryFile (Join-Path $appDir 'SessionRecovery.exe') 64MB
$renderObserved = $false
if ($Case -ceq 'B') {
    $renderer = Join-Path $appDir 'Studio-SessionRecovery.ps1'
    Assert-OrdinaryFile $renderer 8MB
    $renderArgs = @('-NoProfile','-STA','-ExecutionPolicy','Bypass','-File',('"' + $renderer + '"'),
        '-RenderDir',('"' + $outDir + '"'))
    $proc = Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') -ArgumentList $renderArgs -WorkingDirectory $work -PassThru -RedirectStandardOutput (Join-Path $work 'render.stdout') -RedirectStandardError (Join-Path $work 'render.stderr')
    try {
        if (-not $proc.WaitForExit(180000)) { throw 'Renderer did not exit naturally; no retry or kill.' }
        if ($proc.ExitCode -ne 0) { throw 'Renderer exited unsuccessfully.' }
    } finally { $proc.Dispose() }
    foreach ($page in @('Dashboard','Snapshots','Exclusions','Settings','Diagnostics','About')) {
        $report = Join-Path $outDir ($page + '.check.txt')
        Assert-OrdinaryFile $report 128KB
        if ((Get-Content -LiteralPath $report -Raw) -notmatch 'OK:') { throw 'Installed renderer check failed.' }
    }
    $renderObserved = $true
}
Assert-NoTasks
if (-not (SentinelIntact) -or (Get-FileHash -LiteralPath $msi -Algorithm SHA256).Hash.ToLowerInvariant() -cne $hash) {
    throw 'Evidence input changed.'
}
$ownedHandle = $null
try {
    if ($Case -ceq 'C') {
        Assert-OrdinaryDirectory $appDir
        $ownedHandle = [DirectMsiRemovalHandle]::OpenDirectory($appDir)
        if ($ownedHandle.IsInvalid -or $ownedHandle.IsClosed) { throw 'Expected owned directory handle.' }
    }
    $uninstallLog = Join-Path $work 'uninstall.log'
    $uninstallExit = Invoke-Msi @('/x',$product) $uninstallLog
    # Same bounded observation grace as the ordinary smoke. Do not reset/retry /x.
    $names = @('SessionRecovery.exe','SessionRecovery.psm1','Save-Session.ps1','Restore-Session.ps1',
        'Tray-SessionRecovery.ps1','Watch-Session.ps1','Diagnostics.ps1','RunHidden.vbs','Studio-SessionRecovery.ps1',
        'Strings.ps1','StudioTheme.ps1','StudioControls.cs','StudioControlsLoader.ps1',
        'Control-SessionRecovery.ps1','SessionRecovery.ico','README.md')
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $residue = & (Join-Path $PSScriptRoot 'Get-InstallerSmokeResidue.ps1') $appDir $names
        if ($residue -ceq 'status=absent' -or [DateTime]::UtcNow -ge $deadline) { break }
        Start-Sleep -Milliseconds 500
    } while ($true)
    $log = & (Join-Path $PSScriptRoot 'Get-InstallerSmokeRemovalLog.ps1') $uninstallLog $appDir
    $sentinelOk = SentinelIntact
    $held = ($null -ne $ownedHandle -and -not $ownedHandle.IsClosed -and -not $ownedHandle.IsInvalid)
    $productRemoved = [DirectMsiRemovalHandle]::ProductAbsent($product)
    $result = & (Join-Path $PSScriptRoot 'Get-DirectMsiRemovalVerdict.ps1') $Case $uninstallExit $residue $log $sentinelOk $renderObserved $held
    if (-not $productRemoved) { $result = 'inconclusive' }
    # Only bounded status literals/counts from the existing probes, never paths/logs.
    Write-Host "directMsiUninstallExit=$uninstallExit"
    Write-Host "directMsiResidue=$residue"
    Write-Host $log
    Write-Host "directMsiSentinelIntact=$sentinelOk directMsiRendererExited=$renderObserved directMsiOwnedHandleHeld=$held directMsiProductRemoved=$productRemoved"
    Write-Host "directMsiVerdict=$result"
    if ($result -ceq 'inconclusive') { throw 'Controlled result did not establish the required observation.' }
} finally {
    # Release only our handle, after all observations; never delete residue or retry removal.
    if ($null -ne $ownedHandle) { $ownedHandle.Dispose() }
}
