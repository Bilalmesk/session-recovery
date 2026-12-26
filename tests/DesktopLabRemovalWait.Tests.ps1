# Exercise only the actual read-only helper, never run DesktopLabWorker or an uninstaller.
BeforeAll {
    $workerPath=Join-Path $PSScriptRoot '..\native\installer\DesktopLabWorker.ps1'
    $tokens=$null; $errors=$null
    $ast=[Management.Automation.Language.Parser]::ParseFile($workerPath,[ref]$tokens,[ref]$errors)
    if($errors.Count){throw 'Could not parse the desktop lab worker.'}
    $helpers=@($ast.FindAll({
        param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -ceq 'Wait-DesktopLabRemoval'
    },$true))
    if($helpers.Count -eq 1) { . ([scriptblock]::Create($helpers[0].Extent.Text)) }
    function Invoke-RemovalObservation {
        param([int]$GoneAt,[int]$StartAt=0,[int]$SleepOverrun=0,[int]$ProbeDuration=0)
        $state=@{Elapsed=$StartAt; Polls=[Collections.Generic.List[int]]::new()}
        $path='C:\Synthetic\Lab\Application'
        $probe={
            param($Candidate)
            if($Candidate -cne $path){throw 'Wrong observation path.'}
            $state.Elapsed += $ProbeDuration
            $state.Elapsed -lt $GoneAt
        }.GetNewClosure()
        $pause={
            param($Milliseconds)
            $state.Polls.Add($Milliseconds)
            $state.Elapsed += $Milliseconds+$SleepOverrun
        }.GetNewClosure()
        $elapsed={ $state.Elapsed }.GetNewClosure()
        $removed=Wait-DesktopLabRemoval -Path $path -Probe $probe -Pause $pause -ElapsedMilliseconds $elapsed
        [pscustomobject]@{ Removed=$removed; Elapsed=$state.Elapsed; Polls=$state.Polls.ToArray() }
    }
}
Describe 'Wait for the already running Inno uninstall second phase' {
    It 'does not wait when the root is already absent' {
        $r=Invoke-RemovalObservation 0
        $r.Removed | Should -BeTrue
        $r.Elapsed | Should -Be 0
        $r.Polls.Count | Should -Be 0
    }
    It 'observes delayed cleanup that the old immediate observation would reject' {
        (0 -lt 500) | Should -BeTrue # At parent exit the directory still exists.
        $r=Invoke-RemovalObservation 500
        $r.Removed | Should -BeTrue
        $r.Elapsed | Should -Be 500
        ($r.Polls -join ',') | Should -BeExactly '250,250'
    }
    It 'returns false at the existing 30-second limit if the directory remains' {
        $r=Invoke-RemovalObservation 30001
        $r.Removed | Should -BeFalse
        $r.Elapsed | Should -Be 30000
        $r.Polls.Count | Should -Be 120
        @($r.Polls | Where-Object {$_ -ne 250}).Count | Should -Be 0
    }
    It 'caps the final interval to the one remaining millisecond and accepts an on-time absence' {
        $r=Invoke-RemovalObservation -GoneAt 30000 -StartAt 29999
        $r.Removed | Should -BeTrue
        $r.Elapsed | Should -Be 30000
        ($r.Polls -join ',') | Should -BeExactly '1'
    }
    It 'caps the final interval and rejects residue at the limit' {
        $r=Invoke-RemovalObservation -GoneAt 30001 -StartAt 29999
        $r.Removed | Should -BeFalse
        $r.Elapsed | Should -Be 30000
        ($r.Polls -join ',') | Should -BeExactly '1'
    }
    It 'rejects an absence after a scheduler overrun even though only one millisecond was requested' {
        $r=Invoke-RemovalObservation -GoneAt 30000 -StartAt 29999 -SleepOverrun 1
        $r.Removed | Should -BeFalse
        $r.Elapsed | Should -Be 30001
        ($r.Polls -join ',') | Should -BeExactly '1'
    }
    It 'rejects an absence observed by a path probe that finishes after the deadline' {
        $r=Invoke-RemovalObservation -GoneAt 30000 -StartAt 29999 -ProbeDuration 2
        $r.Removed | Should -BeFalse
        $r.Elapsed | Should -Be 30001
        $r.Polls.Count | Should -Be 0
    }
    It 'uses the real monotonic timer by default without relying on a supplied clock' {
        $state=@{Pauses=0}
        $probe={ param($Candidate) $state.Pauses -eq 0 }.GetNewClosure()
        $pause={ param($Milliseconds) $state.Pauses++ }.GetNewClosure()
        Wait-DesktopLabRemoval -Path 'C:\Synthetic\Lab\Application' -Probe $probe -Pause $pause | Should -BeTrue
        $state.Pauses | Should -Be 1
    }
    It 'does not swallow failed observation or silently report removal' {
        { Wait-DesktopLabRemoval -Path 'C:\Synthetic\Lab\Application' -Probe { throw 'Synthetic inaccessible location.' } -Pause { throw 'Unexpected pause.' } -ElapsedMilliseconds { 0 } } | Should -Throw '*synthetic inaccessible location*'
    }
}
