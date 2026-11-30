#requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }
<#
    Design system guards.

    The Studio ships 14 palettes and a set of custom-painted controls. These
    tests keep the two things that are easy to break without noticing honest:
    WCAG AA contrast for the text tiers that are used everywhere, and the
    accessibility metadata that makes the painted values readable to Narrator.
#>
BeforeAll {
    Add-Type -AssemblyName System.Drawing
    $script:srcRoot = Join-Path (Split-Path $PSScriptRoot -Parent) 'src'
    . (Join-Path $script:srcRoot 'StudioTheme.ps1')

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
        return [Math]::Round(($first + 0.05) / ($second + 0.05), 2)
    }

    $script:themes = Get-StudioThemeCatalog
    $script:controlsText = [System.IO.File]::ReadAllText((Join-Path $script:srcRoot 'StudioControls.cs'))
    $script:studioText = [System.IO.File]::ReadAllText((Join-Path $script:srcRoot 'Studio-SessionRecovery.ps1'))
}

Describe 'Theme contrast (WCAG 2.2 AA)' {
    It 'every theme keeps subtle labels at 4.5:1 on cards and pages' {
        $failures = foreach ($key in $script:themes.Keys) {
            $palette = $script:themes[$key].Palette
            $card = Get-SRContrastRatio $palette.Subtle $palette.Card
            $page = Get-SRContrastRatio $palette.Subtle $palette.Bg
            if ($card -lt 4.5 -or $page -lt 4.5) { "$key subtle/card=$card subtle/bg=$page" }
        }
        $failures | Should -BeNullOrEmpty
    }

    It 'every theme keeps primary button text at 4.5:1 across the gradient' {
        $failures = foreach ($key in $script:themes.Keys) {
            $palette = $script:themes[$key].Palette
            $label = if ($palette.ContainsKey('AccentText')) { $palette.AccentText } else { $palette.White }
            $start = Get-SRContrastRatio $label $palette.Accent
            $end = Get-SRContrastRatio $label $palette.Accent2
            if ($start -lt 4.5 -or $end -lt 4.5) { "$key accent=$start accent2=$end" }
        }
        $failures | Should -BeNullOrEmpty
    }

    It 'every theme keeps status text at 4.5:1 on its soft fill' {
        $failures = foreach ($key in $script:themes.Keys) {
            $palette = $script:themes[$key].Palette
            $green = Get-SRContrastRatio $palette.Green $palette.GreenSoft
            $amber = Get-SRContrastRatio $palette.Amber $palette.AmberSoft
            $red = Get-SRContrastRatio $palette.Red $palette.RedSoft
            if ($green -lt 4.5 -or $amber -lt 4.5 -or $red -lt 4.5) { "$key green=$green amber=$amber red=$red" }
        }
        $failures | Should -BeNullOrEmpty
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
}

Describe 'Render audit captures the client area' {
    It 'draws the form and crops to the client rectangle' {
        [bool]($script:studioText -match 'function New-StudioClientBitmap') | Should -BeTrue
        [bool]($script:studioText -match 'PointToScreen') | Should -BeTrue
        [bool]($script:studioText -match 'New-StudioClientBitmap') | Should -BeTrue
    }
}
