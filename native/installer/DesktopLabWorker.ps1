#requires -Version 7.4
param([string]$Expected,[string]$Inventory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$PSNativeCommandUseErrorActionPreference = $true
$log = Join-Path $PSScriptRoot 'results\stages.txt'
function Stage([string]$Value) { Add-Content -LiteralPath $log -Value $Value }
function Check([bool]$Value, [string]$Reason) { if (-not $Value) { Stage "FAIL $Reason"; exit 1 } }
function Digest([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }
# Read only closed-vocabulary output from the helper. Only the four exact success
# rows in order, with exit zero, admit the installer workflow to the next step.
function Confirm-StartupSeedReceipt([object[]]$Lines,[int]$ExitCode) {
    $expected=@('W02 StartupScope 1','W02 StartupLogonAdmission 1','W02 StartupEventsBounded 1','W02 StartupSeed 1')
    $gates=@('Process','TokenOpen','TokenOwner','TokenStatsRead','TokenStatsSize','TokenPrimary','TokenAuthId',
        'TokenSessionRead','TokenSession','LsaQuery','LsaBuffer','LsaSize','LsaId','LsaType','LsaSession',
        'LsaSid','LsaSidSize','LsaOwner','LsaTime','ReaderAvailable','ReaderAgrees','Freshness')
    $allowed=$expected+@('W02 StartupLogonAdmission 0','W02 StartupSeed 0')+@($gates | ForEach-Object {"W02 StartupLogonFailure$_ 0"})
    $ok=$ExitCode -eq 0 -and $Lines.Count -eq $expected.Count
    for($i=0;$i -lt $Lines.Count;$i++){
        $index=if($Lines[$i] -is [string]){[Array]::IndexOf($allowed,$Lines[$i])}else{-1}
        if($index -ge 0){Stage $allowed[$index]}
        if($index -ne $i -or $i -ge $expected.Count){$ok=$false}
    }
    return $ok
}
# Inno's second phase retires its first-phase process before deleting the original uninstaller
# and retrying directory removal. Observe that already-running cleanup for at most 30 seconds.
# Do not retry the uninstall or delete anything. The callers still verify exact absence.
function Wait-DesktopLabRemoval {
    param([string]$Path,
        [scriptblock]$Probe = { param($Candidate) Test-Path -LiteralPath $Candidate },
        [scriptblock]$Pause = { param($Milliseconds) Start-Sleep -Milliseconds $Milliseconds },
        [scriptblock]$ElapsedMilliseconds)
    if ($null -eq $ElapsedMilliseconds) {
        $timer=[Diagnostics.Stopwatch]::StartNew()
        $ElapsedMilliseconds={ $timer.ElapsedMilliseconds }.GetNewClosure()
    }
    while ($true) {
        if ((& $ElapsedMilliseconds) -gt 30000) { return $false }
        if (!(& $Probe $Path)) { return ((& $ElapsedMilliseconds) -le 30000) }
        $remaining=30000-(& $ElapsedMilliseconds)
        if ($remaining -le 0) { return $false }
        $null=& $Pause ([Math]::Min(250,$remaining))
    }
}
try {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    Check ($identity.Name -match '\\srLab[0-9a-f]{8}$' -and -not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) 'token'
    Check ([Environment]::UserInteractive -and [Diagnostics.Process]::GetCurrentProcess().SessionId -gt 0) 'desktop'
    # Bind all known folders to the loaded test account, not the parent runner.
    $sid = $identity.User.Value
    $key = "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid"
    $userRoot = Get-ItemPropertyValue -LiteralPath $key -Name ProfileImagePath
    Check ((Split-Path -Leaf $userRoot) -like "$([Environment]::UserName)*" -and
           (Test-Path -LiteralPath "Registry::HKEY_USERS\$sid")) 'account profile registration'
    $env:USERPROFILE = $userRoot
    $env:USERNAME = [Environment]::UserName
    $env:HOME = $userRoot
    $env:APPDATA = Join-Path $userRoot 'AppData\Roaming'
    $env:LOCALAPPDATA = Join-Path $userRoot 'AppData\Local'
    $env:DOTNET_ROOT = $env:DOTNET_ROOT_X64 = Join-Path $env:ProgramFiles 'dotnet'
    $local = [Environment]::GetFolderPath('LocalApplicationData', 'Create')
    Check ($local -ieq $env:LOCALAPPDATA) 'known folder mismatch'
    Check ($local -like "*\$([Environment]::UserName)*\AppData\Local") 'profile'
    $env:LOCALAPPDATA = $local
    $env:TEMP = $env:TMP = Join-Path $local 'Temp'
    [void][IO.Directory]::CreateDirectory($env:TEMP)
    $env:SR_DISPOSABLE_DESKTOP = '1'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    Stage 'standard user profile verified'
    $setup = Join-Path $PSScriptRoot 'Setup.exe'
    $harness = Join-Path $PSScriptRoot 'smoke\SessionRecovery.Preview.Smoke.exe'
    $manifest = Join-Path $PSScriptRoot 'manifest.json'
    Check ((Digest $manifest) -eq $Inventory) 'manifest'
    $inventoryRecord = Get-Content -Raw -LiteralPath $manifest | ConvertFrom-Json -AsHashtable
    $files = $inventoryRecord.files
    $env:SR_TEST_REVISION = $inventoryRecord.revision.Substring(0,12)
    $app = Join-Path $local 'Bilalmesk\Session Recovery Studio 5.3'
    $data = Join-Path $local 'Bilalmesk\Session Recovery Studio 5.3 Data'
    $exe = Join-Path $app 'SessionRecovery.DesktopTest.exe'
    $reg = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{91B04669-8D8C-4436-BCDE-A5E12F192866}_is1'
    function StartupValue {
        [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run','Bilalmesk.SessionRecovery.Studio53',$null)
    }
    if((Get-Content -LiteralPath (Join-Path $env:ProgramFiles 'StudioBrowserFixture\target.txt') -Raw).Trim() -ceq 'StudioThumbnails') {
        Check ((Digest $setup) -eq $Expected -and !(Test-Path -LiteralPath $app) -and !(Test-Path -LiteralPath $data)) 'thumbnail fresh installer'
        $loader=Start-Process -FilePath $setup -ArgumentList '/LANG=en','/NORESTART','/SP-','/VERYSILENT','/SUPPRESSMSGBOXES' -PassThru
        Check ($loader.WaitForExit(120000) -and $loader.ExitCode -eq 0) 'thumbnail setup'
        foreach($item in $files.GetEnumerator()){Check ((Digest (Join-Path $app $item.Key)) -eq $item.Value) 'thumbnail payload'}
        $env:SR_LAB_THUMBNAILS='1'
        $env:SR_LAB_BROWSER='Chromium'
        # Other independently verified standard-user scenarios may leave a
        # restored browser visible in this Windows session. A user-specific
        # copy of the same pinned browser runtime gives this actor its own
        # executable identity as well as its own profile; never close another
        # scenario's restored window to make a cleanup test pass.
        $fixtureBrowsers=Join-Path $env:ProgramFiles 'StudioBrowserFixture\browsers'
        $fixtureExe=(Get-ChildItem -LiteralPath $fixtureBrowsers -Filter chrome.exe -File -Recurse | Select-Object -First 1).FullName
        $env:PLAYWRIGHT_BROWSERS_PATH=Join-Path $env:TEMP 'StudioThumbnailBrowsers'
        Check (!(Test-Path -LiteralPath $env:PLAYWRIGHT_BROWSERS_PATH)) 'fresh thumbnail browser runtime'
        Copy-Item -LiteralPath $fixtureBrowsers -Destination $env:PLAYWRIGHT_BROWSERS_PATH -Recurse
        $env:SR_TEST_BROWSER=(Get-ChildItem -LiteralPath $env:PLAYWRIGHT_BROWSERS_PATH -Filter chrome.exe -File -Recurse | Select-Object -First 1).FullName
        Check ($env:SR_TEST_BROWSER -ine $fixtureExe -and (Digest $env:SR_TEST_BROWSER) -eq (Digest $fixtureExe)) 'thumbnail browser executable identity'
        Stage 'W02 ThumbnailBrowserRuntimeVerified 1'
        $env:SR_BROWSER_RESULTS=Join-Path $PSScriptRoot 'results'
        $env:GITHUB_ACTIONS='true'
        $studio=Start-Process -FilePath $exe -PassThru
        @($studio.Id) | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'results\expected-starts.txt') -Encoding ascii
        & $harness --desktop-home $studio.Id 2>&1 | ForEach-Object {if($_ -match '^W0[12] [a-zA-Z]+ [0-9]+$') { Stage $_ }}
        Check ($LASTEXITCODE -eq 0 -and $studio.WaitForExit(15000)) 'thumbnail installed UI'
        $records=@(Get-ChildItem -LiteralPath (Join-Path $data 'Local Captures') -Filter 'capture-*.srse' -File)
        Check ($records.Count -eq 4) 'thumbnail capture count'
        $retained=@{}
        foreach($record in $records){$retained[$record.FullName]=Digest $record.FullName}
        $remove=(Get-ItemPropertyValue -LiteralPath $reg -Name UninstallString).Trim('"')
        Check ($remove -ieq (Join-Path $app 'unins000.exe')) 'thumbnail uninstaller'
        $uninstaller=Start-Process -FilePath $remove -ArgumentList '/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES' -PassThru
        Check ($uninstaller.WaitForExit(90000) -and $uninstaller.ExitCode -eq 0) 'thumbnail uninstall'
        foreach($record in $retained.Keys){Check ((Digest $record) -eq $retained[$record]) 'thumbnail capture retained'}
        Stage 'complete'
        exit 0
    }
    $targetScenario=(Get-Content -LiteralPath (Join-Path $env:ProgramFiles 'StudioBrowserFixture\target.txt') -Raw).Trim()
    if($targetScenario -cin @('StudioStartupOfferReviewEn','StudioStartupOfferSkipAr','StudioStartupOfferReplaceEn',
        'StudioStartupOfferRemoveAr','StudioStartupOfferCloseEn','StudioStartupOfferDamagedAr')) {
        Check ((Digest $setup) -eq $Expected -and !(Test-Path -LiteralPath $app) -and !(Test-Path -LiteralPath $data) -and
            !(Test-Path -LiteralPath $reg) -and $null -eq (StartupValue)) 'startup offer fresh installer'
        $loader=Start-Process -FilePath $setup -ArgumentList '/LANG=en','/NORESTART','/SP-','/VERYSILENT','/SUPPRESSMSGBOXES' -PassThru
        Check ($loader.WaitForExit(120000) -and $loader.ExitCode -eq 0) 'startup offer setup'
        foreach($item in $files.GetEnumerator()){Check ((Digest (Join-Path $app $item.Key)) -eq $item.Value) 'startup offer payload'}
        Check (!(Test-Path -LiteralPath $data) -and $null -eq (StartupValue)) 'startup offer untouched profile'
        $env:SR_LAB_STARTUP_OFFER=$targetScenario.Substring('StudioStartupOffer'.Length)
        $seeder=Join-Path $PSScriptRoot 'contracts\SessionRecovery.Contracts.exe'
        $nativePref=$PSNativeCommandUseErrorActionPreference
        try {
            $PSNativeCommandUseErrorActionPreference=$false
            $seedReceipt=@(& $seeder --desktop-startup-seed 2>&1)
            $seedExit=$LASTEXITCODE
        } finally { $PSNativeCommandUseErrorActionPreference=$nativePref }
        Check (Confirm-StartupSeedReceipt $seedReceipt $seedExit) 'startup offer real logon and seed'
        # Only the exact installed command in this newly created user hive.
        # The test invokes the command, not a Windows sign-in or logon replay.
        $run='HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
        $command='"'+$exe+'" --sign-in'
        Check ($null -eq (StartupValue) -and $command.Length -le 260 -and (Test-Path -LiteralPath $exe -PathType Leaf)) 'startup offer Run fixture absent'
        if(!(Test-Path -LiteralPath $run)){New-Item -Path $run | Out-Null}
        New-ItemProperty -LiteralPath $run -Name 'Bilalmesk.SessionRecovery.Studio53' -Value $command -PropertyType String | Out-Null
        Check ((StartupValue) -ceq $command) 'startup offer Run fixture readback'
        Stage 'W02 StartupRunFixture 1'
        $records=Join-Path $data 'Local Captures'
        $prefs=Join-Path $data 'Preferences'
        $captures=@(Get-ChildItem -LiteralPath $records -File -Force -Filter 'capture-*.srse')
        $preferences=@(Get-ChildItem -LiteralPath $prefs -File -Force)
        $expectedCount=if($targetScenario -ceq 'StudioStartupOfferDamagedAr'){5}else{6}
        Check ($captures.Count -eq $expectedCount -and $preferences.Count -eq 2) 'startup offer exact synthetic records'
        $retained=@{}
        foreach($file in @($captures)+@($preferences)){
            Check (!$file.PSIsContainer -and !$file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -and $file.Length -gt 0) 'startup offer ordinary evidence'
            $retained[$file.FullName]=Digest $file.FullName
        }
        $studio=Start-Process -FilePath $exe -ArgumentList '--sign-in' -PassThru
        @($studio.Id) | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'results\expected-starts.txt') -Encoding ascii
        $allowedStartup=@('W02 StartupStudioLogonMatched 1','W02 StartupBoundaries 1','W02 StartupVisiblePrompt 1',
            'W02 StartupReviewed 1','W02 StartupSkipped 1','W02 StartupOwnerClosing 1','W02 StartupOwnerClosed 1',
            'W02 StartupChangedWhileVisible 1','W02 StartupRejected 1','W02 StartupDamaged 1','W02 StartupEventsStable 1','W02 StartupMarkerRetained 1','W02 StartupNoLaunch 1','W02 StartupProbe 0')
        & $harness --desktop-startup-offer $studio.Id 2>&1 | ForEach-Object {if($_ -cin $allowedStartup){Stage $_}}
        Check ($LASTEXITCODE -eq 0 -and $studio.WaitForExit(15000) -and $studio.ExitCode -eq 0) 'startup offer installed UI and exact owner exit'
        function StartupRetention {
            $archived=Join-Path $records 'Archive'
            $active=@(Get-ChildItem -LiteralPath $records -File -Force -Filter 'capture-*.srse')
            $archive=@()
            if(Test-Path -LiteralPath $archived){
                Check (!(Get-Item -LiteralPath $archived).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) 'startup offer ordinary archive'
                $archive=@(Get-ChildItem -LiteralPath $archived -File -Force -Filter 'capture-*.srse')
            }
            $archivedCount=if($targetScenario -ceq 'StudioStartupOfferRemoveAr'){1}else{0}
            Check ($archive.Count -eq $archivedCount -and $active.Count -eq $expectedCount-$archivedCount -and
                @(Get-ChildItem -LiteralPath $prefs -File -Force).Count -eq 2) 'startup offer durable count'
            foreach($old in $retained.Keys){
                $path=$old
                if(!(Test-Path -LiteralPath $path) -and $archivedCount -eq 1 -and (Split-Path -Parent $old) -ieq $records){
                    $path=Join-Path $archived (Split-Path -Leaf $old)
                }
                $file=Get-Item -LiteralPath $path
                Check (!$file.PSIsContainer -and !$file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -and
                    (Digest $path) -eq $retained[$old]) 'startup offer capture retained or startup offer preference retained'
            }
            foreach($published in (Join-Path $data 'Restore Requests'),(Join-Path $records 'Outcomes')){
                if(Test-Path -LiteralPath $published){
                    $directory=Get-Item -LiteralPath $published
                    Check ($directory.PSIsContainer -and !$directory.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) 'startup offer ordinary restore root'
                    Check (@(Get-ChildItem -LiteralPath $published -Force).Count -eq 0) 'startup offer no publication'
                }
            }
        }
        StartupRetention
        $recovery='HKCU:\Software\Bilalmesk\Session Recovery Studio 5.3\Recovery'
        $markerValues=@{}
        foreach($name in 'Studio','Protection','Reviewed'){
            $value=Get-ItemPropertyValue -LiteralPath $recovery -Name $name
            Check ($value -is [long] -and $value -ge 0) 'startup offer marker type'
            $markerValues[$name]=$value
        }
        Check ((StartupValue) -ceq $command) 'startup offer exact owned fixture retained until uninstall'
        $remove=(Get-ItemPropertyValue -LiteralPath $reg -Name UninstallString).Trim('"')
        Check ($remove -ieq (Join-Path $app 'unins000.exe')) 'startup offer uninstaller'
        $uninstaller=Start-Process -FilePath $remove -ArgumentList '/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES' -PassThru
        Check ($uninstaller.WaitForExit(90000) -and $uninstaller.ExitCode -eq 0) 'startup offer uninstall'
        Check (Wait-DesktopLabRemoval $app) 'startup offer removal deadline'
        Check (!(Test-Path -LiteralPath $app) -and !(Test-Path -LiteralPath $exe) -and !(Test-Path -LiteralPath $reg) -and $null -eq (StartupValue)) 'startup offer removed'
        StartupRetention
        foreach($name in $markerValues.Keys){
            $value=Get-ItemPropertyValue -LiteralPath $recovery -Name $name
            Check ($value -is [long] -and $value -eq $markerValues[$name]) 'startup offer marker retained through uninstall'
        }
        Check ((Digest $setup) -eq $Expected) 'startup offer unchanged setup'
        Stage 'W02 StartupRetained 1'
        Stage 'complete'
        exit 0
    }
    if($targetScenario -cin @('StudioPreviewDepartureEn','StudioPreviewDepartureAr')) {
        Check ((Digest $setup) -eq $Expected -and !(Test-Path -LiteralPath $app) -and !(Test-Path -LiteralPath $data) -and !(Test-Path -LiteralPath $reg) -and $null -eq (StartupValue)) 'preview departure fresh installer'
        $loader=Start-Process -FilePath $setup -ArgumentList '/LANG=en','/NORESTART','/SP-','/VERYSILENT','/SUPPRESSMSGBOXES' -PassThru
        Check ($loader.WaitForExit(120000) -and $loader.ExitCode -eq 0) 'preview departure setup'
        foreach($item in $files.GetEnumerator()){Check ((Digest (Join-Path $app $item.Key)) -eq $item.Value) 'preview departure payload'}
        Check (!(Test-Path -LiteralPath $data) -and $null -eq (StartupValue)) 'preview departure untouched profile'
        $env:SR_LAB_PREVIEW_DEPARTURE=if($targetScenario -ceq 'StudioPreviewDepartureEn'){'en'}else{'ar'}
        $language=if($env:SR_LAB_PREVIEW_DEPARTURE -ceq 'en'){1}else{2}
        Stage "W02 PreviewLanguage $language"
        $seed=@(& $harness --desktop-preview-seed 2>&1)
        Check ($LASTEXITCODE -eq 0 -and @($seed | Where-Object {$_ -ceq 'W02 PreviewSeed 1'}).Count -eq 1) 'preview departure seed'
        Stage 'W02 PreviewSeed 1'
        $prefs=Join-Path $data 'Preferences'
        $seedFile=Join-Path $prefs 'preferences-0001.srp'
        Check ((Test-Path -LiteralPath $seedFile -PathType Leaf) -and @((Get-ChildItem -LiteralPath $prefs -File -Force)).Count -eq 1) 'preview departure exact seed revision'
        $seedHash=Digest $seedFile
        $studio=Start-Process -FilePath $exe -PassThru
        @($studio.Id) | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'results\expected-starts.txt') -Encoding ascii
        $allowedPreview=@('W02 PreviewKeep 1','W02 PreviewSave 1','W02 PreviewDiscard 1','W02 PreviewNoChange 1',
            'W02 PreviewReverted 1','W02 PreviewBusy 1','W02 PreviewStale 1','W02 PreviewNoLaunch 1','W02 PreviewDisplay 1')
        $allowedPreview+=@('W02 PreviewBaseline 1','W02 PreviewDisplayReady 1','W02 PreviewInitialSidebar 1',
            'W02 PreviewInitialPattern 1','W02 PreviewInitialActivate 1','W02 PreviewInitialEditor 1')
        $allowedPreview+=@(1..11 | ForEach-Object {"W02 PreviewStep $_"})
        & $harness --desktop-home $studio.Id 2>&1 | ForEach-Object {if($_ -cin $allowedPreview){Stage $_}}
        Check ($LASTEXITCODE -eq 0 -and $studio.WaitForExit(15000)) 'preview departure installed UI'
        Check ((Digest $seedFile) -eq $seedHash -and $null -eq (StartupValue)) 'preview departure initial preference retained and no startup'
        $saved=@(Get-ChildItem -LiteralPath $prefs -File -Force)
        Check ($saved.Count -eq 4) 'preview departure exact revision count'
        $retained=@{}
        foreach($n in 1..4){
            $path=Join-Path $prefs ('preferences-{0:D4}.srp' -f $n)
            $file=Get-Item -LiteralPath $path
            Check (!$file.PSIsContainer -and !$file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -and $file.Length -gt 0) 'preview departure ordinary preference'
            $retained[$path]=Digest $path
        }
        $records=Join-Path $data 'Local Captures'
        function PreviewNoCaptures([string]$directory) {
            if(!(Test-Path -LiteralPath $directory)){return}
            $recordRoot=Get-Item -LiteralPath $directory
            Check ($recordRoot.PSIsContainer -and !$recordRoot.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) 'preview departure ordinary capture root'
            Check (@(Get-ChildItem -LiteralPath $directory -File -Force -Filter 'capture-*.srse').Count -eq 0) 'preview departure no captures'
        }
        PreviewNoCaptures $records
        PreviewNoCaptures (Join-Path $records 'Archive')
        function PreviewNoRestore {
            foreach($published in (Join-Path $data 'Restore Requests'),(Join-Path $records 'Outcomes')){
                if(Test-Path -LiteralPath $published){
                    $directory=Get-Item -LiteralPath $published
                    Check ($directory.PSIsContainer -and !$directory.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) 'preview departure ordinary restore root'
                    Check (@(Get-ChildItem -LiteralPath $published -Force).Count -eq 0) 'preview departure no restore publication'
                }
            }
        }
        PreviewNoRestore
        $remove=(Get-ItemPropertyValue -LiteralPath $reg -Name UninstallString).Trim('"')
        Check ($remove -ieq (Join-Path $app 'unins000.exe')) 'preview departure uninstaller'
        $uninstaller=Start-Process -FilePath $remove -ArgumentList '/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES' -PassThru
        Check ($uninstaller.WaitForExit(90000) -and $uninstaller.ExitCode -eq 0) 'preview departure uninstall'
        Check (Wait-DesktopLabRemoval $app) 'preview departure removal deadline'
        Check (!(Test-Path -LiteralPath $app) -and !(Test-Path -LiteralPath $exe) -and !(Test-Path -LiteralPath $reg) -and $null -eq (StartupValue)) 'preview departure removed and no sign-in registration'
        foreach($file in $retained.Keys){Check ((Digest $file) -eq $retained[$file]) 'preview departure preference retained'}
        Check (@(Get-ChildItem -LiteralPath $prefs -File -Force).Count -eq 4) 'preview departure retained revision count'
        PreviewNoCaptures $records
        PreviewNoCaptures (Join-Path $records 'Archive')
        PreviewNoRestore
        Check ((Digest $setup) -eq $Expected) 'preview departure unchanged setup'
        Stage 'W02 PreviewRetained 1'
        Stage 'complete'
        exit 0
    }
    if((Get-Content -LiteralPath (Join-Path $env:ProgramFiles 'StudioBrowserFixture\target.txt') -Raw).Trim() -ceq 'StudioCaptureStorage') {
        Check ((Digest $setup) -eq $Expected -and !(Test-Path -LiteralPath $app) -and !(Test-Path -LiteralPath $data) -and !(Test-Path -LiteralPath $reg)) 'storage fresh installer'
        $loader=Start-Process -FilePath $setup -ArgumentList '/LANG=en','/NORESTART','/SP-','/VERYSILENT','/SUPPRESSMSGBOXES' -PassThru
        Check ($loader.WaitForExit(120000) -and $loader.ExitCode -eq 0) 'storage setup'
        foreach($item in $files.GetEnumerator()){Check ((Digest (Join-Path $app $item.Key)) -eq $item.Value) 'storage payload'}
        $env:SR_LAB_CAPTURE_STORAGE='1'
        $studio=Start-Process -FilePath $exe -PassThru
        @($studio.Id) | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'results\expected-starts.txt') -Encoding ascii
        & $harness --desktop-home $studio.Id 2>&1 | ForEach-Object {if($_ -match '^W02 [a-zA-Z]+ [0-9]+$') {Stage $_}}
        Check ($LASTEXITCODE -eq 0 -and $studio.WaitForExit(15000)) 'storage installed UI'
        $records=Join-Path $data 'Local Captures'
        $captures=@(Get-ChildItem -LiteralPath $records -Filter 'capture-*.srse' -File)
        $archived=@(Get-ChildItem -LiteralPath (Join-Path $records 'Archive') -Filter 'capture-*.srse' -File)
        $unrelated=Get-Item -LiteralPath (Join-Path $records 'scope-sentinel.bin')
        Check ($captures.Count -eq 2 -and $archived.Count -eq 1 -and $unrelated.Length -eq 16384) 'storage exact durable counts'
        foreach($published in (Join-Path $data 'Restore Requests'),(Join-Path $records 'Outcomes')){
            if(Test-Path -LiteralPath $published){Check (@(Get-ChildItem -LiteralPath $published -Force).Count -eq 0) 'unexpected storage restore publication'}
        }
        $retained=@{}
        foreach($record in @($captures)+@($archived)+@($unrelated)){
            Check (!$record.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -and $record.Length -gt 0) 'storage ordinary evidence'
            $retained[$record.FullName]=Digest $record.FullName
        }
        $remove=(Get-ItemPropertyValue -LiteralPath $reg -Name UninstallString).Trim('"')
        Check ($remove -ieq (Join-Path $app 'unins000.exe')) 'storage uninstaller'
        $uninstaller=Start-Process -FilePath $remove -ArgumentList '/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES' -PassThru
        Check ($uninstaller.WaitForExit(90000) -and $uninstaller.ExitCode -eq 0) 'storage uninstall'
        Check (Wait-DesktopLabRemoval $app) 'storage removal deadline'
        $appExists=Test-Path -LiteralPath $app
        $exeExists=Test-Path -LiteralPath $exe
        $registrationExists=Test-Path -LiteralPath $reg
        Check (!$appExists -and !$exeExists -and !$registrationExists -and $null -eq (StartupValue)) 'storage removed and no sign-in registration'
        foreach($file in $retained.Keys){Check ((Digest $file) -eq $retained[$file]) 'storage evidence retained'}
        Check ((Digest $setup) -eq $Expected) 'storage unchanged setup'
        Stage 'W02 StorageRetained 1'
        Stage 'complete'
        exit 0
    }
    if((Get-Content -LiteralPath (Join-Path $env:ProgramFiles 'StudioBrowserFixture\target.txt') -Raw).Trim() -ceq 'StudioUndoReceipt') {
        Check ((Digest $setup) -eq $Expected -and !(Test-Path -LiteralPath $app) -and !(Test-Path -LiteralPath $data) -and !(Test-Path -LiteralPath $reg)) 'undo fresh installer'
        $loader=Start-Process -FilePath $setup -ArgumentList '/LANG=en','/NORESTART','/SP-','/VERYSILENT','/SUPPRESSMSGBOXES' -PassThru
        Check ($loader.WaitForExit(120000) -and $loader.ExitCode -eq 0) 'undo setup'
        foreach($item in $files.GetEnumerator()){Check ((Digest (Join-Path $app $item.Key)) -eq $item.Value) 'undo payload'}
        $env:SR_LAB_UNDO_RECEIPT='1'
        $studio=Start-Process -FilePath $exe -PassThru
        @($studio.Id) | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'results\expected-starts.txt') -Encoding ascii
        & $harness --desktop-home $studio.Id 2>&1 | ForEach-Object {if($_ -match '^W02 [a-zA-Z]+ [0-9]+$') {Stage $_}}
        Check ($LASTEXITCODE -eq 0 -and $studio.WaitForExit(15000)) 'undo installed UI'
        $records=Join-Path $data 'Local Captures'
        $captures=@(Get-ChildItem -LiteralPath $records -Filter 'capture-*.srse' -File)
        $prefs=@(Get-ChildItem -LiteralPath (Join-Path $data 'Preferences') -Filter 'preferences-*.srp' -File)
        $outcomes=@(Get-ChildItem -LiteralPath (Join-Path $records 'Outcomes') -Filter 'result-*.sro' -File)
        $journal=Join-Path $data 'Restore Requests'
        $intent=@(Get-ChildItem -LiteralPath $journal -Filter '*.intent.json' -File)
        $accepted=@(Get-ChildItem -LiteralPath $journal -Filter '*.accepted.json' -File)
        Check ($captures.Count -eq 2 -and $prefs.Count -eq 3 -and $outcomes.Count -eq 1 -and $intent.Count -eq 1 -and $accepted.Count -eq 1) 'undo exact durable counts'
        $retained=@{}
        foreach($record in @($captures)+@($prefs)+@($outcomes)+@($intent)+@($accepted)){
            Check (!$record.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -and $record.Length -gt 0) 'undo ordinary evidence'
            $retained[$record.FullName]=Digest $record.FullName
        }
        $remove=(Get-ItemPropertyValue -LiteralPath $reg -Name UninstallString).Trim('"')
        Check ($remove -ieq (Join-Path $app 'unins000.exe')) 'undo uninstaller'
        $uninstaller=Start-Process -FilePath $remove -ArgumentList '/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES' -PassThru
        Check ($uninstaller.WaitForExit(90000) -and $uninstaller.ExitCode -eq 0) 'undo uninstall'
        Check (Wait-DesktopLabRemoval $app) 'undo removal deadline'
        $appExists=Test-Path -LiteralPath $app
        $exeExists=Test-Path -LiteralPath $exe
        $registrationExists=Test-Path -LiteralPath $reg
        Check (!$appExists -and !$exeExists -and !$registrationExists -and $null -eq (StartupValue)) 'undo removed and no sign-in registration'
        foreach($file in $retained.Keys){Check ((Digest $file) -eq $retained[$file]) 'undo evidence retained'}
        Check ((Digest $setup) -eq $Expected) 'undo unchanged setup'
        Stage 'W02 UndoRetained 1'
        Stage 'complete'
        exit 0
    }
    if((Get-Content -LiteralPath (Join-Path $env:ProgramFiles 'StudioBrowserFixture\target.txt') -Raw).Trim() -ceq 'StudioDrill') {
        Check ((Digest $setup) -eq $Expected -and !(Test-Path -LiteralPath $app) -and !(Test-Path -LiteralPath $data)) 'drill fresh installer'
        $loader=Start-Process -FilePath $setup -ArgumentList '/LANG=en','/NORESTART','/SP-','/VERYSILENT','/SUPPRESSMSGBOXES' -PassThru
        Check ($loader.WaitForExit(120000) -and $loader.ExitCode -eq 0) 'drill setup'
        foreach($item in $files.GetEnumerator()){Check ((Digest (Join-Path $app $item.Key)) -eq $item.Value) 'drill payload'}
        $env:SR_LAB_DRILL='1'
        $studio=Start-Process -FilePath $exe -PassThru
        @($studio.Id) | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'results\expected-starts.txt') -Encoding ascii
        & $harness --desktop-home $studio.Id 2>&1 | ForEach-Object {if($_ -match '^W0[12] [a-zA-Z]+ [0-9]+$') { Stage $_ }}
        Check ($LASTEXITCODE -eq 0 -and $studio.WaitForExit(15000)) 'drill installed UI'
        $records=@(Get-ChildItem -LiteralPath (Join-Path $data 'Local Captures') -Filter 'capture-*.srse' -File)
        Check ($records.Count -eq 1) 'drill capture count'
        $record=$records[0].FullName
        $before=Digest $record
        foreach($folder in (Join-Path $data 'Restore Requests'),(Join-Path $data 'Local Captures\Outcomes')) {
            if(Test-Path -LiteralPath $folder){Check (@(Get-ChildItem -LiteralPath $folder -File -Recurse -Force).Count -eq 0) 'unexpected drill publication'}
        }
        $remove=(Get-ItemPropertyValue -LiteralPath $reg -Name UninstallString).Trim('"')
        Check ($remove -ieq (Join-Path $app 'unins000.exe')) 'drill uninstaller'
        $uninstaller=Start-Process -FilePath $remove -ArgumentList '/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES' -PassThru
        Check ($uninstaller.WaitForExit(90000) -and $uninstaller.ExitCode -eq 0) 'drill uninstall'
        $removedByDeadline=Wait-DesktopLabRemoval $app
        # Keep the cleanup gate fail-closed, but identify which exact assertion failed.
        $captureExists=Test-Path -LiteralPath $record -PathType Leaf
        $captureHashReadable=$false
        $captureHashMatches=$false
        if($captureExists) {
            try {
                $captureHashMatches=(Digest $record) -eq $before
                $captureHashReadable=$true
            } catch {
                $captureHashReadable=$false
            }
        }
        $appExists=Test-Path -LiteralPath $app
        $exeExists=Test-Path -LiteralPath $exe -PathType Leaf
        $registrationExists=Test-Path -LiteralPath $reg
        Stage "W02 DrillCaptureExists $([int]$captureExists)"
        Stage "W02 DrillCaptureHashReadable $([int]$captureHashReadable)"
        Stage "W02 DrillCaptureHashMatches $([int]$captureHashMatches)"
        Stage "W02 DrillAppExists $([int]$appExists)"
        Stage "W02 DrillExeExists $([int]$exeExists)"
        Stage "W02 DrillRegistrationExists $([int]$registrationExists)"
        Check $removedByDeadline 'drill application removal deadline'
        Check ($captureExists -and $captureHashReadable -and $captureHashMatches -and !$appExists -and !$exeExists -and !$registrationExists) 'drill capture retained and application removed'
        Stage 'complete'
        exit 0
    }
    if((Get-Content -LiteralPath (Join-Path $env:ProgramFiles 'StudioBrowserFixture\target.txt') -Raw).Trim() -ceq 'StudioLayout') {
        Check ((Digest $setup) -eq $Expected -and !(Test-Path -LiteralPath $app) -and !(Test-Path -LiteralPath $data)) 'layout fresh installer'
        $loader=Start-Process -FilePath $setup -ArgumentList '/LANG=en','/NORESTART','/SP-','/VERYSILENT','/SUPPRESSMSGBOXES' -PassThru
        Check ($loader.WaitForExit(120000) -and $loader.ExitCode -eq 0) 'layout setup'
        foreach($item in $files.GetEnumerator()){Check ((Digest (Join-Path $app $item.Key)) -eq $item.Value) 'layout payload'}
        $env:SR_LAB_LAYOUT='1'
        $studio=Start-Process -FilePath $exe -PassThru
        @($studio.Id) | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'results\expected-starts.txt') -Encoding ascii
        & $harness --desktop-home $studio.Id 2>&1 | ForEach-Object {if($_ -match '^W0[12] [a-zA-Z]+ [0-9]+$') { Stage $_ }}
        Check ($LASTEXITCODE -eq 0 -and $studio.WaitForExit(15000)) 'layout installed UI'
        $records=@(Get-ChildItem -LiteralPath (Join-Path $data 'Local Captures') -Filter 'capture-*.srse' -File)
        Check ($records.Count -eq 1) 'layout capture count'
        $record=$records[0].FullName
        $before=Digest $record
        $remove=(Get-ItemPropertyValue -LiteralPath $reg -Name UninstallString).Trim('"')
        Check ($remove -ieq (Join-Path $app 'unins000.exe')) 'layout uninstaller'
        $uninstaller=Start-Process -FilePath $remove -ArgumentList '/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES' -PassThru
        Check ($uninstaller.WaitForExit(90000) -and $uninstaller.ExitCode -eq 0) 'layout uninstall'
        Check ((Digest $record) -eq $before) 'layout capture retained'
        Stage 'complete'
        exit 0
    }
    if((Get-Content -LiteralPath (Join-Path $env:ProgramFiles 'StudioBrowserFixture\target.txt') -Raw).Trim() -ceq 'PublisherApps') {
        Check ((Digest $setup) -eq $Expected -and !(Test-Path -LiteralPath $app)) 'publisher fresh installer'
        $loader=Start-Process -FilePath $setup -ArgumentList '/LANG=en','/NORESTART','/SP-','/VERYSILENT','/SUPPRESSMSGBOXES' -PassThru
        Check ($loader.WaitForExit(120000) -and $loader.ExitCode -eq 0) 'publisher setup'
        foreach($item in $files.GetEnumerator()){Check ((Digest (Join-Path $app $item.Key)) -eq $item.Value) 'publisher payload'}
        $env:SR_LAB_APPS='1'
$source=Join-Path $env:ProgramFiles 'StudioAppFixtures'
$rust=Join-Path $local 'rustyfiles'
$open=Join-Path $local 'Programs\ai.opencode.desktop'
Copy-Item -LiteralPath "$source\rust" -Destination $rust -Recurse
New-Item -Type Directory -Path $open -Force | Out-Null
Copy-Item -LiteralPath "$source\open\OpenCode.exe" -Destination "$open\opencode-desktop.exe"
Copy-Item -LiteralPath "$source\open\opencode-cli.exe" -Destination $open
$env:SR_REAL_RUST=Join-Path $rust 'current\rustyfiles.exe'
$env:SR_REAL_OPEN=Join-Path $open 'opencode-desktop.exe'
Stage 'Real app targets 1 RustyFiles 2 OpenCode. Registered package verified separately.'

        $studio=Start-Process -FilePath $exe -PassThru
        # Child WebView processes can inherit a PowerShell pipeline handle.
        # Wait on the harness process itself and validate both exit and evidence.
        $trace=Join-Path $PSScriptRoot 'results\publisher.txt'
        $probe=Start-Process -FilePath $harness -ArgumentList '--desktop-home',$studio.Id -PassThru
        $done=$probe.WaitForExit(240000)
        Get-Content -LiteralPath $trace | ForEach-Object { if($_ -match '^W0[12] [a-zA-Z]+ [0-9]+$') { Stage $_ } }
        Check ($done -and $probe.ExitCode -eq 0 -and $studio.WaitForExit(15000)) 'publisher restore UI'
        Stage 'Publisher Studio exited'
        $remove=(Get-ItemPropertyValue -LiteralPath $reg -Name UninstallString).Trim('"')
        Check ($remove -ieq (Join-Path $app 'unins000.exe')) 'publisher uninstaller'
        $uninstaller=Start-Process -FilePath $remove -ArgumentList '/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES' -PassThru
        Check ($uninstaller.WaitForExit(90000) -and $uninstaller.ExitCode -eq 0) 'publisher uninstall'
        Stage 'complete'
        exit 0
    }
    $checks = @{}
    function Add-Sentinel([string]$Folder) {
        Check (-not (Test-Path -LiteralPath $Folder)) 'expected fresh account'
        $path = Join-Path $Folder 'retention-test.bin'
        [void][IO.Directory]::CreateDirectory($Folder)
        [IO.File]::WriteAllBytes($path,[Security.Cryptography.RandomNumberGenerator]::GetBytes(64))
        $checks[$path] = Digest $path
    }
    function Check-Retention {
        foreach ($path in $checks.Keys) { Check ((Digest $path) -eq $checks[$path]) 'retention' }
    }
    Add-Sentinel (Join-Path $local 'SessionRecovery')
    Add-Sentinel (Join-Path $local 'Bilalmesk\Session Recovery Studio Data')
    Add-Sentinel (Join-Path $local 'Bilalmesk\Session Recovery Desktop Test Data')
    Add-Sentinel (Join-Path $local 'Bilalmesk\Session Recovery Studio 5.1 Data')
    Add-Sentinel (Join-Path $local 'Bilalmesk\Session Recovery Studio 5.2 Data')
    $link=Join-Path ([Environment]::GetFolderPath('Programs','Create')) 'Session Recovery Studio 5.3.lnk'
    Add-Sentinel (Join-Path $local 'Bilalmesk\Session Recovery Preview Data')
    function RunningApps {
        Get-Process -Name SessionRecovery.DesktopTest -ErrorAction SilentlyContinue
    }
    foreach ($choice in @('silent','unchecked','checked')) {
        Stage "$choice start"
        Check ((Digest $setup) -eq $Expected) 'installer digest'
        Check (-not (Test-Path -LiteralPath $app) -and -not (Test-Path -LiteralPath $reg)) 'preexisting install'
        Check (@(RunningApps).Count -eq 0) 'preexisting process'
        $options = @('/LANG=en','/NORESTART','/SP-')
        if ($choice -eq 'silent') { $options += @('/VERYSILENT','/SUPPRESSMSGBOXES') }
        $loader = Start-Process -FilePath $setup -ArgumentList $options -PassThru
        if ($choice -ne 'silent') {
            $deadline = [DateTime]::UtcNow.AddSeconds(40)
            do {
                Check (-not $loader.HasExited) 'loader exited before wizard'
                $children = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($loader.Id) AND Name='Setup.tmp'")
                if ($children.Count) { break }
                Start-Sleep -Milliseconds 250
            } while ([DateTime]::UtcNow -lt $deadline)
            Check ($children.Count -eq 1 -and $children[0].SessionId -eq $loader.SessionId) 'wizard child'
            Stage "$choice wizard"
            $wizardId = $children[0].ProcessId
            & $harness --desktop-wizard $wizardId $choice 2>&1 | ForEach-Object { if ($_ -match '^W0[12] [a-zA-Z]+ [0-9]+$') { Stage $_ } }
            Check ($LASTEXITCODE -eq 0) 'wizard UI test exit'
        }
        Check ($loader.WaitForExit(120000) -and $loader.ExitCode -eq 0) 'setup exit'
        Stage "$choice installed"
        Check (Test-Path -LiteralPath $link -PathType Leaf) 'Start shortcut'
        Check ((New-Object -ComObject WScript.Shell).CreateShortcut($link).TargetPath -ieq $exe) 'Start shortcut target'
        foreach ($item in $files.GetEnumerator()) {
            Check ((Digest (Join-Path $app $item.Key)) -eq $item.Value) 'installed digest'
        }
        Check-Retention
        Check ($null -eq (StartupValue)) 'unexpected sign-in entry'
        $remove = (Get-ItemPropertyValue -LiteralPath $reg -Name UninstallString).Trim('"')
        Check ($remove -ieq (Join-Path $app 'unins000.exe')) 'uninstaller identity'
        if ($choice -eq 'checked') {
            $deadline = [DateTime]::UtcNow.AddSeconds(45)
            do {
                $opened = @(RunningApps)
                if ($opened.Count) { break }
                Start-Sleep -Milliseconds 300
            } until ([DateTime]::UtcNow -gt $deadline)
            Check ($opened.Count -eq 1 -and $opened[0].Path -ieq $exe) 'launch'
            $appId = $opened[0].Id
            $env:PLAYWRIGHT_BROWSERS_PATH=Join-Path $env:ProgramFiles 'StudioBrowserFixture\browsers'
            $homeFixture = Join-Path $env:ProgramFiles 'StudioBrowserFixture'
            $env:SR_LAB_BROWSER = (Get-Content -LiteralPath (Join-Path $homeFixture 'target.txt') -Raw).Trim()
            switch -CaseSensitive ($env:SR_LAB_BROWSER) {
                'Chromium' { $env:SR_TEST_BROWSER=(Get-ChildItem -LiteralPath $env:PLAYWRIGHT_BROWSERS_PATH -Filter chrome.exe -File -Recurse | Select-Object -First 1).FullName }
                'Chrome' { $env:SR_TEST_BROWSER=Join-Path $env:ProgramFiles 'Google\Chrome\Application\chrome.exe' }
                'Brave' {
                    $env:BRAVE_TEST_BINARY=(Get-ChildItem -LiteralPath (Join-Path $homeFixture 'Brave') -Filter brave.exe -File -Recurse | Select-Object -First 1).FullName
                    $env:SR_TEST_BROWSER=$env:BRAVE_TEST_BINARY
                }
                default { throw 'Unknown test browser' }
            }
            Check (Test-Path -LiteralPath $env:SR_TEST_BROWSER) 'missing test browser'
            Stage ("installed browser test " + $env:SR_LAB_BROWSER)
            $env:GITHUB_ACTIONS='true'
            $env:SR_BROWSER_RESULTS=Join-Path $PSScriptRoot 'results'
            & $harness --desktop-home $appId 2>&1 | ForEach-Object { if ($_ -match '^W0[12] [a-zA-Z]+ [0-9]+$') { Stage $_ } }
            Check ($LASTEXITCODE -eq 0) 'installed UI test exit'
            Check (@(RunningApps).Count -eq 0) 'Studio must be closed'
            $timer=[Diagnostics.Stopwatch]::StartNew()
            $recordDir=Join-Path $data 'Local Captures'
            $workerPath=Join-Path $app 'SessionRecovery.Protection.exe'
            $monitors=@(Get-Process -Name SessionRecovery.Protection -ErrorAction SilentlyContinue | Where-Object Path -EQ $workerPath)
            Check ($monitors.Count -eq 1) 'one installed protection worker'
            Stage 'Studio exited and separate protection worker observed'
            while ($timer.Elapsed.TotalSeconds -lt 110 -and @(Get-ChildItem -LiteralPath $recordDir -Filter 'capture-*.srse').Count -eq 5) {
                Check (@(RunningApps).Count -eq 0 -and -not $monitors[0].HasExited) 'background ownership'
                Start-Sleep -Seconds 1
            }
            Check ($timer.Elapsed.TotalSeconds -ge 50 -and @(RunningApps).Count -eq 0) 'closed Studio interval'
            $stop=[Threading.EventWaitHandle]::OpenExisting('Local\SessionRecovery.Studio53.StopProtection')
            [void]$stop.Set()
            $stop.Dispose()
            Check ($monitors[0].WaitForExit(15000)) 'worker exit'
            Stage 'timed protected snapshot with Studio closed and worker stopped'
            Check ((StartupValue) -ieq ('"' + $exe + '" --sign-in')) 'registered startup command'
            function Find-ProtectionWorker {
                $limit=[datetime]::UtcNow.AddSeconds(18)
                do {
                    $hits=@(Get-Process -Name SessionRecovery.Protection -ErrorAction SilentlyContinue | Where-Object Path -EQ $workerPath)
                    if($hits.Count -eq 1) { return $hits[0] }
                    Start-Sleep -Milliseconds 250
                } while([datetime]::UtcNow -lt $limit)
                throw 'worker missing'
            }
            Check (@(Get-ChildItem -LiteralPath $recordDir -Filter 'capture-*.srse').Count -eq 6) 'six captures'
            $signin=Start-Process -FilePath $exe -ArgumentList '--sign-in' -PassThru
            Check ($signin.WaitForExit(20000) -and $signin.ExitCode -eq 0) 'sign-in handoff'
            $resumed=Find-ProtectionWorker
            $timer.Restart()
            while ($timer.Elapsed.TotalSeconds -lt 110 -and @(Get-ChildItem -LiteralPath $recordDir -Filter 'capture-*.srse').Count -eq 6) {
                Check (@(RunningApps).Count -eq 0 -and -not $resumed.HasExited) 'sign-in background ownership'
                Start-Sleep -Seconds 1
            }
            Check (@(Get-ChildItem -LiteralPath $recordDir -Filter 'capture-*.srse').Count -eq 7) 'post sign-in capture'
            Stage 'exact registered sign-in command resumed timed capture without Studio'
            Start-Sleep -Seconds 2
            Check ($resumed.Path -ieq $workerPath -and $resumed.SessionId -eq [Diagnostics.Process]::GetCurrentProcess().SessionId) 'disposable worker identity'
            $resumed.Kill()
            Check ($resumed.WaitForExit(10000)) 'interruption'
            # Captures from this logon are not previous-sign-in evidence. This
            # retry is manual interrupted-worker recovery; the separate
            # registered sign-in handoff above remains unchanged.
            $retry=Start-Process -FilePath $exe -PassThru
            @($appId,$signin.Id,$retry.Id) | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'results\expected-starts.txt') -Encoding ascii
            $env:SR_LAB_RECOVERY='1'
            & $harness --desktop-home $retry.Id 2>&1 | ForEach-Object { if ($_ -match '^W0[12] [a-zA-Z]+ [0-9]+$') { Stage $_ } }
            Check ($LASTEXITCODE -eq 0) 'interrupted session review'
            $again=Find-ProtectionWorker
            Start-Sleep -Seconds 3
            $stop=[Threading.EventWaitHandle]::OpenExisting('Local\SessionRecovery.Studio53.StopProtection')
            [void]$stop.Set()
            $stop.Dispose()
            Check ($again.WaitForExit(15000)) 'post review worker exit'
            Stage 'interrupted worker recovery offered and separate review cancelled'
            $preferences = Join-Path $data 'Preferences\preferences-0001.srp'
            $checks[$preferences] = Digest $preferences
            $currentPrefs = Join-Path $data 'Preferences\preferences-0002.srp'
            $checks[$currentPrefs] = Digest $currentPrefs
            Stage 'excluded the running fixture and restored eligibility after clearing the rule'
            $records = @(Get-ChildItem -LiteralPath (Join-Path $data 'Local Captures') -File -Filter 'capture-*.srse')
            Check ((StartupValue) -ieq ('"' + $exe + '" --sign-in')) 'startup path'
            foreach ($rev in 3,4,5,6,7,8) {
                $version = Join-Path $data "Preferences\preferences-000$rev.srp"
                $checks[$version] = Digest $version
            }
            Stage 'startup opt-in and reviewed safety checkpoint verified'
            Stage 'automatic protection created another verified snapshot after three minutes'
            Stage ("installed automatic " + $env:SR_LAB_BROWSER + " capture and confirmed restore observed both live addresses without extension")
            Check ($records.Count -eq 7) 'saved capture and checkpoint count'
            foreach ($saved in $records) {
                $record = $saved.FullName
                Check ($saved.Length -gt 8 -and [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($record),0,4) -ceq 'SRSE') 'protected capture'
                $checks[$record] = Digest $record
            }
            Stage 'fresh settings, manual capture and three-minute checkpoint saved'
            Stage 'schedule opt-in, pause, resume and stop verified'
            Stage 'current availability and privacy drill without launch'
            Stage 'restore cancelled without launch, confirmed exact target, observed one new fixture window'
            Stage 'diagnostic preview and explicit copy verified'
            Stage 'checked capture UI verified and closed'
        } else {
            Start-Sleep -Seconds 4
            Check (@(RunningApps).Count -eq 0) 'unexpected launch'
            Stage "$choice no running app"
        }
        if ($choice -eq 'silent') { Add-Sentinel $data }
        Check ((Digest $setup) -eq $Expected) 'changed setup'
        $uninstaller = Start-Process -FilePath $remove -ArgumentList '/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES' -PassThru
        Check ($uninstaller.WaitForExit(90000) -and $uninstaller.ExitCode -eq 0) 'uninstall exit'
        Check (Wait-DesktopLabRemoval $app) 'removal deadline'
        Check (-not (Test-Path -LiteralPath $app) -and -not (Test-Path -LiteralPath $reg)) 'removal'
        Check-Retention
        Check ($null -eq (StartupValue)) 'startup removal'
        Check (-not (Test-Path -LiteralPath $link)) 'Start shortcut removal'
        Stage "$choice removal and retention verified"
    }
    Stage 'complete'
} catch {
    Stage ("FAIL worker line " + $_.InvocationInfo.ScriptLineNumber + " " + $_.Exception.GetType().Name)
    exit 1
}
