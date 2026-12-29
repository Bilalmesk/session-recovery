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

    It 'restores exclusion placeholders from their config key, not a translated accessible name' {
        $update = [regex]::Match($script:studioText, 'function Update-StudioPlaceholders\b[\s\S]*?\n\}')
        $update.Success | Should -BeTrue
        [bool]($update.Value -match 'SRPlaceholderKey') | Should -BeTrue
        [bool]($update.Value -notmatch 'ExclusionPlaceholders\[\[string\]\$context\.Input\.AccessibleName\]') | Should -BeTrue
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

Describe 'Themed numeric stepper' {
    It 'replaces the white native spinner with a painted control' {
        $box = [regex]::Match($script:controlsText, 'public class StudioNumberBox\b[\s\S]*?\n    \}')
        $box.Success | Should -BeTrue
        [bool]($box.Value -match 'AccessibleRole = AccessibleRole\.SpinButton') | Should -BeTrue
        [bool]($box.Value -match '_edit\.Multiline = true') | Should -BeTrue
        [bool]($box.Value -match 'DrawLine') | Should -BeTrue
        [bool]($box.Value -match 'CommitEdit') | Should -BeTrue
        $helper = [regex]::Match($script:studioText, 'function New-StudioNumeric\b[\s\S]*?\n\}')
        $helper.Success | Should -BeTrue
        [bool]($helper.Value -match 'SessionRecovery\.Studio\.StudioNumberBox') | Should -BeTrue
        [bool]($helper.Value -notmatch 'System\.Windows\.Forms\.NumericUpDown') | Should -BeTrue
    }
}

Describe 'Native chrome' {
    It 'asks the dark scrollbar theme only when the palette is dark' {
        [bool]($script:controlsText -match 'class StudioNative') | Should -BeTrue
        [bool]($script:controlsText -match 'DarkMode_Explorer') | Should -BeTrue
        [bool]($script:controlsText -match 'SetWindowTheme') | Should -BeTrue
        [bool]($script:studioText -match 'Update-StudioNativeChrome') | Should -BeTrue
        $themeText = [System.IO.File]::ReadAllText((Join-Path $script:srcRoot 'StudioTheme.ps1'))
        [bool]($themeText -match 'function Update-StudioNativeChrome') | Should -BeTrue
        [bool]($themeText -match '\$entry\.Dark') | Should -BeTrue
        [bool]($themeText -match 'Apply-StudioTheme[\s\S]*Update-StudioNativeChrome') | Should -BeTrue
    }
}

Describe 'Keyboard order' {
    It 'assigns TabIndex by visual position after dynamic page content' {
        $order = [regex]::Match($script:studioText, 'function Set-StudioTabOrder\b[\s\S]*?\n\}')
        $order.Success | Should -BeTrue
        [bool]($order.Value -match '\$_\.Top') | Should -BeTrue
        [bool]($order.Value -match '\$_\.Left') | Should -BeTrue
        [bool]($order.Value -match '\$ordered\[\$index\]\.TabIndex = \$index') | Should -BeTrue
        $show = [regex]::Match($script:studioText, 'function Show-StudioPage\b[\s\S]*?\n\}')
        $show.Success | Should -BeTrue
        [bool]($show.Value -match 'Set-StudioTabOrder -Root \$target') | Should -BeTrue
        $batch = [regex]::Match($script:studioText, 'function Add-StudioSnapshotBatch\b[\s\S]*?\n\}')
        $batch.Success | Should -BeTrue
        [bool]($batch.Value -match 'Set-StudioTabOrder -Root \$flow') | Should -BeTrue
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
            $scrollMaximum = [Math]::Max(0, 1200 - $flow.ClientSize.Height)
            ([SessionRecovery.Studio.StudioScroll]::GetWheelTargetY($flow, -120)) | Should -Be 90
            ([SessionRecovery.Studio.StudioScroll]::GetWheelTargetY($flow, -40)) | Should -Be 30
            ([SessionRecovery.Studio.StudioScroll]::GetWheelTargetY($flow, 0)) | Should -Be ([SessionRecovery.Studio.StudioScroll]::NoTarget)
            $flow.AutoScrollPosition = New-Object System.Drawing.Point(0, 900)
            [System.Windows.Forms.Application]::DoEvents()
            $expected = [Math]::Min(990, $scrollMaximum)
            $current = [Math]::Abs($flow.AutoScrollPosition.Y)
            if ($expected -eq $current) {
                ([SessionRecovery.Studio.StudioScroll]::GetWheelTargetY($flow, -120)) | Should -Be ([SessionRecovery.Studio.StudioScroll]::NoTarget)
            } else {
                ([SessionRecovery.Studio.StudioScroll]::GetWheelTargetY($flow, -120)) | Should -Be $expected
            }
            $flow.AutoScrollPosition = New-Object System.Drawing.Point(0, 100000)
            [System.Windows.Forms.Application]::DoEvents()
            ([SessionRecovery.Studio.StudioScroll]::GetWheelTargetY($flow, -120)) | Should -Be ([SessionRecovery.Studio.StudioScroll]::NoTarget)
        } finally {
            $form.Close()
            $form.Dispose()
        }
    }

    It 'clamps absolute keyboard paging targets to the page bounds' {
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
            ([SessionRecovery.Studio.StudioScroll]::GetScrollTargetY($flow, 0)) | Should -Be ([SessionRecovery.Studio.StudioScroll]::NoTarget)
            ([SessionRecovery.Studio.StudioScroll]::GetScrollTargetY($flow, 450)) | Should -Be 450
            $scrollMaximum = [Math]::Max(0, 1200 - $flow.ClientSize.Height)
            ([SessionRecovery.Studio.StudioScroll]::GetScrollTargetY($flow, 100000)) | Should -Be $scrollMaximum
            ([SessionRecovery.Studio.StudioScroll]::GetScrollTargetY($flow, -50)) | Should -Be ([SessionRecovery.Studio.StudioScroll]::NoTarget)
        } finally {
            $form.Close()
            $form.Dispose()
        }
    }
}

Describe 'Smooth scrolling motion' {
    It 'reverses from the visible position and leaves the parent alone during a pending scroll' {
        $form = New-Object System.Windows.Forms.Form
        $panel = New-Object SessionRecovery.Studio.StudioSmoothPanel
        $panel.AutoScroll = $true
        $panel.Size = New-Object System.Drawing.Size(300, 200)
        $panel.AutoScrollMinSize = New-Object System.Drawing.Size(0, 1600)
        $form.Controls.Add($panel)
        try {
            $form.Show()
            [System.Windows.Forms.Application]::DoEvents()
            $panel.AutoScrollPosition = New-Object System.Drawing.Point(0, 400)
            if ([SessionRecovery.Studio.StudioSmoothScroll]::AnimationsEnabled) {
                1..6 | ForEach-Object {
                    [SessionRecovery.Studio.StudioSmoothScroll]::ScrollBy($panel, -120) | Should -BeTrue
                }
            }
            [SessionRecovery.Studio.StudioSmoothScroll]::ScrollBy($panel, 120) | Should -BeTrue
            $deadline = [DateTime]::UtcNow.AddSeconds(2)
            while ($panel.AutoScrollPosition.Y -ne -310 -and [DateTime]::UtcNow -lt $deadline) {
                [System.Windows.Forms.Application]::DoEvents()
                Start-Sleep -Milliseconds 10
            }
            $panel.AutoScrollPosition.Y | Should -Be -310
        } finally { $form.Dispose() }
    }

    It 'keeps a running timer on input and clamps the destination again on ticks' {
        $motion = [regex]::Match($script:controlsText, 'public static class StudioSmoothScroll[\s\S]*?\n    \}').Value
        $motion | Should -Match 'state.Timer.Tick[\s\S]+state.Target = StudioScroll.Clamp'
        $motion | Should -Match 'if \(!state.Animating\)[^}]*state.Timer.Start'
    }

    It 'eases toward the wheel target and settles exactly at it' {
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
        $flow.AutoScrollMinSize = New-Object System.Drawing.Size(0, 1200)
        [void]$form.Controls.Add($flow)
        try {
            $form.Show()
            [System.Windows.Forms.Application]::DoEvents()
            ([SessionRecovery.Studio.StudioSmoothScroll]::ScrollBy($flow, -120)) | Should -BeTrue
            $samples = New-Object System.Collections.Generic.List[int]
            $deadline = [DateTime]::UtcNow.AddSeconds(2)
            while ([Math]::Abs($flow.AutoScrollPosition.Y) -ne 90 -and [DateTime]::UtcNow -lt $deadline) {
                [System.Windows.Forms.Application]::DoEvents()
                Start-Sleep -Milliseconds 10
                $samples.Add([Math]::Abs($flow.AutoScrollPosition.Y))
            }
            ([Math]::Abs($flow.AutoScrollPosition.Y)) | Should -Be 90
            if ([SessionRecovery.Studio.StudioSmoothScroll]::AnimationsEnabled) {
                @($samples | Where-Object { $_ -gt 0 -and $_ -lt 90 }).Count | Should -BeGreaterThan 0 -Because 'the scroll should animate, not jump'
            }
        } finally {
            $form.Close()
            $form.Dispose()
        }
    }

    It 'scrolls to an absolute target for keyboard paging' {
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
        $flow.AutoScrollMinSize = New-Object System.Drawing.Size(0, 1200)
        [void]$form.Controls.Add($flow)
        try {
            $form.Show()
            [System.Windows.Forms.Application]::DoEvents()
            ([SessionRecovery.Studio.StudioSmoothScroll]::ScrollTo($flow, 450)) | Should -BeTrue
            $deadline = [DateTime]::UtcNow.AddSeconds(2)
            while ([Math]::Abs($flow.AutoScrollPosition.Y) -ne 450 -and [DateTime]::UtcNow -lt $deadline) {
                [System.Windows.Forms.Application]::DoEvents()
                Start-Sleep -Milliseconds 10
            }
            ([Math]::Abs($flow.AutoScrollPosition.Y)) | Should -Be 450
        } finally {
            $form.Close()
            $form.Dispose()
        }
    }
}

Describe 'Hover transitions' {
    It 'fades button and nav hover states instead of snapping' {
        [bool]($script:controlsText -match 'class StudioButton[\s\S]*_hoverAmount') | Should -BeTrue
        [bool]($script:controlsText -match 'class StudioNavButton[\s\S]*_hoverAmount') | Should -BeTrue
        [bool]($script:controlsText -match 'Draw\.Blend') | Should -BeTrue
        [bool]($script:controlsText -match 'StartHoverAnimation') | Should -BeTrue
    }
}

Describe 'Diagnostics scrolling' {
    It 'keeps the checks on the page scroll surface instead of a nested list' {
        [bool]($script:studioText -match '\$diagCheckFlow\.AutoScroll = \$false') | Should -BeTrue
        [bool]($script:studioText -match 'function Resize-StudioDiagnosticChecks') | Should -BeTrue
        [bool]($script:studioText -match 'Resize-StudioDiagnosticChecks -CardWidth \$width') | Should -BeTrue
    }

    It 'lets the wheel continue to an outer page when a nested list cannot move' {
        $handler = [regex]::Match($script:studioText, 'Add-StudioWheelForwarding\b[\s\S]*?\n\}')
        $handler.Success | Should -BeTrue
        [bool]($handler.Value -match 'Walk outward') | Should -BeTrue
        [bool]($handler.Value -match 'while \(\$null -ne \$walk\)') | Should -BeTrue
        [bool]($handler.Value -match 'StudioSmoothScroll') | Should -BeTrue
        [bool]($handler.Value -match 'HandledMouseEventArgs') | Should -BeTrue
    }
}

Describe 'Numeric field wheel' {
    It 'scrolls the page when the wheel reaches the focused multiline edit' {
        if (-not ('StudioWheelProbe' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class StudioWheelProbe {
    [DllImport("user32.dll")]
    public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}
'@
        }
        $form = New-Object System.Windows.Forms.Form
        $form.ClientSize = New-Object System.Drawing.Size(420, 300)
        $panel = New-Object SessionRecovery.Studio.StudioSmoothFlowPanel
        $panel.Dock = [System.Windows.Forms.DockStyle]::Fill
        $panel.AutoScroll = $true
        $panel.WrapContents = $false
        $panel.FlowDirection = [System.Windows.Forms.FlowDirection]::TopDown
        $box = New-Object SessionRecovery.Studio.StudioNumberBox
        $box.Minimum = 0
        $box.Maximum = 999
        $box.Value = 5
        [void]$panel.Controls.Add($box)
        $spacer = New-Object System.Windows.Forms.Panel
        $spacer.Size = New-Object System.Drawing.Size(180, 1100)
        [void]$panel.Controls.Add($spacer)
        [void]$form.Controls.Add($panel)
        try {
            $form.Show()
            [System.Windows.Forms.Application]::DoEvents()
            $edit = $box.Controls[0]
            $edit.Focus()
            [System.Windows.Forms.Application]::DoEvents()
            $before = [Math]::Abs($panel.AutoScrollPosition.Y)
            $wparam = [IntPtr]([int64]-120 -shl 16)
            $screen = $edit.PointToScreen((New-Object System.Drawing.Point(4, 4)))
            $lparam = [IntPtr](($screen.Y -shl 16) -bor ($screen.X -band 0xFFFF))
            [void][StudioWheelProbe]::SendMessage($edit.Handle, 0x020A, $wparam, $lparam)
            $deadline = [DateTime]::UtcNow.AddSeconds(2)
            while ([Math]::Abs($panel.AutoScrollPosition.Y) -ne 90 -and [DateTime]::UtcNow -lt $deadline) {
                [System.Windows.Forms.Application]::DoEvents()
                Start-Sleep -Milliseconds 10
            }
            $after = [Math]::Abs($panel.AutoScrollPosition.Y)
            ($after - $before) | Should -Be 90
            $box.Value | Should -Be 5
        } finally {
            $form.Dispose()
        }
    }
}

Describe 'Native page surfaces' {
    It 'uses smooth panels for page scrolling and the snapshot flow' {
        [bool]($script:studioText -match 'New-Object SessionRecovery\.Studio\.StudioSmoothPanel') | Should -BeTrue
        [bool]($script:studioText -match 'New-Object SessionRecovery\.Studio\.StudioSmoothFlowPanel') | Should -BeTrue
        [bool]($script:controlsText -match 'class StudioSmoothPanel\s*:\s*Panel') | Should -BeTrue
        [bool]($script:controlsText -match 'class StudioSmoothFlowPanel\s*:\s*FlowLayoutPanel') | Should -BeTrue
        [bool]($script:controlsText -match 'class StudioSmoothScroll') | Should -BeTrue
    }

    It 'reflows live while the window edge is dragged' {
        [bool]($script:studioText -match '\$script:ResizeLayoutTimer') | Should -BeTrue
        [bool]($script:studioText -match 'Interval = 40') | Should -BeTrue
        [bool]($script:studioText -match 'ResumeLayout\(\$false\)') | Should -BeTrue
    }

    It 'asks DWM for a dark title bar on dark themes' {
        [bool]($script:controlsText -match 'SetDarkTitleBar') | Should -BeTrue
        [bool]($script:controlsText -match 'DwmSetWindowAttribute') | Should -BeTrue
        $themeText = [System.IO.File]::ReadAllText((Join-Path $script:srcRoot 'StudioTheme.ps1'))
        [bool]($themeText -match 'SetDarkTitleBar') | Should -BeTrue
    }
}

Describe 'Page keyboard scrolling' {
    It 'maps Page Up, Page Down, Home and End to the current page' {
        [bool]($script:studioText -match 'function Scroll-StudioCurrentPage') | Should -BeTrue
        [bool]($script:studioText -match 'function Test-StudioTextInputFocus') | Should -BeTrue
        [bool]($script:studioText -match 'Scroll-StudioCurrentPage -Mode \$scrollMode') | Should -BeTrue
        [bool]($script:studioText -match 'Test-StudioTextInputFocus -Form \$form') | Should -BeTrue
    }
}

Describe 'Diagnostics report export' {
    It 'saves the generated report next to the logs' {
        [bool]($script:studioText -match 'DiagSaveReport') | Should -BeTrue
        [bool]($script:studioText -match 'BtnSaveReport') | Should -BeTrue
        [bool]($script:studioText -match 'Get-SRLogDirectory') | Should -BeTrue
        [bool]($script:studioText -match 'ToastReportSaved') | Should -BeTrue
    }
}
