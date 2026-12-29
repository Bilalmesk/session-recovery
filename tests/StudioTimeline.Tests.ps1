#requires -Version 5.1
# Exercise the Studio logic without launching the native host or reading user data.
BeforeAll {
    $src = Join-Path (Split-Path $PSScriptRoot -Parent) 'src'
    $functions = @(
        'T', 'Format-StudioDate', 'Get-StudioSnapshotSearchText', 'Add-StudioSearchBatch',
        'Get-StudioFilteredSnapshots', 'Get-StudioSelectedSnapshotEntry', 'Select-StudioSnapshotRow',
        'Format-StudioCompareText', 'Show-StudioSnapshotComparison', 'Compare-SRSnapshot',
        'Start-StudioWorker', 'Stop-StudioWorker', 'Complete-StudioWorker', 'Update-StudioWorkers',
        'Start-StudioHistoryRefresh', 'Complete-StudioHistoryWorker', 'Refresh-StudioData'
    )
    foreach ($file in 'Studio-SessionRecovery.ps1','SessionRecovery.psm1') {
        $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $src $file), [ref]$null, [ref]$null)
        foreach ($fn in $ast.FindAll({
            param($n)
            $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -in $functions
        }, $true)) { . ([scriptblock]::Create($fn.Extent.Text)) }
    }
    function Refresh-StudioSidebar { }
    function Get-SRConfig { return @{} }
    function Get-SRSnapshots { return [pscustomobject]@{ Path = 'changed.json' } }
    function Write-SRLog { param($Level, $Message) throw $Message }
    function Show-StudioToast { param($Message) throw $Message }
    $script:modulePath = Join-Path $TestDrive 'FakeHistory.psm1'
    @'
function Get-SRSnapshots {
    [pscustomobject]@{ Path = 'one.json'; CapturedAt = [datetime]'2025-05-01'; Snapshot = @{ apps = @() } }
    [pscustomobject]@{ Path = 'two.json'; CapturedAt = [datetime]'2025-04-30'; Snapshot = @{ apps = @() } }
}
'@ | Set-Content -LiteralPath $script:modulePath -Encoding UTF8
}

Describe 'Timeline filtering and selection' {
    BeforeEach {
        $script:DateCulture = 'en-US'
        $script:SnapshotNotes = @{}
        $script:SnapshotSearchIndex = [System.Collections.Generic.List[string]]::new()
        $script:Snapshots = @(
            [pscustomobject]@{
                Path = 'new.json'; CapturedAt = [datetime]'2025-05-02'
                Snapshot = [pscustomobject]@{
                    apps = @([pscustomobject]@{name = 'code'; displayName = 'Visual Studio Code'; exe = 'editor.exe'})
                    explorer = @('Downloads')
                    browsers = @([pscustomobject]@{
                        name = 'Edge'
                        profiles = @([pscustomobject]@{
                            displayName = 'Personal'
                            tabs = @([pscustomobject]@{ title = 'An Article'; url = 'https://example.org/' })
                        })
                    })
                    devWorkspaces = @([pscustomobject]@{folders = @('Project')})
                }
            }
            [pscustomobject]@{
                Path = 'old.json'; CapturedAt = [datetime]'2025-04-30'
                Snapshot = [pscustomobject]@{ apps = @(); explorer = @('Documents'); browsers = @() }
            }
        )
        $script:SelectedSnapshotPath = 'new.json'
    }

    It 'keeps dates, apps, folders, profiles, titles, and URLs searchable and checks edited notes live' {
        [void](Add-StudioSearchBatch -Limit 1)
        $script:SnapshotSearchIndex.Count | Should -Be 1
        while (-not (Add-StudioSearchBatch)) { }
        $script:SnapshotSearchIndex.Count | Should -Be 2
        foreach ($q in 'friday','2025-05-02','new.json','visual studio','editor.exe','downloads','edge','personal','article','example.org') {
            $matchesFound = Get-StudioFilteredSnapshots -Needle $q
            $matchesFound.Count | Should -Be 1
            $matchesFound[0].Path | Should -Be 'new.json'
        }
        $script:SnapshotNotes['old.json'] = 'Trip plan'
        (Get-StudioFilteredSnapshots -Needle 'trip').Count | Should -Be 1
        $script:SelectedSnapshotPath | Should -Be 'old.json'
        $script:SnapshotNotes.Clear()
        (Get-StudioFilteredSnapshots -Needle 'trip').Count | Should -Be 0
        Get-StudioSelectedSnapshotEntry | Should -BeNullOrEmpty
        (Get-StudioFilteredSnapshots -Needle '').Count | Should -Be 2
        $script:SelectedSnapshotPath | Should -Be 'new.json'
    }

    It 'retains a visible selection and replaces one outside the date filter' {
        $script:SelectedSnapshotPath = 'old.json'
        (Get-StudioFilteredSnapshots).Count | Should -Be 2
        $script:SelectedSnapshotPath | Should -Be 'old.json'
        (Get-StudioFilteredSnapshots -Cutoff ([datetime]'2025-05-01')).Count | Should -Be 1
        $script:SelectedSnapshotPath | Should -Be 'new.json'
        $script:SnapshotSearchIndex.Count | Should -Be 0
    }

    It 'moves highlight and keyboard focus without touching unrelated rows' {
        $script:P = @{ BorderSoft = 'normal'; Accent = 'active' }
        $script:SnapshotRows = @{
            'new.json' = @{ Selected = $true; TabStop = $true; BorderColor = 'active' }
            'old.json' = @{ Selected = $false; TabStop = $false; BorderColor = 'normal' }
            'other.json' = @{ BorderColor = 'untouched' }
        }
        $script:SnapshotDetailsTimer = [pscustomobject]@{}
        $script:SnapshotDetailsTimer | Add-Member ScriptMethod Start { }
        $script:SnapshotDetailsTimer | Add-Member ScriptMethod Stop { }
        Select-StudioSnapshotRow -Path 'old.json'
        $script:SnapshotRows['old.json'].Selected | Should -BeTrue
        $script:SnapshotRows['new.json'].TabStop | Should -BeFalse
        $script:SnapshotRows['other.json'].BorderColor | Should -Be 'untouched'
    }

    It 'replaces the previous comparison and includes developer folders for older snapshots' {
        $script:DetailBaseText = 'Preview'
        $script:CompareEntries = @($script:Snapshots[1], $script:Snapshots[0])
        $script:Ui = @{ DetailCompare = @{ SelectedIndex = 0 }; DetailText = @{ Text = '' } }
        Show-StudioSnapshotComparison
        $script:Ui.DetailText.Text | Should -Match 'Documents'
        $script:Ui.DetailText.Text | Should -Match 'Project'
        $script:Ui.DetailCompare.SelectedIndex = 1
        Show-StudioSnapshotComparison
        $script:Ui.DetailText.Text | Should -Not -Match 'Documents'
        $script:Ui.DetailText.Text | Should -Match 'No differences'
        $script:Ui.DetailCompare.SelectedIndex = -1
        Show-StudioSnapshotComparison
        $script:Ui.DetailText.Text | Should -Be 'Preview'
    }
}

Describe 'Studio background history reads' {
    BeforeEach {
        $script:Snapshots = @()
        $script:SnapshotSearchIndex = [System.Collections.Generic.List[string]]::new()
        $script:StudioJobs = @{}
        $script:PageLoaded = @{}
        $script:CurrentPage = 'Dashboard'
        $script:HistoryLoaded = $false
        $script:SnapshotSearchIndex.Add('stale')
    }
    AfterEach { Stop-StudioWorker -Name 'History' }

    It 'coalesces refreshes into a single retry and invalidates the old search data' {
        Start-StudioHistoryRefresh
        $job = $script:StudioJobs.History
        Start-StudioHistoryRefresh
        Start-StudioHistoryRefresh
        $script:StudioJobs.History | Should -Be $job
        $job.Handle.AsyncWaitHandle.WaitOne(5000) | Should -BeTrue
        Update-StudioWorkers
        $script:HistoryLoaded | Should -BeFalse
        $script:StudioJobs.History.Handle.AsyncWaitHandle.WaitOne(5000) | Should -BeTrue
        Update-StudioWorkers
        $script:HistoryLoaded | Should -BeTrue
        $script:StudioJobs.Count | Should -Be 0
        $script:Snapshots.Count | Should -Be 2
        $script:Snapshots[0].Path | Should -Be 'one.json'
        $script:SnapshotSearchIndex.Count | Should -Be 0
    }

    It 'discards the pending read when a save or deletion has already refreshed the list' {
        Start-StudioHistoryRefresh
        Refresh-StudioData
        $script:StudioJobs.History.Handle.AsyncWaitHandle.WaitOne(5000) | Should -BeTrue
        Update-StudioWorkers
        $script:Snapshots.Count | Should -Be 1
        $script:Snapshots[0].Path | Should -Be 'changed.json'
    }
}
