# Session Recovery — native smoothness pass

- **Date:** 3 December 2026
- **Scope:** motion, scrolling, resize, hover/press feedback, native window chrome, and the Diagnostics scroll defects
- **Method:** design-engineering review, systematic debugging, independent sub-agent audits, GitHub code search for WinForms smooth-wheel patterns, source inspection, live captures, Pester, the 9-language layout audit, and a new whole-project inventory verifier.

---

## Why it felt rigid

The previous pass fixed layout and contrast, but the interaction model was still discrete:

- the wheel jumped **90 px in one frame**;
- hover changed instantly;
- dragging the window edge suspended layout and snapped on release;
- the Diagnostics Checks list had its own scroll surface, so the wheel died over it;
- the activity log reset to the top on every refresh;
- the Diagnostics timeline query ran on the UI thread after the spinner stopped;
- a transparent hint repainted the Storage health **Clean up** button away;
- the title bar stayed light above dark pages.

## What changed

| Area | Before | After |
| --- | --- | --- |
| Wheel scrolling | 90 px jump per notch; nested lists swallowed the rest of the gesture | `StudioSmoothScroll`: ~110 ms ease-out to the target, 16 ms timer, delta-proportional for precision touchpads, one-viewport lead cap, and `HandledMouseEventArgs` so one notch scrolls once |
| Page surfaces | Plain buffered `Panel`; only labels/buttons forwarded the wheel | `StudioSmoothPanel` and `StudioSmoothFlowPanel` own wheel events; cards, labels and empty card areas all scroll the page |
| Keyboard scrolling | Page Up/Down/Home/End did nothing on most pages | Page Up/Down and Home/End ease the current page; text/list/combo inputs keep their own keys; snapshot rows use Up/Down/Home/End as a roving list |
| Scroll accessibility | Animated regardless of system preference | Reads `SPI_GETCLIENTAREAANIMATION`; instant when Windows animation effects are off |
| Hover | Instant fill swap | ~60 ms color fade on buttons, nav items and snapshot rows |
| Press | Color-only | Fill change plus a 1 px downward text/glyph offset for tactile feedback |
| Resize | Content frozen during drag, snap on release | ~25 fps live reflow while dragging, one layout per tick, one final layout on release |
| Title bar | Light in dark themes where Windows does not force an accent | DWM immersive dark title bar request; Windows' accent-on-title-bars setting still wins where enabled |
| Diagnostics checks | Fixed 154 px nested scroller | Card grows to all rows; one page scrollbar; rows wrap long paths at separators |
| Storage health | **Clean up** button hidden under a transparent hint at the bottom | Button pinned top-right; hint/detail widths stop before it |
| Activity log | Jumped to the top after every refresh | First visible line (or bottom, if reading the tail) preserved |
| Diagnostics timeline | `Get-WinEvent` on the UI thread after the spinner | Fetched in the existing diagnostics worker and passed with the result |
| Drill card | 72 px detail clipped at ~6 lines | 84 px detail, buttons moved down, no overlap |
| Refresh state | Drill result wiped by any data refresh; report buttons stayed enabled with stale text | Drill survives settings refreshes and resets only when the newest snapshot changes; Copy/Save/Cleanup disable while checking |
| Language switch | Controls built in the current language could never re-translate | The tree is built in English, then localized once; live switches re-localize and rebuild dynamic pages |

## Post-review hardening

An independent review of this pass found interaction regressions that the layout audit could not see. All are fixed:

| Finding | Fix |
| --- | --- |
| Exclusion placeholders went blank at startup and on language switch (lookup keyed on a renamed accessible name) | Lookup uses the `SRPlaceholderKey` note property; verified in the tree dump in all three cards |
| `StudioNumberBox` trapped the wheel once its edit had focus (multiline edit consumed `WM_MOUSEWHEEL`) | Inner edit is a `StudioWheelTextBox` that forwards the delta to the page; probe shows 826 → 736 for one notch with the caret in the field |
| `READY TO RESTORE` badge could overlap the Note button at 1024×661, and simply capping it would clip longer translations (German is 201 px) | Badge measures the full localized label against the space before Note and switches to a compact localized form when needed (German 201 → 60 px) |
| Live resize timer restarted on every `WM_SIZE`, so it never fired during a fast drag | Starts only when not already running |
| Smooth-scroll timer survived control disposal and could tick forever | Panels release their timer on `Dispose`; animation state is stopped |
| Snapshot row did not take focus on click, so the new arrow keys never engaged | Row is selectable and focuses itself after selection |
| Log scroll restore applied the absolute line with a delta API, doubling the offset when text was unchanged | Reads the visible line after assignment and scrolls only by the difference |
| Focused exclusion `ListBox` swallowed the wheel at the end of its list | `StudioSmoothListBox` forwards the gesture outward when it cannot move |
| Exclusion input/list accessible names stayed English after a language switch | Refreshed with the translated card title in `Update-StudioAccessibleNames` |
| Project verifier could not detect missing translations because English was merged in | Verifier reads raw overlays with `-RawOverlay` |
| UI audit only rendered the empty-profile state | `-SeedSnapshot` seeds a snapshot; CI audits the selected badge/detail state |
| Smoothness test hard-coded a pixel maximum that depended on the scrollbar width | Test derives the maximum from the live viewport |
| `ThemeScrollbars` P/Invoked every panel on every layout | Only controls with a real scrollbar are themed; tree walk remains |
| Reduced-motion preference was cached for the process lifetime | Read on each scroll gesture |
| Numeric stepper did not repeat when held | 380 ms delay, then 80 ms repeat; timer disposed with the control |
| Ctrl+S could save a stale numeric value typed but not committed | Numeric boxes commit pending text before settings are read |

## Motion values

- Wheel target: **90 px per 120 delta**, proportional for high-resolution wheels.
- Ease: `remaining × 0.34` per 16 ms; settles in ~110–150 ms for one notch.
- Lead cap: one viewport, so a fast trackpad cannot run the animation far ahead of the finger.
- Hover: `remaining × 0.42` per 15 ms; ~60–90 ms.
- Toggle thumb: unchanged 135 ms.
- Press: 1 px offset, immediate (feedback, not decoration).
- No page-switch animation: page switching is a keyboard-repeated action; instant is the correct choice.

Reduced motion disables wheel/key scroll animation. Hover color transitions remain because they aid state comprehension and do not move content.

## Verification

- **Pester: 483/483 passed** under Pester 6.2.0 on Windows PowerShell 5.1. `UiSmoothness.Tests.ps1` now has 22 tests covering the eased wheel target, absolute key paging, hover fades, diagnostics single-scroll surface, wheel chaining, native page panels, live resize, the DWM title bar, the focused numeric-edit wheel, the placeholder key lookup, and settle-loop timing.
- **Whole-project verifier:** 30 PowerShell files parsed with 0 errors; 0 UTF-8 BOM failures; **547 literal UI keys** checked against the raw overlays in all nine languages with 0 missing keys and 0 placeholder mismatches; 15 Studio control classes defined and instantiated with 0 missing; module imports; 211 exported functions; read-only smoke passed.
- **Motion trace:** a real `FlowLayoutPanel` sampled every 10 ms after one wheel notch: `31 → 51 → 64 → 73 → 79 → 83 → 85 → 87 → 88 → 89 → 90`, then settles at exactly 90 px.
- **9-language UI audit:** **all 18 language/scroll combinations pass, 0 failures** at 1024×661, top and bottom, with the strengthened content-coordinate overlap check (it now inspects cards outside the current viewport too).
- **Selected-snapshot audit:** **9/9 render passes, 0 failures** with a seeded snapshot. Every language's `READY`/`BEREIT`/`HAZIR` badge sits before Note without overlap, and the longest full label (German, 201 px) switches to the 60 px compact form.
- **Live captures:** `D:\Temp\sr-final-live\*.window.png` (Aurora, 1160×680, including the title bar), `D:\Temp\sr-final-empty-motion\*.window.png` (Paper, empty state), and `D:\Temp\sr-final-settings-scroll\Settings.window.png` (mid-scroll).

## Deliberate limits

- **DPI:** the window remains deliberately DPI-unaware so fixed-pixel cards survive 150–250% scaling. Windows bitmap-scales the whole window, so text is softer at high scaling. A per-monitor layout scale is a separate project.
- **Text panes:** the activity log and snapshot detail keep native text scrolling; caret/selection semantics matter there.
- **Native dropdowns:** WinForms combo dropdowns are OS windows and cannot be given a custom open/close animation without replacing the control.
- **Theme names:** theme display names remain proper nouns (Aurora, Midnight, …) rather than translated words.
