# Session Recovery — whole-project audit

- **Date:** 30 November 2026
- **Build audited:** `main` @ `b4fb7e4` (post-4.0.1 updater fix)
- **Scope:** design, UI/UX, accessibility, motion, performance, architecture, packaging, tests
- **Method:** design/UX/accessibility/performance skill review, source inspection, palette contrast computation, screenshot and UI-audit artifact review
- **Product code:** unchanged during the audit; the remediation listed below was applied afterwards

---

## Remediation (same day)

The highest-value findings were implemented after the audit pass:

| Finding | Status |
| --- | --- |
| H1 screen-reader metadata | **Fixed.** `StudioStatCard`, `StudioRing`, `StudioBadge`, `StudioSparkline` and `StudioProgress` now set `AccessibleRole`/`AccessibleName`, and the names track value changes. |
| H2 invisible toggle focus | **Fixed.** `StudioToggle` draws a theme-aware focus rectangle and repaints on focus. Tab order still follows creation order; an explicit per-page order is still recommended. |
| H3 contrast | **Fixed.** `Subtle`, primary-button gradients and light-theme status colors were retuned; all 14 themes now pass 4.5:1 for the audited pairs. |
| H4 visual audit | **Partly fixed.** Captures are now cropped to the client area (no titlebar offset, no bottom loss) and a card-fill check runs on every top-view page. `DrawToBitmap` still omits some custom-painted children on scrolled pages, so PNGs remain a partial view; use the live window for pixel review. |
| M1 first-run Dashboard | **Fixed.** One primary CTA, an amber `ATTENTION`/setup hero instead of `AT RISK`, no provisional/crash line on an empty profile, and an inline capture button in the empty timeline. |

Verification: **466/466 Pester tests pass under Pester 6.2.0** (including the design-system and smoothness guards). The full 9-language UI audit passes: **18/18 render passes** (top and bottom) at 1024×661, 0 failures.

---

## Executive summary

Session Recovery is in good shape. The app has a clear product promise, a coherent visual language across 14 themes, real localization in 9 languages, hardened update handling, and a serious test suite (454 Pester tests plus a CI layout audit). There are no Critical findings in this pass.

The main risks, **as audited**, were concentrated in four areas:

1. **Accessibility of the custom-painted UI.** The recovery score, stat cards, badges, sparkline and progress bar are drawn pixels, not controls. They had no accessible names or roles, so Narrator saw empty panes. Toggles also had no visible keyboard focus.
2. **Text contrast.** `Subtle` text failed WCAG AA in every one of the 14 themes (3.36–3.91 on cards). Two themes also failed on primary buttons, and four themes failed on status badges.
3. **First-run Dashboard clarity.** The screen said the same thing three ways, showed two identical primary "Capture now" buttons, and mixed two status vocabularies ("ATTENTION" vs "AT RISK").
4. **Visual verification was unreliable.** The audit screenshots included the OS titlebar and cropped the bottom 28 px, and `DrawToBitmap` intermittently dropped custom-painted card surfaces. The geometry-only audit still reported OK. The screenshots cannot currently be used as a visual gate.

Architecture and performance are acceptable for the product's scale, but the largest files are now very large (`SessionRecovery.psm1` 10,642 lines, `Strings.ps1` 4,858, `Studio-SessionRecovery.ps1` 6,074) and snapshot listing re-parses every JSON file on each refresh. Both are worth addressing before the next major feature.

---

## Findings by severity

### Critical

None.

### High

#### H1. Core status content is invisible to screen readers

**Status:** fixed in the remediation pass (see above).

Custom controls paint their content in `OnPaint` but expose nothing through MSAA/UIA:

| Control | Painted content | Accessibility metadata |
| --- | --- | --- |
| `StudioRing` | recovery score, "RECOVERY SCORE" caption | none (`StudioControls.cs:470`) |
| `StudioStatCard` | title, value, detail | none (`StudioControls.cs:412`) |
| `StudioBadge` | status word | `Text` set, no role/name (`StudioControls.cs:540`) |
| `StudioSparkline` | trend line | none (`StudioControls.cs:712`) |
| `StudioProgress` | progress bar | none (`StudioControls.cs:762`) |

Only `StudioSnapshotRow` sets accessibility metadata (`AccessibleRole = ListItem`, `TabStop = true` — `StudioControls.cs:150-151`). The result is that the most important information on the Dashboard — the score, "AT RISK", snapshot/app/tab/storage counts — is silent to a screen reader, while the surrounding labels are read normally.

- **WCAG:** 1.1.1 (non-text content), 1.3.1 (info and relationships), 4.1.2 (name, role, value)
- **Fix:** set `AccessibleRole` and `AccessibleName` (and update them when values change) on each control, or mirror the same text into an off-screen/`AccessibleDescription` summary. A single hidden summary label per page is a cheap fallback: "Recovery score 0, not ready. 0 snapshots, 0 apps captured, 0 browser tabs, 0 B stored."

#### H2. Keyboard focus is invisible on toggles, and tab order is implicit

**Status:** focus cue fixed; tab order still implicit.

`StudioToggle` enables `UserPaint` and fully overrides `OnPaint` without drawing a focus cue (`StudioControls.cs:368-407`). The stock `CheckBox` focus rectangle is therefore suppressed. It also does not override `OnGotFocus`/`OnLostFocus`, so focus changes do not even trigger a repaint.

There is no explicit `TabIndex` anywhere in the Studio or restore window (grep finds only `TabStop` on the snapshot row). Tab order is whatever creation order produces, which is fragile on dense pages like Settings.

- **WCAG:** 2.4.7 (focus visible), 2.4.3 (focus order)
- **Evidence:** toggles are used for "Reopen captured browser tabs", "Save a safety snapshot before every restore", "Capture window thumbnails", "Gzip snapshot files", "Encrypt snapshot files", "Remember virtual desktops" (`Studio-SessionRecovery.ps1:3743, 3755, 3890-3905`).
- **Fix:** draw the focus rectangle inside the control's client area in `OnPaint` when `Focused`, and call `Invalidate()` in `OnGotFocus`/`OnLostFocus`. Assign `TabIndex` per page in reading order.

#### H3. Secondary text fails AA contrast in all 14 themes

**Status:** fixed in the remediation pass; every audited pair now clears 4.5:1.

Computed with the WCAG 2.x relative-luminance formula from `StudioTheme.ps1`:

| Theme | Primary button (text on `Accent`→`Accent2`) | `Subtle` on `Card` | `Subtle` on `Bg` | Status badge (min of green/amber/red on soft fill) |
| --- | --- | --- | --- | --- |
| Aqua | 5.40 ✓ | 3.91 ✗ | 4.39 ✗ | 5.38 ✓ |
| Aurora | 4.54 ✓ | 3.49 ✗ | 3.88 ✗ | 5.47 ✓ |
| Daylight | **3.64 ✗** | 3.70 ✗ | 3.45 ✗ | **4.12 ✗** |
| Ember | 7.29 ✓ | 3.36 ✗ | 3.72 ✗ | 5.21 ✓ |
| Forest | 8.01 ✓ | 3.51 ✗ | 3.99 ✗ | 5.56 ✓ |
| Frostbite | 7.40 ✓ | 3.88 ✗ | 4.28 ✗ | 5.48 ✓ |
| Magma | 6.01 ✓ | 3.71 ✗ | 4.05 ✗ | 5.05 ✓ |
| Midnight | 5.40 ✓ | 3.65 ✗ | 4.07 ✗ | 5.38 ✓ |
| Neon | 6.03 ✓ | 3.59 ✗ | 3.86 ✗ | 5.05 ✓ |
| Paper | **4.32 ✗** | 3.59 ✗ | 3.29 ✗ | **3.92 ✗** |
| Sakura | 4.51 ✓ | 3.78 ✗ | 3.55 ✗ | **3.79 ✗** |
| Solar | 5.77 ✓ | 3.40 ✗ | 3.19 ✗ | **3.69 ✗** |
| Synthwave | 5.81 ✓ | 3.64 ✗ | 4.01 ✗ | 5.08 ✓ |
| Voltage | 10.97 ✓ | 3.78 ✗ | 4.11 ✗ | 5.34 ✓ |

`Muted` text passes everywhere (5.45–6.55 on cards), so the failure is isolated to the `Subtle` tier (uppercase section labels, hints, timestamps, pagination, the "APPROX"/"PINNED" row labels) and to a few accent combinations.

- **WCAG:** 1.4.3 (contrast, minimum) — normal-size text requires 4.5:1
- **Evidence:** `Subtle` is used for labels such as `SNAPSHOT EVERY` (`Studio-SessionRecovery.ps1:3697`), the rhythm hint (`:3717`), and `maxAgeLabel` (`:3736`); badges use `TextColor = P.Green/Amber/Red` on `GreenSoft/AmberSoft/RedSoft` (`:1886-1905`).
- **Fix:** raise the `Subtle` foreground per theme until it clears 4.5:1 against both `Card` and `Bg` (needs roughly +15–25% lightness in the dark themes), and darken the soft badge fills. Add an automated palette test (see "Next steps") so a new theme cannot ship failing.
- **After remediation:** the palette values in this table were retuned and `tests/DesignSystem.Tests.ps1` now fails the build if any audited pair drops below 4.5:1.

#### H4. The visual audit cannot detect paint defects and its screenshots are cropped

**Status:** client cropping fixed and a top-view card-fill check added; `DrawToBitmap` omissions remain.

Two separate problems:

1. **Capture geometry.** Screenshots are produced with `Form.DrawToBitmap` on a form positioned at `(-4000, -4000)` (`Studio-SessionRecovery.ps1:6371, 6432-6434`). The bitmap is sized to `ClientSize`, but the rendered image includes the OS titlebar and drops the bottom ~28 px of the client area. Example: `Settings.tree.txt` places "Save changes" at client Y=626–664, while `Settings.png` renders it starting at ~654 and cut off at 680. This makes the footer look clipped in every capture even when the live client area is 680 px tall.
2. **Unreliable custom paint.** In `ui-audit/**/Settings.png` only the first card gets its rounded surface/border; later cards' labels paint on the bare background. In `screenshots/aurora-Settings.png` the entire Settings content area is blank. Yet a different capture of the same page (`shots-now/ar/Settings.png`) renders every card correctly. The audit's `.check.txt` says `OK` because `Test-StudioLayout` only measures control geometry/overlap (`:6025-6200`), never pixels.

- **Impact:** the release gate can pass a page that renders blank, and no one can tell whether a visual defect is real or a capture artifact. That already caused confusion in this audit.
- **Fix:** capture the form's client area only (offset the bitmap by the non-client rectangle, or use `PrintWindow`/`BitBlt` on the client), and add a cheap pixel assertion: each visible `StudioCard` must contain at least N non-background pixels; a page whose content area is >99% background fails. Keep one real on-screen capture (window shown, `CopyFromScreen`) as a reference.

### Medium

#### M1. Dashboard first-run messaging is repetitive and internally inconsistent

**Status:** fixed in the remediation pass (single primary CTA, setup hero, inline capture action).

Evidence from `ui-audit/final-normal/1160x680-top/en/out/Dashboard.png`:

- **Duplicate primary action:** "Capture now" appears in the page header (`:1462`) and again as the first Quick Action (`:1650`), both primary-styled.
- **Same empty state three times:** hero subline "No snapshot has been saved yet." (`:1882`), Recent Snapshots "No snapshots yet. Capture one to get started." (`:1640`), Apps Captured "No snapshot yet" (`:1813`).
- **Two status vocabularies for one condition:** sidebar badge says `ATTENTION` (`:1244`, driven by background-app state) while the hero badge says `AT RISK` (`:1900`, driven by the readiness score). Nothing explains that they measure different things.
- **Unrelated sentence glued on:** "Last crash: no snapshot before it (event time written at next boot). Score is provisional until storage checks finish." (`:1867-1869`). On an empty profile this reads as two warnings stacked into one line.
- **Provisional wording is unconditional** whenever `$storageHealth` is null, including a brand-new install with zero snapshots.

- **Fix:** pick one primary CTA (header), keep a text link in the empty card ("Capture your first snapshot"). Use one empty-state sentence and one status vocabulary: e.g., sidebar "NOT RUNNING" for the background app, hero "AT RISK" for recovery readiness, with a short label above each. Suppress the provisional clause when there are no snapshots.

#### M2. Native scrollbars stay light in dark themes

Every long page is a plain `Panel` with `AutoScroll = $true` (`Studio-SessionRecovery.ps1:763-776`). WinForms scrollbars are drawn by the OS, so dark themes show a bright white/grey track and thumb against the dark surface (visible on Snapshots, Settings and Diagnostics captures).

- **Fix:** apply `SetWindowTheme(panel.Handle, "DarkMode_Explorer", null)` for dark themes, or implement a slim custom scrollbar. At minimum, hide the horizontal scrollbar and keep only the vertical one where needed.

#### M3. Arabic UI keeps an LTR shell

The app deliberately forces `RightToLeft = No` because mirroring the fixed-position cards clipped translated text (`Studio-SessionRecovery.ps1:334-348`). Text shaping is correct, but navigation, alignment and reading direction stay left-to-right for RTL users.

- **Impact:** Arabic is 1 of 9 supported languages; the workaround is reasonable short-term, but the UI reads as "translated, not localized".
- **Fix (later):** mirror the page containers and nav, keep custom-painted card internals LTR with explicit text alignment, and add RTL screenshots to the UI audit. Until then, document the limitation in the README.

#### M4. DPI-unaware rendering makes the UI blurry above 100%

`Set-StudioWindowDpiUnaware` (`StudioTheme.ps1:10-31`) intentionally opts out of DPI awareness so the fixed-pixel layout survives 150–250% scaling (issue #5). The tradeoff is that Windows bitmap-scales the whole window: text and 1 px borders blur on high-DPI laptops, which is exactly where low-vision users scale.

- **WCAG:** 1.4.4 is technically satisfied (everything grows), but perceived quality and legibility suffer.
- **Fix (later):** move to per-monitor v2 with a layout scale factor, or at minimum scale fonts and paddings from a single `$scale` variable. Keep the current behavior as a fallback.

#### M5. Snapshot listing parses every JSON file on every refresh

`Get-SRSnapshots` enumerates every `session-*.json*` and fully deserializes each one (`SessionRecovery.psm1:8681-8702`). It is called at startup and on refresh (`Studio-SessionRecovery.ps1:1272, 2936`), by the restore window (`Restore-Session.ps1:496`), and by readiness/storage checks (`SessionRecovery.psm1:4569`). With the default `KEEP = 48` this is cheap; with the maximum 1,000 it is 1,000 full parses per refresh, on the UI thread.

- **No measurement yet** — this is an algorithmic observation, not a proven bottleneck.
- **Fix:** write a small index (path, capturedAt, size, app/folder/tab counts, state hash) when a snapshot is saved, and read the index for lists. Fall back to a full scan only when the index is missing or stale. Measure cold start and F5 with 50/200/1,000 snapshots before and after.

#### M6. Startup parses a 498 KB strings file for all nine languages

`Strings.ps1` is 4,858 lines / 498 KB of nested hashtables, dot-sourced on every launch even though one language is active. This is pure parse cost on the critical path to first paint.

- **Fix:** split into `Strings.<lang>.ps1` (or JSON) and load English + the active language; lazy-load the rest when the user opens the language picker. Measure time-to-window before/after.

#### M7. Maintainability: three files carry most of the product

| File | Size | Lines |
| --- | --- | --- |
| `src/SessionRecovery.psm1` | 524 KB | 10,642 |
| `src/Studio-SessionRecovery.ps1` | 344 KB | 6,074 |
| `src/Strings.ps1` | 498 KB | 4,858 |
| `src/Restore-Session.ps1` | 92 KB | 1,864 |

The module mixes capture, restore, browser handling, storage, readiness scoring, updates, diagnostics and logging. The Studio script mixes layout, data binding, navigation, themes and the render harness. Reviewing a change requires loading a very large context, and merge conflicts are likely.

- **Fix:** extract at least `storage`, `restore`, `readiness`, `updates`, and `diagnostics` into separate `.psm1` files, and split the Studio into `pages/*.ps1` with a shared context object. No behavior change required.

#### M8. Test coverage has blind spots exactly where the defects are

**Status:** contrast, accessibility metadata, toggle focus and the render capture path now have guards in `tests/DesignSystem.Tests.ps1`. Pixel/visual regression and tab order are still open.

Strong: 443 Pester tests at audit time (the suite has since grown), updater regression test, installer smoke test, layout audit in CI at both supported sizes.

Missing:
- No contrast assertions over the 14 palettes (would have caught H3).
- No accessibility metadata assertions (H1/H2).
- No keyboard-order test.
- No pixel/visual test; the layout audit cannot see blank paint (H4).
- The CI UI audit runs both `1024x661` and `1160x680`, each with top and bottom passes (`ci.yml:139-143`).

- **Fix:** add `tests/ThemeContrast.Tests.ps1` (the script in the appendix is a starting point), extend `Test-StudioLayout` to assert `AccessibleName`/`AccessibleRole` on custom controls, and add the pixel-density check from H4.

### Low

- **L1. Disabled text contrast** is 3.64–4.40 against `DisabledFill` in 13 themes. WCAG exempts inactive controls, so this is cosmetic; bump it if the disabled state must still be legible.
- **L2. Caption type is small.** `StudioRing` uses 7.5 pt, stat-card titles 8 pt, `FontMono` labels are 8.25 pt. At 96 DPI this is ~10–11 px. Consider 8.5–9 pt for captions.
- **L3. Empty Recent Snapshots card has no inline action.** It says "Capture one to get started" but the only button is elsewhere on the page.
- **L4. Sidebar repeats itself:** "PROTECTION / Not running / Background app is not running" is three lines for one fact.
- **L5. Count strings use "(s)"** — `{0} app(s)`, `{0} folder(s)`, `{0} snapshot(s)` (`Strings.ps1:285, 339, 342`). This reads machine-generated and does not map cleanly to Russian/Chinese/Turkish plurals. Use per-locale plural forms.
- **L6. Shortcuts are undiscoverable.** Ctrl+1…8, Ctrl+S and F5 exist (`Studio-SessionRecovery.ps1:6263-6280`) but no tooltip or About entry lists them.
- **L7. Installer is unsigned.** SHA256 is verified and Authenticode is checked with a warning (`SessionRecovery.psm1:10881-10900`), but SmartScreen will still warn until a code-signing certificate is used. Winget distribution mitigates this.

---

## What is working well

- **Clear visual system.** One card language, one type scale, rounded surfaces, muted canvas, 14 palettes, consistent 24 px page padding. The Dashboard reads calmly despite the dense information.
- **Honest status semantics.** Badges combine color and text; the ring shows the score as a number; status is never color-only.
- **Keyboard basics are present.** Ctrl+1…8 page switching, Ctrl+S on Settings, F5 refresh, Space to toggle restore rows, Enter/Space on snapshot rows, visible focus rectangles on buttons/nav/rows.
- **Localization depth.** Nine languages with a reverse-lookup system that re-translates on switch without translating an already-translated string (`Studio-SessionRecovery.ps1:197-226`).
- **Update hardening.** HTTPS GitHub allowlist, leaf-name validation, version sanitization, SHA256 verification, Authenticode check with an explicit warning, stale-download cleanup, and the detached installer helper (`SessionRecovery.psm1:10815-11010`). This is better than most desktop updaters.
- **Destructive actions are guarded.** Restore and undo use confirmations; restore offers a pre-restore safety snapshot.
- **Test discipline.** 443 tests, a regression test for the updater bug, installer smoke test and a 9-language layout audit.
- **Documentation.** README, architecture notes, specs, and release artifacts are present and current.

---

## Performance notes (measure before optimizing)

No profiling was run in this pass, so these are candidate hot paths, not conclusions:

1. **Snapshot enumeration** (M5) — O(files) full parses per refresh, UI thread.
2. **Strings parsing** (M6) — 498 KB parsed at every launch.
3. **Eager page construction** — all eight Studio pages and their controls are built at startup, then hidden/shown. Measure time-to-first-paint; consider lazy page construction if it exceeds ~1 s.
4. **Diagnostics** — the newest snapshot can be read twice: once by store verification and again for the summary (`SessionRecovery.psm1:11226`). Low impact, easy cleanup.
5. **Re-layout** — `Layout-Studio` runs on `ResizeEnd` only, guarded by `FormResizing` (`:6246-6262`). Good; keep it that way.

Suggested measurement harness: a Pester perf test that seeds 50/200/1,000 snapshots into a temp home and records `Measure-Command` around `Get-SRSnapshots`, `Refresh-StudioData`, and window construction. Store the numbers in CI output so regressions are visible.

---

## Recommended next steps

Items 1–5 below were completed in the remediation pass. The remaining items are open.

### Now (small, high value)

1. ~~Add `AccessibleName`/`AccessibleRole` to the five custom controls, plus a per-page accessible summary (H1).~~ **Done.**
2. ~~Draw a focus ring in `StudioToggle` and invalidate on focus; set explicit `TabIndex` (H2).~~ **Focus cue fixed and pixel-tested; explicit tab order still open.**
3. ~~Raise `Subtle` and the failing accent/badge pairs; add the contrast test (H3).~~ **Done.**
4. ~~Fix the screenshot capture path and add a blank-page pixel assertion (H4).~~ **Client crop and card-fill check done; per-control paint omissions remain.**
5. ~~Dashboard copy pass: one primary CTA, one empty-state sentence, separate the two statuses, suppress the provisional clause with zero snapshots (M1).~~ **Done.**

### Next

6. Dark-theme scrollbars (M2).
7. Snapshot index/cache + background enumeration; measure (M5).
8. Split `Strings.ps1` per language (M6).
9. Add the missing CI passes: 1160×680, bottom scroll, contrast, accessibility metadata (M8).
10. RTL plan or documented limitation (M3).

### Later

11. DPI-aware layout scaling (M4).
12. Split the module/Studio into files (M7).
13. Code signing (L7).

---

## Appendix A — contrast check script

The table in H3 was generated by dot-sourcing `StudioTheme.ps1` and computing WCAG relative luminance. The check can become a Pester test almost verbatim:

```powershell
Add-Type -AssemblyName System.Drawing
. .\src\StudioTheme.ps1

function Get-Lum([System.Drawing.Color]$c) {
    $vals = @($c.R, $c.G, $c.B) | ForEach-Object {
        $v = $_ / 255.0
        if ($v -le 0.03928) { $v / 12.92 } else { [Math]::Pow((($v + 0.055) / 1.055), 2.4) }
    }
    0.2126 * $vals[0] + 0.7152 * $vals[1] + 0.0722 * $vals[2]
}
function Get-Contrast($a, $b) {
    $l1 = Get-Lum $a; $l2 = Get-Lum $b
    if ($l1 -lt $l2) { $t = $l1; $l1 = $l2; $l2 = $t }
    [Math]::Round(($l1 + 0.05) / ($l2 + 0.05), 2)
}

foreach ($key in (Get-StudioThemeCatalog).Keys) {
    $p = (Get-StudioThemeCatalog)[$key].Palette
    $text = if ($p.ContainsKey('AccentText')) { $p.AccentText } else { $p.White }
    [pscustomobject]@{
        Theme          = $key
        SubtleOnCard   = Get-Contrast $p.Subtle $p.Card
        SubtleOnBg     = Get-Contrast $p.Subtle $p.Bg
        PrimaryButton  = [Math]::Min((Get-Contrast $text $p.Accent), (Get-Contrast $text $p.Accent2))
        GreenOnSoft    = Get-Contrast $p.Green $p.GreenSoft
        AmberOnSoft    = Get-Contrast $p.Amber $p.AmberSoft
        RedOnSoft      = Get-Contrast $p.Red $p.RedSoft
    }
}
```

## Appendix B — audit limits

- No interactive session was run: keyboard order and screen-reader behavior were inferred from control metadata, not verified with Narrator. Confirm both manually before closing H1/H2.
- Contrast is computed from palette values, assuming the stated foreground/background pairs. Gradient midpoints and anti-aliasing can be slightly worse.
- The screenshot artifacts in H4 are treated as a capture defect, not a product defect, because one capture of the same Settings page renders correctly. The live window should be re-checked on a 100% DPI display before any layout code is changed.
- Performance findings are static-analysis candidates; no timings were collected.

---

## Addendum — smoothness pass

The goal was perceived smoothness, not decorative motion: no freezes, no dead scroll zones, no control churn while typing, and one short, purposeful animation.

### What was changed

| Area | Before | After |
| --- | --- | --- |
| Snapshot search | Every keystroke filtered all snapshots **and disposed/rebuilt all rows**. | 180 ms debounce (`SnapshotSearchTimer`), one rebuild after typing pauses. |
| Snapshot rows and the wheel | Rows are created after the page's forwarding pass, so the wheel did nothing over the list. | Each row opts into wheel forwarding (`Add-StudioWheelForwarding -Panel $row`); the row root is included. |
| Page-switch guards | Two global `ArrayList`s, O(n) `Contains` per control and retained disposed rows. | `StudioGuard` in C# with `ConditionalWeakTable` markers: O(1), weak references, no retention. |
| Data refresh | `Refresh-StudioData` forced `Get-Process`, `Get-CimInstance` and the scheduled-task COM probe on the UI thread. | Uses the existing 30 s tray cache; `Start-StudioBackground` still primes it. |
| Toggle switches | Thumb jumped between ends. | 135 ms exponential ease-out, 15 ms timer, repaints only the 46×26 switch. Shown once per change, not on startup. |

### Measurements

- Guard marker, 400 controls × 50 page-show passes: **131 ms → 82 ms** (1.6×), and **199/200 disposed controls were collected** (the old list kept all 400).
- Search cache experiment, 48 snapshots × 40 tabs: building all haystacks took **≈214 ms once**, versus **≈35 ms per query** for the existing scan. That is worse on first use, so the cache was **reverted**; only the debounce remains. Reverted attempts are recorded here so they are not retried.
- Toggle motion: 15 ms ticks, `delta × 0.35` toward the target, settles in ~135 ms. No layout, only the switch repaints.

### Deliberately not changed

- **Animated wheel scrolling.** The wheel already moves 90 px per notch. A 60 fps `AutoScrollPosition` animation would repaint the custom-painted page every frame and fight fast wheel input; the measured risk outweighs the gain.
- **Page-transition animation.** Navigation is a daily, keyboard-driven action (Ctrl+1…8); motion there makes it feel slower.
- **Live reflow while resizing.** The current suspend-during-drag / layout-on-end avoids reflowing dozens of controls per frame. A debounced 30 fps reflow is a candidate if resize feels static in real use.
- **Async snapshot loading.** `Get-SRSnapshots` still parses on the UI thread after first paint. Moving it to the existing worker framework is the next measured step, not a blind change.

### Verification

- `tests/UiSmoothness.Tests.ps1` guards the structure (wheel over rows, debounce, weak guards, no forced probe, toggle motion).
- **466/466 Pester tests pass under Pester 6.2.0** on the final code. Pester 5.9.1 discovers six fewer cases (454 vs 460 on the previous commit) because of version-specific `-ForEach` discovery; both runs were green.
- **9-language UI audit: 18/18 render passes** at 1024×661, 0 failures.
- Toggle trace, sampled every 15 ms: `0 → 0.35 → 0.58 → … → 1` (~150 ms).

### Final review fixes

A whole-branch review found merge-blocking problems in the first pass; all were fixed and covered by runtime tests:

- **Theme-switch corruption.** Daylight `AccentText` was pure white, colliding with `Card` and `White` in `Apply-StudioTheme`'s color map, so switching away from Daylight turned cards into dark accent text. Light-theme white roles are now unique and `tests/DesignSystem.Tests.ps1` renders Daylight→Sakura and Daylight→Aurora through the real `Apply-StudioTheme`.
- **Invisible toggle focus.** The focus rectangle was inflated outside the 46×26 control. It is now drawn inside the client area, with a pixel test that counts visible cue pixels.
- **Wheel no-op on FlowLayoutPanel.** The old math used `AutoScrollMinSize`, which is `(0,0)` on the snapshot list. It moved to `StudioScroll.GetWheelTargetY`, which reads `DisplayRectangle`/`VerticalScroll`; a populated-flow test asserts 0→90→917 and no target at the bottom.
- **Unnamed toggles.** All 20 settings switches now set a localized `AccessibleName`, translated on language changes; the layout audit fails any visible toggle without one.
- **Nav focus.** `StudioNavButton` now draws a focus cue and repaints on focus.
- **First-run copy.** `FirstRunCaptureHint` was added to all nine string tables; the empty Dashboard no longer tells users to select a snapshot that does not exist.
- **Contrast scope.** The test now covers sidebar subtle text, hover/pressed primary states, pinned-badge ink (`AccentInk`), and status text on cards; all 14 themes pass.
- **Dynamic wheel/focus.** The handler pass now runs after the page builds its dynamic content, and again after diagnostics finishes; dashboard recent rows are guarded in the refresh.
- **Search focus churn.** Clearing the placeholder now happens before the tag changes, so focusing the search box no longer rebuilds the list.

---

## Addendum — theme chrome and polish pass (2 December 2026)

The follow-up pass targeted what the earlier screenshots exposed: native chrome
that ignored the palette, a spinner that looked foreign on every theme, and the
remaining keyboard/empty-state paper cuts.

### What changed

| Area | Before | After |
| --- | --- | --- |
| Page and list scrollbars | White Windows scrollbars on every dark theme. | `StudioNative.ThemeScrollbars` applies the Explorer scrollbar theme (`DarkMode_Explorer` / `ScrollBar`) on dark palettes and restores the native theme on light ones. Applied on show, on theme change, and after layout. |
| Number fields | Stock `NumericUpDown` with white spin buttons and a light border. | `StudioNumberBox`: painted rounded field, dark chevrons with hover/pressed fills, accent focus border, typing, Up/Down, Enter/Escape, min/max clamping, and a `SpinButton` accessible role. |
| Keyboard order | Tab order followed control-creation order. | `Set-StudioTabOrder` assigns `TabIndex` by visual position inside each visible container, after dynamic rows are built. |
| Snapshot list | Rows had no hover feedback. | A subtle border appears on hover; selection still uses the accent border. |
| Empty timeline | One muted sentence, no action, and an empty detail text box with a scrollbar. | Glyph tile, bold empty-state title, inline **Capture now**, and the unused detail text box is hidden until a snapshot is selected. |
| Detail pane | Horizontal scrollbar and paths clipped to the right. | Word-wrapped detail text with a vertical scrollbar only. |
| Ages | "926 hour(s)", "53918 minute(s)" in status copy. | Whole days past 48 hours; the crash line names the saved-at timestamp instead of an upper-bound minute count. |
| Status language | "Not running" plus "Background app is not running". | One sentence; the duplicate line is hidden when it says the same thing. |
| Shortcuts | Undiscoverable. | Nav buttons show `Ctrl+1…8` tooltips; Diagnostics refresh shows `F5`; Settings save shows `Ctrl+S`. |
| Capture harness | `DrawToBitmap` could omit painted chrome, so screenshots were not trustworthy evidence. | Opt-in live mode (`SESSIONRECOVERY_RENDER_LIVE=1`, or `Invoke-UiAudit.ps1 -Live`) renders the real desktop window and captures it with `CopyFromScreen`. The tree dump now records `enabled` state too. |
| Hero badge | A 75 score could say `PROTECTED` while the title said "Mostly ready". | Only `Excellent` (90+) is `PROTECTED`; `Good` uses the amber `ATTENTION` vocabulary. |

### Why not a custom scrollbar

A hand-painted scrollbar would allow palette-tinted thumbs, but it also means
owning drag, repeat, track clicks, keyboard paging, touch and DPI behavior for
every scroll surface. The Explorer theme keeps the native behavior and removes
the white rectangle that made every dark page look unfinished; the thumb color
follows the Windows accent, which is native by design.

### Verification

- Pester: **469/469** under Pester 6.2.0 on Windows PowerShell 5.1, including new guards for the numeric stepper, native chrome, and visual tab order.
- Layout audit: **18/18 render passes, 0 failures** at 1024×661 across nine languages and both scroll positions.
- Live captures reviewed: Aurora populated, Paper empty, and Aurora→Paper theme switch. The switch returns scrollbars and the detail pane to the light native theme, and the empty states render with their glyph tile and inline action.
