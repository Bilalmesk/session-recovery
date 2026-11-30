#requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }
<#
    Design system guards.

    The Studio ships 14 palettes and a set of custom-painted controls. These
    tests keep the two things that are easy to break without noticing honest:
    WCAG AA contrast for every text pair the UI actually uses, and the
    accessibility metadata that makes the painted values readable to Narrator.
#>
BeforeAll {
    Add-Type -AssemblyName System.Drawing
    Add-Type -AssemblyName System.Windows.Forms
    $script:srcRoot = Join-Path (Split-Path $PSScriptRoot -Parent) 'src'
    . (Join-Path $script:srcRoot 'StudioTheme.ps1')
    if (-not ('SessionRecovery.Studio.StudioToggle' -as [type])) {
        Add-Type -Path (Join-Path $script:srcRoot 'StudioControls.cs') -ReferencedAssemblies 'System.Windows.Forms', 'System.Drawing'
    }

    function Get-SRLuminance([System.Drawing.Color]$Color) {
        $channels = @($Color.R, $Color.G, $Color.B) | ForEach-Object {
            $value = $_ / 255.0
            if ($value -le 0.03928) { $value / 12.92 } else { [Math]::Pow((($value + 0.055) / 1.055), 2.4) }
        }
        return (0.2126 * $channels[0] + 0.7152 * $channels[1] + 0.0722 * $channels[2])
    }

    function Get-SRContrastRatio($Foreground, $Background) {
        $first = Get-SRLuminance $Foreground
        $second = Get-SRLuminance $Background
        if ($first -lt $second) { $swap = $first; $first = $second; $second = $swap }
        return (($first + 0.05) / ($second + 0.05))
    }

    $script:themes = Get-StudioThemeCatalog
    $script:controlsText = [System.IO.File]::ReadAllText((Join-Path $script:srcRoot 'StudioControls.cs'))
    $script:studioText = [System.IO.File]::ReadAllText((Join-Path $script:srcRoot 'Studio-SessionRecovery.ps1'))
}

Describe 'Theme contrast (WCAG 2.2 AA)' {
    It 'every theme keeps subtle labels at 4.5:1 on cards, pages and the sidebar' {
        $failures = foreach ($key in $script:themes.Keys) {
            $palette = $script:themes[$key].Palette
            $card = Get-SRContrastRatio $palette.Subtle $palette.Card
            $page = Get-SRContrastRatio $palette.Subtle $palette.Bg
            $sidebar = Get-SRContrastRatio $palette.Subtle $palette.Sidebar
            if ($card -lt 4.5 -or $page -lt 4.5 -or $sidebar -lt 4.5) {
                '{0} subtle/card={1:N2} subtle/bg={2:N2} subtle/sidebar={3:N2}' -f $key, $card, $page, $sidebar
            }
        }
        $failures | Should -BeNullOrEmpty
    }

    It 'every theme keeps primary button text at 4.5:1 in normal, hover and pressed states' {
        $failures = foreach ($key in $script:themes.Keys) {
            $palette = $script:themes[$key].Palette
            $label = if ($palette.ContainsKey('AccentText')) { $palette.AccentText } else { $palette.White }
            $states = @(
                @{ Name = 'accent'; Color = $palette.Accent },
                @{ Name = 'accent2'; Color = $palette.Accent2 },
                @{ Name = 'hover'; Color = $palette.AccentHover },
                @{ Name = 'pressed'; Color = $palette.AccentPressed }
            )
            $bad = @()
            foreach ($state in $states) {
                $ratio = Get-SRContrastRatio $label $state.Color
                if ($ratio -lt 4.5) { $bad += ('{0}={1:N2}' -f $state.Name, $ratio) }
            }
            if ($bad.Count -gt 0) { "$key $($bad -join ' ')" }
        }
        $failures | Should -BeNullOrEmpty
    }

    It 'every theme keeps status text at 4.5:1 on its soft fill and on cards' {
        $failures = foreach ($key in $script:themes.Keys) {
            $palette = $script:themes[$key].Palette
            $bad = @()
            foreach ($pair in @(
                @{ Name = 'green/soft'; Fore = $palette.Green; Back = $palette.GreenSoft },
                @{ Name = 'amber/soft'; Fore = $palette.Amber; Back = $palette.AmberSoft },
                @{ Name = 'red/soft'; Fore = $palette.Red; Back = $palette.RedSoft },
                @{ Name = 'green/card'; Fore = $palette.Green; Back = $palette.Card },
                @{ Name = 'amber/card'; Fore = $palette.Amber; Back = $palette.Card },
                @{ Name = 'red/card'; Fore = $palette.Red; Back = $palette.Card }
            )) {
                $ratio = Get-SRContrastRatio $pair.Fore $pair.Back
                if ($ratio -lt 4.5) { $bad += ('{0}={1:N2}' -f $pair.Name, $ratio) }
            }
            if ($bad.Count -gt 0) { "$key $($bad -join ' ')" }
        }
        $failures | Should -BeNullOrEmpty
    }

    It 'every theme keeps the pinned badge ink readable on its soft fill' {
        $failures = foreach ($key in $script:themes.Keys) {
            $palette = $script:themes[$key].Palette
            $ink = if ($palette.ContainsKey('AccentInk')) { $palette.AccentInk } else { $palette.Accent }
            $ratio = Get-SRContrastRatio $ink $palette.AccentSoft
            if ($ratio -lt 4.5) { "$key pinned=$ratio" }
        }
        $failures | Should -BeNullOrEmpty
    }
}

Describe 'Theme transitions' {
    It 'maps light-theme colors by role when switching themes' {
        function New-StudioThemeTree($palette) {
            $root = New-Object System.Windows.Forms.Panel
            $card = New-Object SessionRecovery.Studio.StudioCard
            $card.FillColor = $palette.Card
            $card.BorderColor = $palette.BorderSoft
            [void]$root.Controls.Add($card)
            $toggle = New-Object SessionRecovery.Studio.StudioToggle
            $toggle.ThumbColor = $palette.White
            $toggle.OnColor = $palette.Accent
            [void]$root.Controls.Add($toggle)
            $button = New-Object SessionRecovery.Studio.StudioButton
            $button.FillColor = $palette.Accent
            $button.TextColor = $palette.AccentText
            [void]$root.Controls.Add($button)
            $row = New-Object SessionRecovery.Studio.StudioSnapshotRow
            $row.AccentColor = $palette.AccentInk
            [void]$root.Controls.Add($row)
            return [pscustomobject]@{ Root = $root; Card = $card; Toggle = $toggle; Button = $button; Row = $row }
        }

        $daylight = Get-StudioPalette -Theme Daylight

        $script:P = $daylight
        $script:ThemeKey = 'Daylight'
        $tree = New-StudioThemeTree $daylight
        [void](Apply-StudioTheme -Theme Sakura -Root $tree.Root)
        $sakura = Get-StudioPalette -Theme Sakura
        $tree.Card.FillColor.ToArgb() | Should -Be $sakura.Card.ToArgb() -Because 'a light card must stay a card'
        $tree.Toggle.ThumbColor.ToArgb() | Should -Be $sakura.White.ToArgb() -Because 'the thumb is white, not card text'
        $tree.Button.TextColor.ToArgb() | Should -Be $sakura.AccentText.ToArgb() -Because 'button text is AccentText'
        $tree.Row.AccentColor.ToArgb() | Should -Be $sakura.AccentInk.ToArgb() -Because 'pinned ink follows its own role'

        $script:P = $daylight
        $script:ThemeKey = 'Daylight'
        $tree2 = New-StudioThemeTree $daylight
        [void](Apply-StudioTheme -Theme Aurora -Root $tree2.Root)
        $aurora = Get-StudioPalette -Theme Aurora
        $tree2.Card.FillColor.ToArgb() | Should -Be $aurora.Card.ToArgb()
        $tree2.Toggle.ThumbColor.ToArgb() | Should -Be $aurora.White.ToArgb()
        $tree2.Button.TextColor.ToArgb() | Should -Be $aurora.AccentText.ToArgb()
        $tree2.Row.AccentColor.ToArgb() | Should -Be $aurora.AccentInk.ToArgb()
    }
}

Describe 'Painted controls expose their values' {
    It '<Control> sets an accessible role and name' -ForEach @(
        @{ Control = 'StudioStatCard' }
        @{ Control = 'StudioRing' }
        @{ Control = 'StudioBadge' }
        @{ Control = 'StudioSparkline' }
        @{ Control = 'StudioProgress' }
    ) {
        $match = [regex]::Match($script:controlsText, "public class $Control\b[\s\S]*?\n    \}")
        $match.Success | Should -BeTrue -Because "$Control should exist"
        [bool]($match.Value -match 'AccessibleRole\s*=') | Should -BeTrue -Because "$Control should set a role"
        [bool]($match.Value -match 'AccessibleName\s*=') | Should -BeTrue -Because "$Control should set a name"
    }

    It 'the toggle draws a focus cue and repaints when focus changes' {
        $match = [regex]::Match($script:controlsText, 'public class StudioToggle\b[\s\S]*?\n    \}')
        $match.Success | Should -BeTrue
        [bool]($match.Value -match 'protected override void OnGotFocus') | Should -BeTrue
        [bool]($match.Value -match 'protected override void OnLostFocus') | Should -BeTrue
        [bool]($match.Value -match 'Focused') | Should -BeTrue
        [bool]($match.Value -match 'DrawFocusRectangle') | Should -BeTrue
    }

    It 'nav buttons draw a focus cue and repaint on focus' {
        $match = [regex]::Match($script:controlsText, 'public class StudioNavButton\b[\s\S]*?\n    \}')
        $match.Success | Should -BeTrue
        [bool]($match.Value -match 'protected override void OnGotFocus') | Should -BeTrue
        [bool]($match.Value -match 'protected override void OnLostFocus') | Should -BeTrue
        [bool]($match.Value -match 'Focused') | Should -BeTrue
        [bool]($match.Value -match 'DrawFocusRectangle') | Should -BeTrue
    }

    It 'keeps the toggle focus cue inside the control' {
        $toggle = New-Object SessionRecovery.Studio.StudioToggle
        $toggle.Size = New-Object System.Drawing.Size(46, 26)
        $bounds = $toggle.FocusCueBounds
        $bounds.Width | Should -BeGreaterThan 0
        $bounds.Height | Should -BeGreaterThan 0
        $toggle.ClientRectangle.Contains($bounds) | Should -BeTrue
    }

    It 'paints visible pixels for the toggle focus cue' {
        $toggle = New-Object SessionRecovery.Studio.StudioToggle
        $toggle.Size = New-Object System.Drawing.Size(46, 26)
        $toggle.FocusColor = [System.Drawing.Color]::White
        $canvas = [System.Drawing.Color]::FromArgb(18, 25, 36)
        $bitmap = New-Object System.Drawing.Bitmap(46, 26)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $graphics.Clear($canvas)
        $toggle.DrawFocusCue($graphics, $canvas)
        $graphics.Dispose()
        $different = 0
        for ($x = 0; $x -lt $bitmap.Width; $x++) {
            for ($y = 0; $y -lt $bitmap.Height; $y++) {
                if ($bitmap.GetPixel($x, $y).ToArgb() -ne $canvas.ToArgb()) { $different++ }
            }
        }
        $bitmap.Dispose()
        $different | Should -BeGreaterThan 0
    }
}

Describe 'Render audit captures the client area' {
    It 'draws the form and crops to the client rectangle' {
        [bool]($script:studioText -match 'function New-StudioClientBitmap') | Should -BeTrue
        [bool]($script:studioText -match 'PointToScreen') | Should -BeTrue
        [bool]($script:studioText -match 'New-StudioClientBitmap') | Should -BeTrue
    }
}
