#requires -Version 7.4
param([string]$Installer,[string]$Digest,[string]$Inventory,[string]$InventoryHash)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$startupOffer = $env:GITHUB_HEAD_REF -ceq 'dot/verified-prelogon-recovery-offer' -and $env:GITHUB_REF -ceq 'refs/pull/70/merge'
$previewDeparture = $env:GITHUB_HEAD_REF -ceq 'dot/preview-preference-departure' -and $env:GITHUB_REF -ceq 'refs/pull/68/merge'
$storage = $env:GITHUB_HEAD_REF -ceq 'dot/verified-capture-storage-evidence' -and $env:GITHUB_REF -ceq 'refs/pull/67/merge'
$undo = $env:GITHUB_HEAD_REF -ceq 'dot/undo-receipt-binding' -and $env:GITHUB_REF -ceq 'refs/pull/66/merge'
$drill = $env:GITHUB_HEAD_REF -ceq 'dot/no-launch-drill-policy' -and $env:GITHUB_REF -ceq 'refs/pull/59/merge'
if (-not $IsWindows -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:GITHUB_EVENT_NAME -cne 'pull_request' -or $env:GITHUB_REPOSITORY -ine 'Bilalmesk/session-recovery' -or
    $env:GITHUB_JOB -cne 'desktop-lab' -or $env:GITHUB_REF -cnotmatch '^refs/pull/[1-9][0-9]*/merge$' -or
    (!$drill -and !$undo -and !$storage -and !$previewDeparture -and !$startupOffer -and $env:GITHUB_HEAD_REF -cnotin @('codex/native-desktop-checks','codex/desktop-checkpoints','codex/desktop-privacy','codex/desktop-observation','codex/native-protection','dot/session-recovery-layout-evidence','dot/session-recovery-thumbnail-evidence')) -or $env:GITHUB_BASE_REF -cne 'main' -or
    $env:GITHUB_WORKFLOW_REF -ine "Bilalmesk/session-recovery/.github/workflows/desktop-lab.yml@$env:GITHUB_REF" -or
    $env:GITHUB_SHA -cne (git rev-parse HEAD)) { throw 'Requires the exact hosted lab job.' }
if ($Digest -notmatch '^[0-9a-f]{64}$' -or (Get-FileHash -LiteralPath $Installer).Hash -ine $Digest) { throw 'Installer changed.' }
$scenario=(Get-Content -LiteralPath (Join-Path $env:ProgramFiles 'StudioBrowserFixture\target.txt') -Raw).Trim()
if(($scenario -cin @('StudioStartupOfferReviewEn','StudioStartupOfferSkipAr','StudioStartupOfferReplaceEn','StudioStartupOfferRemoveAr','StudioStartupOfferCloseEn','StudioStartupOfferDamagedAr')) -ne $startupOffer) { throw 'Wrong startup offer scenario.' }
if(($scenario -cin @('StudioPreviewDepartureEn','StudioPreviewDepartureAr')) -ne $previewDeparture) { throw 'Wrong preview departure scenario.' }
if(($scenario -ceq 'StudioCaptureStorage') -ne $storage) { throw 'Wrong capture storage scenario.' }
if(($scenario -ceq 'StudioUndoReceipt') -ne $undo) { throw 'Wrong undo receipt scenario.' }
if(($scenario -ceq 'StudioDrill') -ne $drill) { throw 'Wrong drill scenario.' }
$name = 'srLab' + [guid]::NewGuid().ToString('N').Substring(0,8)
$root = Join-Path $env:ProgramData $name
$results = Join-Path $root 'results'
if (Test-Path -LiteralPath $root) { throw 'Unexpected lab directory.' }
$null = New-Item -Path $results -ItemType Directory
Copy-Item -LiteralPath $Installer -Destination (Join-Path $root 'Setup.exe')
Copy-Item -LiteralPath $Inventory -Destination (Join-Path $root 'manifest.json')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'DesktopLabWorker.ps1') -Destination $root
$project = Join-Path $PSScriptRoot '../SessionRecovery.Preview.Smoke'
dotnet restore $project --locked-mode
dotnet publish $project --no-restore -c Release -m:1 -o (Join-Path $root 'smoke')
if($startupOffer){
    $seedProject=Join-Path $PSScriptRoot '../SessionRecovery.Contracts'
    dotnet restore $seedProject --locked-mode
    dotnet publish $seedProject --no-restore -c Release -m:1 -o (Join-Path $root 'contracts')
}
Copy-Item -LiteralPath (Join-Path $root 'smoke\SessionRecovery.Preview.Smoke.exe') -Destination (Join-Path $root 'smoke\SRDesktopFixture.exe')
Copy-Item -LiteralPath (Join-Path $root 'smoke\SessionRecovery.Preview.Smoke.exe') -Destination (Join-Path $root 'smoke\SRUndoFixture.exe')
if($drill) { Copy-Item -LiteralPath (Join-Path $root 'smoke\SessionRecovery.Preview.Smoke.exe') -Destination (Join-Path $root 'smoke\SRDrillBlocked;Fixture.exe') }
$password = ConvertTo-SecureString ('A7!' + [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))) -AsPlainText -Force
$user = New-LocalUser -Name $name -Password $password -AccountExpires (Get-Date).AddHours(1)
if (-not (Get-LocalGroupMember -SID 'S-1-5-32-545' | Where-Object { $_.SID -eq $user.SID })) {
    Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $user
}
icacls $root /grant "$($name):(OI)(CI)RX" | Out-Null
icacls $results /grant "$($name):(OI)(CI)M" | Out-Null
$credential = [PSCredential]::new("$env:COMPUTERNAME\$name",$password)
$observer = 'DesktopTestStart'
$fixtureObserver = 'FixtureStart'
$previewObserver = 'PreviewProtectionStart'
$fixtureQuery="SELECT * FROM Win32_ProcessStartTrace WHERE ProcessName='SRDesktopFixture.exe'"
if($storage) { $fixtureQuery += " OR ProcessName='SRUndoFixture.exe'" }
if($undo) { $fixtureQuery += " OR ProcessName='SRUndoFixture.exe'" }
if($drill) { $fixtureQuery += " OR ProcessName='SRUndoFixture.exe' OR ProcessName='SRDrillBlocked;Fixture.exe'" }
if($previewDeparture -or $startupOffer) { $fixtureQuery += " OR ProcessName='SRUndoFixture.exe' OR ProcessName='SRDrillBlocked;Fixture.exe'" }
Register-CimIndicationEvent -Query $fixtureQuery -SourceIdentifier $fixtureObserver | Out-Null
Register-CimIndicationEvent -Query "SELECT * FROM Win32_ProcessStartTrace WHERE ProcessName='SessionRecovery.DesktopTest.exe'" -SourceIdentifier $observer | Out-Null
if($previewDeparture -or $startupOffer){Register-CimIndicationEvent -Query "SELECT * FROM Win32_ProcessStartTrace WHERE ProcessName='SessionRecovery.Protection.exe'" -SourceIdentifier $previewObserver | Out-Null}
try {
    $worker = Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -Credential $credential -LoadUserProfile -WorkingDirectory $root -PassThru -ArgumentList @(
        '-NoLogo','-NoProfile','-NonInteractive','-File','DesktopLabWorker.ps1',$Digest,$InventoryHash)
    $exited = $worker.WaitForExit($(if($startupOffer){300000}else{840000}))
    $log = Join-Path $results 'stages.txt'
    if (-not (Test-Path -LiteralPath $log)) { throw "No standard-user evidence. Worker exited: $exited." }
    $stages = @(Get-Content -LiteralPath $log)
    $stages | ForEach-Object { Write-Host "Desktop lab: $_" }
    $lifecycleComplete=$exited -and $worker.ExitCode -eq 0 -and $stages[-1] -eq 'complete'
    # An exited drill worker's failed cleanup must not hide independent target-start evidence.
    # A timed-out worker could still launch targets; stop before observing a partial event list.
    # The drill branch still requires the same complete lifecycle before success.
    if(!$exited -or (!$drill -and !$lifecycleComplete)) { throw 'Incomplete lifecycle.' }
    if($scenario -cne (Get-Content -LiteralPath (Join-Path $env:ProgramFiles 'StudioBrowserFixture\target.txt') -Raw).Trim()) { throw 'Changed scenario.' }
    if($scenario -cin @('StudioStartupOfferReviewEn','StudioStartupOfferSkipAr','StudioStartupOfferReplaceEn','StudioStartupOfferRemoveAr','StudioStartupOfferCloseEn','StudioStartupOfferDamagedAr')) {
        if(!$startupOffer){throw 'Wrong startup offer proof scope.'}
        $studioStarts=@(Get-Event -SourceIdentifier $observer -ErrorAction SilentlyContinue)
        $startupFixtures=@(Get-Event -SourceIdentifier $fixtureObserver -ErrorAction SilentlyContinue)
        $startupProtection=@(Get-Event -SourceIdentifier $previewObserver -ErrorAction SilentlyContinue)
        $expectedIds=@(Get-Content -LiteralPath (Join-Path $results 'expected-starts.txt'))
        if($studioStarts.Count -ne 1 -or $expectedIds.Count -ne 1 -or $startupFixtures.Count -ne 0 -or
            $startupProtection.Count -ne 0){throw 'Unexpected independent startup offer process starts.'}
        $studioTrace=$studioStarts[0].SourceEventArgs.NewEvent
        if($expectedIds[0] -cnotmatch '^[1-9][0-9]*$' -or $studioTrace.ProcessID -ne [int]$expectedIds[0] -or
            $studioTrace.ParentProcessID -ne $worker.Id){throw 'Unexpected startup offer Studio parent.'}
        $required=@('W02 StartupScope 1','W02 StartupLogonAdmission 1','W02 StartupEventsBounded 1','W02 StartupSeed 1','W02 StartupRunFixture 1',
            'W02 StartupStudioLogonMatched 1','W02 StartupBoundaries 1')
        if($scenario -ceq 'StudioStartupOfferDamagedAr'){$required+=@('W02 StartupDamaged 1')}
        else {
            $required+=@('W02 StartupVisiblePrompt 1')
            if($scenario -ceq 'StudioStartupOfferReviewEn'){$required+=@('W02 StartupReviewed 1')}
            elseif($scenario -ceq 'StudioStartupOfferSkipAr'){$required+=@('W02 StartupSkipped 1')}
            elseif($scenario -ceq 'StudioStartupOfferCloseEn'){$required+=@('W02 StartupOwnerClosing 1','W02 StartupOwnerClosed 1')}
            else{$required+=@('W02 StartupChangedWhileVisible 1','W02 StartupRejected 1')}
        }
        $required+=@('W02 StartupEventsStable 1','W02 StartupMarkerRetained 1','W02 StartupNoLaunch 1','W02 StartupRetained 1')
        $actual=@($stages | Where-Object {$_ -cmatch '^W02 Startup[A-Za-z]+ [01]$'})
        if(($actual -join '|') -cne ($required -join '|')){throw 'Missing, duplicate or unordered startup evidence.'}
        if((Get-FileHash -LiteralPath (Join-Path $root 'Setup.exe')).Hash -ine $Digest){throw 'Changed setup.'}
        Write-Host 'Desktop lab: W02 StartupIndependentStartsMatched 1'
        Write-Host "Verified installed startup offer for SHA256=$Digest on Windows build $([Environment]::OSVersion.Version.Build)"
        return
    }
    if($scenario -cin @('StudioPreviewDepartureEn','StudioPreviewDepartureAr')) {
        if(!$previewDeparture){throw 'Wrong preview departure proof scope.'}
        $studioStarts=@(Get-Event -SourceIdentifier $observer -ErrorAction SilentlyContinue)
        $previewFixtures=@(Get-Event -SourceIdentifier $fixtureObserver -ErrorAction SilentlyContinue)
        $previewProtection=@(Get-Event -SourceIdentifier $previewObserver -ErrorAction SilentlyContinue)
        $expectedIds=@(Get-Content -LiteralPath (Join-Path $results 'expected-starts.txt'))
        if($studioStarts.Count -ne 1 -or $expectedIds.Count -ne 1 -or $previewFixtures.Count -ne 0 -or
           $previewProtection.Count -ne 0){throw 'Unexpected independent preview departure process starts.'}
        $studioTrace=$studioStarts[0].SourceEventArgs.NewEvent
        if($expectedIds[0] -cnotmatch '^[1-9][0-9]*$' -or $studioTrace.ProcessID -ne [int]$expectedIds[0] -or
           $studioTrace.ParentProcessID -ne $worker.Id){throw 'Unexpected preview departure Studio parent.'}
        $language=if($scenario -ceq 'StudioPreviewDepartureEn'){1}else{2}
        foreach($stage in "W02 PreviewLanguage $language",'W02 PreviewSeed 1','W02 PreviewKeep 1','W02 PreviewSave 1',
            'W02 PreviewDiscard 1','W02 PreviewNoChange 1','W02 PreviewReverted 1','W02 PreviewBusy 1','W02 PreviewStale 1',
            'W02 PreviewNoLaunch 1','W02 PreviewDisplay 1','W02 PreviewRetained 1'){
            if(@($stages | Where-Object {$_ -ceq $stage}).Count -ne 1){throw 'Missing or ambiguous preview departure evidence.'}
        }
        if((Get-FileHash -LiteralPath (Join-Path $root 'Setup.exe')).Hash -ine $Digest){throw 'Changed setup.'}
        $orderedPreview=@($stages | Where-Object {$_ -cmatch '^W02 PreviewStep [0-9]+$'})
        $expectedPreview=@(1..11 | ForEach-Object {"W02 PreviewStep $_"})
        if(($orderedPreview -join '|') -cne ($expectedPreview -join '|')){throw 'Unexpected preview departure stage order.'}
        $expectedInitialPreview=@('W02 PreviewStep 1','W02 PreviewBaseline 1','W02 PreviewDisplayReady 1',
            'W02 PreviewInitialSidebar 1','W02 PreviewInitialPattern 1','W02 PreviewInitialActivate 1','W02 PreviewInitialEditor 1',
            'W02 PreviewStep 2')
        $initialPreview=@($stages | Where-Object {$_ -cin $expectedInitialPreview})
        if(($initialPreview -join '|') -cne ($expectedInitialPreview -join '|')){throw 'Unexpected initial preview navigation evidence.'}
        Write-Host 'Desktop lab: W02 PreviewIndependentStartsMatched 1'
        Write-Host "Verified installed preview departure for SHA256=$Digest on Windows build $([Environment]::OSVersion.Version.Build)"
        return
    }
    if($scenario -ceq 'StudioCaptureStorage') {
        if(!$storage){throw 'Wrong capture storage proof scope.'}
        $studioStarts=@(Get-Event -SourceIdentifier $observer -ErrorAction SilentlyContinue)
        $storageFixtureEvents=@(Get-Event -SourceIdentifier $fixtureObserver -ErrorAction SilentlyContinue)
        $expectedIds=@(Get-Content -LiteralPath (Join-Path $results 'expected-starts.txt'))
        if($studioStarts.Count -ne 1 -or $expectedIds.Count -ne 1 -or $storageFixtureEvents.Count -ne 1) {
            throw 'Unexpected independent storage proof launch count.'
        }
        $studioTrace=$studioStarts[0].SourceEventArgs.NewEvent
        if($studioTrace.ProcessID -ne [int]$expectedIds[0] -or $studioTrace.ParentProcessID -ne $worker.Id) {
            throw 'Unexpected storage proof Studio parent.'
        }
        function StoragePid([string]$name) {
            $rows=@($stages | Where-Object {$_ -cmatch "^W02 $name [1-9][0-9]*$"})
            if($rows.Count -ne 1){throw 'Missing or ambiguous storage process receipt.'}
            return [int]$rows[0].Split(' ')[2]
        }
        $harnessPid=StoragePid 'StorageHarnessPid'
        $fixturePid=StoragePid 'StorageFixturePid'
        if(@(@($harnessPid,$fixturePid,[int]$expectedIds[0],$worker.Id) | Sort-Object -Unique).Count -ne 4){
            throw 'Storage process identities are not distinct.'
        }
        $fixtureTrace=$storageFixtureEvents[0].SourceEventArgs.NewEvent
        if($fixtureTrace.ProcessID -ne $fixturePid -or $fixtureTrace.ParentProcessID -ne $harnessPid -or
           $fixtureTrace.ProcessName -cne 'SRDesktopFixture.exe'){throw 'Unexpected storage fixture start.'}
        foreach($stage in 'W02 StorageFirstMetric 1','W02 StorageArchiveExcluded 1','W02 StorageFreeMeasured 1','W02 StorageScore 1',
            'W02 StorageDiagnostics 1','W02 StorageNoLaunch 1','W02 StorageRetained 1'){
            if(@($stages | Where-Object {$_ -ceq $stage}).Count -ne 1){throw 'Missing or ambiguous exact storage evidence.'}
        }
        if((Get-FileHash -LiteralPath (Join-Path $root 'Setup.exe')).Hash -ine $Digest){throw 'Changed setup.'}
        Write-Host 'Desktop lab: W02 StorageIndependentStartsMatched 1'
        Write-Host "Verified installed readable active capture storage and separate drive capacity for SHA256=$Digest on Windows build $([Environment]::OSVersion.Version.Build)"
        return
    }
    if($scenario -ceq 'StudioUndoReceipt') {
        if(!$undo){throw 'Wrong undo receipt proof scope.'}
        $studioStarts=@(Get-Event -SourceIdentifier $observer -ErrorAction SilentlyContinue)
        $undoFixtureEvents=@(Get-Event -SourceIdentifier $fixtureObserver -ErrorAction SilentlyContinue)
        $expectedIds=@(Get-Content -LiteralPath (Join-Path $results 'expected-starts.txt'))
        if($studioStarts.Count -ne 1 -or $expectedIds.Count -ne 1 -or $undoFixtureEvents.Count -ne 3) {
            throw 'Unexpected independent undo receipt launch count.'
        }
        $studioTrace=$studioStarts[0].SourceEventArgs.NewEvent
        if($studioTrace.ProcessID -ne [int]$expectedIds[0] -or $studioTrace.ParentProcessID -ne $worker.Id) {
            throw 'Unexpected undo receipt Studio parent.'
        }
        function UndoPid([string]$Name) {
            $rows=@($stages | Where-Object {$_ -cmatch "^W02 $Name [1-9][0-9]*$"})
            if($rows.Count -ne 1){throw 'Missing or ambiguous undo process receipt.'}
            return [int]$rows[0].Split(' ')[2]
        }
        $harnessPid=UndoPid 'UndoHarnessPid'
        $seedPid=UndoPid 'UndoSourceSeedPid'
        $safetyPid=UndoPid 'UndoSafetyPid'
        $reopenedPid=UndoPid 'UndoRestoredPid'
        if(@(@($harnessPid,$seedPid,$safetyPid,$reopenedPid,[int]$expectedIds[0],$worker.Id) | Sort-Object -Unique).Count -ne 6) {
            throw 'Undo process identities are not distinct.'
        }
        $expectedProcesses=@{}
        $expectedProcesses[$seedPid]=@{Name='SRDesktopFixture.exe';Parent=$harnessPid}
        $expectedProcesses[$safetyPid]=@{Name='SRUndoFixture.exe';Parent=$harnessPid}
        $expectedProcesses[$reopenedPid]=@{Name='SRDesktopFixture.exe';Parent=[int]$expectedIds[0]}
        foreach($event in $undoFixtureEvents) {
            $actual=$event.SourceEventArgs.NewEvent
            $pidKey=[int]$actual.ProcessID
            $expected=$expectedProcesses[$pidKey]
            if($null -eq $expected -or $actual.ParentProcessID -ne $expected.Parent -or $actual.ProcessName -cne $expected.Name) {
                throw 'Unexpected independent undo fixture start.'
            }
            $expectedProcesses.Remove($pidKey)
        }
        if($expectedProcesses.Count -ne 0){throw 'Missing independently observed undo fixture.'}
        foreach($stage in 'W02 UndoDelay 1','W02 UndoPointerReplaced 1','W02 UndoReceiptExact 1','W02 UndoReviewConsent 1','W02 UndoNoExtra 1','W02 UndoRetained 1'){
            if(@($stages | Where-Object {$_ -ceq $stage}).Count -ne 1){throw 'Missing or ambiguous exact undo evidence.'}
        }
        if((Get-FileHash -LiteralPath (Join-Path $root 'Setup.exe')).Hash -ine $Digest){throw 'Changed setup.'}
        Write-Host 'Desktop lab: W02 UndoIndependentStartsMatched 1'
        Write-Host "Verified installed exact undo receipt and reviewed cancellation for SHA256=$Digest on Windows build $([Environment]::OSVersion.Version.Build)"
        return
    }
    if($scenario -ceq 'StudioDrill') {
        if(!$drill){throw 'Wrong drill proof scope.'}
        $started=@(Get-Event -SourceIdentifier $observer -ErrorAction SilentlyContinue)
        $fixtureStarts=@(Get-Event -SourceIdentifier $fixtureObserver -ErrorAction SilentlyContinue)
        Write-Host "Desktop lab: W02 DrillIndependentStudioStarts $($started.Count)"
        Write-Host "Desktop lab: W02 DrillIndependentFixtureStarts $($fixtureStarts.Count)"
        $expectedFile=Join-Path $results 'expected-starts.txt'
        if(!(Test-Path -LiteralPath $expectedFile -PathType Leaf)){throw 'Missing expected drill Studio receipt.'}
        $expectedIds=@(Get-Content -LiteralPath $expectedFile)
        if($started.Count -ne 1 -or $expectedIds.Count -ne 1 -or $fixtureStarts.Count -ne 3) { throw 'Unexpected independent drill launch count.' }
        $trace=$started[0].SourceEventArgs.NewEvent
        if($trace.ProcessID -ne [int]$expectedIds[0] -or $trace.ParentProcessID -ne $worker.Id){throw 'Unexpected Studio parent.'}
        $fixturePids=@($stages | Where-Object { $_ -cmatch '^W02 DrillFixturePid [1-9][0-9]*$' } | ForEach-Object { [int]($_.Split(' ')[2]) })
        $harnessPids=@($stages | Where-Object { $_ -cmatch '^W02 DrillHarnessPid [1-9][0-9]*$' } | ForEach-Object { [int]($_.Split(' ')[2]) })
        if($fixturePids.Count -ne 3 -or @($fixturePids | Sort-Object -Unique).Count -ne 3 -or $harnessPids.Count -ne 1){throw 'Unexpected fixture identity receipt.'}
        $names=@('SRDesktopFixture.exe','SRUndoFixture.exe','SRDrillBlocked;Fixture.exe')
        foreach($event in $fixtureStarts) {
            $startedFixture=$event.SourceEventArgs.NewEvent
            if($fixturePids -notcontains [int]$startedFixture.ProcessID -or $startedFixture.ParentProcessID -ne $harnessPids[0] -or
               $names -cnotcontains $startedFixture.ProcessName){throw 'Unexpected drill fixture start.'}
            $fixturePids=@($fixturePids | Where-Object { $_ -ne [int]$startedFixture.ProcessID })
            $names=@($names | Where-Object { $_ -cne $startedFixture.ProcessName })
        }
        if($fixturePids.Count -ne 0 -or $names.Count -ne 0){throw 'Missing independently observed drill fixture.'}
        Write-Host 'Desktop lab: W02 DrillIndependentStartsMatched 1'
        foreach($stage in 'W02 DrillCounts 1','W02 DrillDiagnostics 1','W02 DrillUntouched 1','W02 DrillConsent 1'){
            if($stages -cnotcontains $stage){throw 'Missing exact drill evidence.'}
        }
        if((Get-FileHash -LiteralPath (Join-Path $root 'Setup.exe')).Hash -ine $Digest){throw 'Changed setup.'}
        if(!$lifecycleComplete){throw 'Incomplete lifecycle.'}
        Write-Host "Verified installed mixed drill and zero target launches after fixture preparation for SHA256=$Digest on Windows build $([Environment]::OSVersion.Version.Build)"
        return
    }
    if($scenario -cin @('StudioLayout','StudioThumbnails')) {
        $started=@(Get-Event -SourceIdentifier $observer -ErrorAction SilentlyContinue)
        $expectedIds=@(Get-Content -LiteralPath (Join-Path $results 'expected-starts.txt'))
        $fixtureStarts=@(Get-Event -SourceIdentifier $fixtureObserver -ErrorAction SilentlyContinue)
        $fixtureExpected=if($scenario -ceq 'StudioLayout'){2}else{1}
        if($started.Count -ne 1 -or $expectedIds.Count -ne 1 -or $fixtureStarts.Count -ne $fixtureExpected) {
            throw 'Unexpected independent Studio or owned fixture launch count.'
        }
        $trace=$started[0].SourceEventArgs.NewEvent
        if($trace.ProcessID -ne [int]$expectedIds[0] -or $trace.ParentProcessID -ne $worker.Id) {
            throw 'Independent Studio launch did not match the standard-user worker.'
        }
        $required=if($scenario -ceq 'StudioLayout') {
            @('W02 LayoutFittedMaximized 1')
        } else {
            @('W02 ThumbnailOff 1','W02 ThumbnailExcluded 1','W02 ThumbnailManualColors 1','W02 ThumbnailPeriodic 1',
              'W02 ThumbnailToggleRetention 1','W02 ThumbnailReportPrivacy 1','W02 ThumbnailBrowserRuntimeVerified 1','W02 ThumbnailBrowser 1')
        }
        foreach($stage in $required){if($stages -cnotcontains $stage){throw 'Missing exact scenario evidence.'}}
        if((Get-FileHash -LiteralPath (Join-Path $root 'Setup.exe')).Hash -ine $Digest){throw 'Changed setup.'}
        Write-Host "Verified $scenario independent launches and installed lifecycle for SHA256=$Digest on Windows build $([Environment]::OSVersion.Version.Build)"
        return
    }
    if($scenario -ceq 'PublisherApps') {
        if (@(Get-Event -SourceIdentifier $observer -ErrorAction SilentlyContinue).Count -ne 1 -or
            (Get-FileHash -LiteralPath (Join-Path $root 'Setup.exe')).Hash -ine $Digest -or
            !($stages -match '^W02 PublisherVerified 2$') -or !($stages -match '^W02 PublisherRepeated 2$')) { throw 'Incomplete publisher replay.' }
        Write-Host "Verified publisher app lifecycle for SHA256=$Digest"
        return
    }
    if($scenario -ceq 'Chromium' -and $env:GITHUB_HEAD_REF -cin @('dot/session-recovery-layout-evidence','dot/session-recovery-thumbnail-evidence') -and
       $stages -cnotcontains 'W02 LayoutNormalVerified 1') { throw 'Missing exact normal layout evidence.' }
    $observedFixture = @(Get-Event -SourceIdentifier $fixtureObserver -ErrorAction SilentlyContinue)
    if ($observedFixture.Count -ne 2) { throw 'Expected only the initial fixture and its single approved return.' }
    $started = @(Get-Event -SourceIdentifier $observer -ErrorAction SilentlyContinue)
    $expectedIds = @(Get-Content -LiteralPath (Join-Path $results 'expected-starts.txt'))
    if ($started.Count -ne 3 -or $expectedIds.Count -ne 3) { throw "Unexpected number of app launches: $($started.Count)." }
    for ($index=0; $index -lt 3; $index++) {
        $trace = $started[$index].SourceEventArgs.NewEvent
        if ($trace.ProcessID -ne [int]$expectedIds[$index]) { throw "Unexpected Studio launch at index $index." }
        if ($index -gt 0 -and $trace.ParentProcessID -ne $worker.Id) { throw 'Unexpected explicit Studio start parent.' }
    }
    Write-Host 'Matched one installer launch, one explicit sign-in handoff, and one manual interrupted-worker recovery to independent process events.'
    if ((Get-FileHash -LiteralPath (Join-Path $root 'Setup.exe')).Hash -ine $Digest) { throw 'Changed setup.' }
    Write-Host "Verified lifecycle for SHA256=$Digest on Windows build $([Environment]::OSVersion.Version.Build). Owner restore not run."
} finally {
    Unregister-Event -SourceIdentifier $fixtureObserver
    Unregister-Event -SourceIdentifier $observer
    if($previewDeparture -or $startupOffer){Unregister-Event -SourceIdentifier $previewObserver}
}
