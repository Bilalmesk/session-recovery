# Aurora workspace study

This is the C#/WinUI 3 development preview, not a new framework or a
replacement for the installed v4.0.1 Studio. The PowerShell Aurora dashboard
in the stable release supplied three ideas: persistent product navigation,
a compact recovery hierarchy, and a single energetic band of color. It did
not supply a layout to copy.

- **Overview** is the actual first screen. It offers two real routes: open
  Studio for a chosen sample, or inspect the newest readable sample. The
  three counts describe the sample catalog, never the state of a protection
  service. It hands off to the same read-only review, and Back returns to
  the action that invoked it without clearing Studio's existing search.
- **Recovery Studio** is the workspace, with summarized contents and one
  primary action for the selection. The details rail and main list mirror
  with the language, and the same selected pane moves below the list in
  compact widths. Date, status, summary and actionable errors remain
  textual; warning/damaged samples are not represented as zero contents.
- **Review** uses a consequence panel for the selected moment, origin,
  eligibility, options and the read-only outcome. Nothing is opened, and
  there is no decorative or disabled “Restore” button to imply otherwise.
- **Appearance** cycles Aurora, light and Windows theme for this window
  only. Branded surfaces have theme-specific brushes with system contrast
  fallbacks. Native focus, navigation and activation are retained. There is
  no new animation, background activity, profile read or setting write.
- **Scope** remains four bundled fictional files; badges and the decorative
  recovery mark do not represent real capture activity or restoration.

Overview is instantiated only for the ordinary home route, and the timeline
does not bind list containers until Studio is entered. The two review stages
use the previous verified WinUI initialization path; the earlier deferred
XAML review loaded natively but crashed on first open, so it is not reused.
The existing bounded virtual list and cancelable search stay intact.
See [Fluent 2 layout](https://fluent2.microsoft.design/layout) and
[Windows contrast themes](https://learn.microsoft.com/windows/apps/design/accessibility/high-contrast-themes)
for the spacing and theme strategy.

Native verification target, from an isolated Windows checkout:

```powershell
./native/Verify-Preview.ps1 -Mode WindowsDesktop
```

The harness enters the real default overview in English and compact Arabic,
switches appearance, navigates Home/Studio, preserves a filtered selection
across a direct Home→Preview→Review→Home trip, and checks focus and read-only
behavior. Existing verified synthetic list/review checks remain. This
source-only revision requires genuine Windows execution and visual inspection,
including focus/scroll at 150% DPI, system contrast theme and actual Narrator.
Do not update public screenshots or draw a before/after performance conclusion
from the earlier C# candidate's timing; remeasure on the same Windows host.
