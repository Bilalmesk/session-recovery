#requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }
<#
    Smoothness guards.

    These are structural assertions around the UI hot paths that are easy to
    regress: wheel forwarding for rows created after a page is shown, O(1)
    handler guards that do not retain disposed controls, search debouncing,
    one layout pass per snapshot build, and no forced process probes on refresh.
#>
BeforeAll {
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -AssemblyName System.Drawing
    $script:srcRoot = Join-Path (Split-Path $PSScriptRoot -Parent) 'src'
    $script:studioText = [System.IO.File]::ReadAllText((Join-Path $script:srcRoot 'Studio-SessionRecovery.ps1'))
    $script:controlsText = [System.IO.File]::ReadAllText((Join-Path $script:srcRoot 'StudioControls.cs'))
    if (-not ('SessionRecovery.Studio.StudioToggle' -as [type])) {
        Add-Type -Path (Join-Path $script:srcRoot 'StudioControls.cs') -ReferencedAssemblies 'System.Windows.Forms', 'System.Drawing'
    }
}

Describe 'Snapshot list smoothness' {
    It 'forwards the wheel over snapshot rows built after the page is shown' {
        $forwarding = [regex]::Match($script:studioText, 'function Add-StudioWheelForwarding\b[\s\S]*?\n\}')
        $forwarding.Success | Should -BeTrue
        [bool]($forwarding.Value -match 'StudioSnapshotRow') | Should -BeTrue
        $batch = [regex]::Match($script:studioText, 'function Add-StudioSnapshotBatch\b[\s\S]*?\n\}')
        $batch.Success | Should -BeTrue
        [bool]($batch.Value -match 'Add-StudioWheelForwarding\s+-Panel\s+\$row') | Should -BeTrue
    }

    It 'debounces snapshot search instead of rebuilding on every keystroke' {
        $handler = [regex]::Match($script:studioText, '\$snapSearch\.Add_TextChanged\(\{[\s\S]*?\n\}\)')
        $handler.Success | Should -BeTrue
        [bool]($handler.Value -match '\$script:SnapshotSearchTimer\.Start\(\)') | Should -BeTrue
        [bool]($handler.Value -notmatch 'Refresh-StudioSnapshotRows') | Should -BeTrue
        [bool]($script:studioText -match 'SnapshotSearchTimer\.Interval\s*=\s*1[5-9]\d|SnapshotSearchTimer\.Interval\s*=\s*2\d\d') | Should -BeTrue
    }
}

Describe 'Handler guards' {
    It 'marks controls in a weak side table instead of a global control list' {
        [bool]($script:studioText -match 'StudioGuard\]::MarkFocus') | Should -BeTrue
        [bool]($script:studioText -match 'StudioGuard\]::MarkWheel') | Should -BeTrue
        [bool]($script:studioText -notmatch 'FocusGuardedControls') | Should -BeTrue
        [bool]($script:studioText -notmatch 'WheelForwarded\s*=') | Should -BeTrue
        [bool]($script:controlsText -match 'ConditionalWeakTable<Control, State>') | Should -BeTrue
    }

    It 'does not force scheduled-task and process probes on a data refresh' {
        $refresh = [regex]::Match($script:studioText, 'function Refresh-StudioData\b[\s\S]*?\n\}')
        $refresh.Success | Should -BeTrue
        [bool]($refresh.Value -notmatch 'Refresh-StudioSidebar\s+-Force') | Should -BeTrue
    }
}

Describe 'Toggle motion' {
    It 'animates the switch thumb over a short interval' {
        $toggle = [regex]::Match($script:controlsText, 'public class StudioToggle\b[\s\S]*?\n    \}')
        $toggle.Success | Should -BeTrue
        [bool]($toggle.Value -match '_thumbPosition') | Should -BeTrue
        [bool]($toggle.Value -match 'System\.Windows\.Forms\.Timer') | Should -BeTrue
        [bool]($toggle.Value -match 'StartThumbAnimation') | Should -BeTrue
    }
}

Describe 'Wheel target math' {
    It 'returns a real target for a populated FlowLayoutPanel' {
        $form = New-Object System.Windows.Forms.Form
        $form.ShowInTaskbar = $false
        $form.StartPosition = 'Manual'
        $form.Location = New-Object System.Drawing.Point(-4000, -4000)
        $form.Size = New-Object System.Drawing.Size(420, 360)
        $flow = New-Object System.Windows.Forms.FlowLayoutPanel
        $flow.AutoScroll = $true
        $flow.FlowDirection = 'TopDown'
        $flow.WrapContents = $false
        $flow.Size = New-Object System.Drawing.Size(400, 300)
        1..20 | ForEach-Object {
            $label = New-Object System.Windows.Forms.Label
            $label.Size = New-Object System.Drawing.Size(380, 60)
            $label.Text = "Row $_"
            [void]$flow.Controls.Add($label)
        }
        [void]$form.Controls.Add($flow)
        try {
            $form.Show()
            [System.Windows.Forms.Application]::DoEvents()
            [System.Windows.Forms.Application]::DoEvents()
            ([SessionRecovery.Studio.StudioScroll]::GetWheelTargetY($flow, -120)) | Should -Be 90
            $flow.AutoScrollPosition = New-Object System.Drawing.Point(0, 900)
            [System.Windows.Forms.Application]::DoEvents()
            ([SessionRecovery.Studio.StudioScroll]::GetWheelTargetY($flow, -120)) | Should -Be 917
            $flow.AutoScrollPosition = New-Object System.Drawing.Point(0, 100000)
            [System.Windows.Forms.Application]::DoEvents()
            ([SessionRecovery.Studio.StudioScroll]::GetWheelTargetY($flow, -120)) | Should -Be ([SessionRecovery.Studio.StudioScroll]::NoTarget)
        } finally {
            $form.Close()
            $form.Dispose()
        }
    }
}
