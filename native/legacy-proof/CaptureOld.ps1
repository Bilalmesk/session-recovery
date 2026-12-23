#requires -Version 5.1
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
function Check([bool]$ok,[int]$stage) { if (!$ok) { throw "W03 Failure $stage" } }
$fixtures=@()
try {
    Check ($env:SR_DISPOSABLE_DESKTOP -ceq '1' -and $env:USERNAME -cmatch '^srLab[0-9a-f]{8}$') 11
    $legacyHome=Join-Path $env:LOCALAPPDATA 'SessionRecovery'
    Check (!(Test-Path -LiteralPath $legacyHome)) 12
    $portable=$env:SR_PORTABLE_ROOT
    Check (!$([string]::IsNullOrWhiteSpace($portable)) -and $portable.StartsWith($env:TEMP+'\',[StringComparison]::OrdinalIgnoreCase)) 12
    Import-Module (Join-Path $portable 'SessionRecovery.psm1') -Force -ErrorAction Stop
    function OpenOwned([string]$name) {
        $path=Join-Path $PSScriptRoot "smoke\$name"
        $p=Start-Process -FilePath $path -PassThru
        $script:fixtures += $p
        $deadline=(Get-Date).AddSeconds(30)
        do { Start-Sleep -Milliseconds 200; $p.Refresh() } until ($p.HasExited -or $p.MainWindowHandle -ne 0 -or (Get-Date) -gt $deadline)
        Check (!$p.HasExited -and $p.MainWindowHandle -ne 0) 13
        return $path
    }
    $first=OpenOwned 'SRDesktopFixture.exe'
    $expected=@()
    foreach($mode in @('plain','gzip','encrypted')){
        $target=$first
        if($mode -eq 'gzip') { $target=OpenOwned 'SRUndoFixture.exe' }
        $config=Get-SRConfig
        $config.compressSnapshots=($mode -ne 'plain')
        $config.encryptSnapshots=($mode -eq 'encrypted')
        Save-SRConfig -Config $config
        Start-Sleep -Milliseconds 1200
        $snapshotDir=Join-Path $legacyHome 'snapshots'
        $before=@(Get-ChildItem -LiteralPath $snapshotDir -File -Filter 'session-*.json*' -ErrorAction SilentlyContinue | ForEach-Object FullName)
        $launcher=Start-Process -FilePath (Join-Path $portable 'SessionRecovery.exe') -WorkingDirectory $portable -ArgumentList '--save' -PassThru
        $done=$launcher.WaitForExit(45000)
        if(!$done){Stop-Process -Id $launcher.Id -Force}
        Check ($done -and $launcher.ExitCode -eq 0) 14
        $saved=@(Get-ChildItem -LiteralPath $snapshotDir -File -Filter 'session-*.json*' | Where-Object {$_.FullName -cnotin $before})
        Check ($saved.Count -eq 1) 14
        $path=$saved[0].FullName
        $stream=[IO.File]::OpenRead($path)
        try { $head=New-Object byte[] 5; Check ($stream.Read($head,0,5) -eq 5) 15 } finally { $stream.Dispose() }
        switch($mode){
            'plain' { Check ($head[0] -eq 123) 16 }
            'gzip' { Check ($head[0] -eq 31 -and $head[1] -eq 139) 17 }
            'encrypted' { Check ([Text.Encoding]::ASCII.GetString($head) -ceq 'SRDP1') 18 }
        }
        $snapshot=Read-SRSnapshotFile -Path $path
        Check (@($snapshot.apps | Where-Object {$_.PSObject.Properties['exe'] -and $_.exe -ieq $target}).Count -ge 1) 19
        $expected+=@{at=[DateTimeOffset]::Parse([string]$snapshot.capturedAt,[Globalization.CultureInfo]::InvariantCulture).ToString('o'); fixture=$target}
    }
    Check (@(Get-ChildItem -LiteralPath (Join-Path $legacyHome 'snapshots') -File -Filter 'session-*.json*').Count -eq 3) 20
    [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'results\expected.json'),($expected | ConvertTo-Json -Depth 3),(New-Object Text.UTF8Encoding($false)))
    Write-Output 'W03 OldPortableLauncher 3'
    Write-Output 'W03 OldWriterFormats 3'
    Write-Output 'W03 OldWriterOwnedTargets 3'
} catch {
    if($_.Exception.Message -cmatch '^W03 Failure [0-9]+$'){ Write-Output $_.Exception.Message }
    else { Write-Output ('W03 CaptureUnexpected '+$_.Exception.GetType().Name+' '+$_.InvocationInfo.ScriptLineNumber) }
    exit 1
} finally {
    foreach($p in $fixtures){
        if(!$p.HasExited){ $null=$p.CloseMainWindow(); if(!$p.WaitForExit(10000)){ Stop-Process -Id $p.Id -Force } }
    }
}
