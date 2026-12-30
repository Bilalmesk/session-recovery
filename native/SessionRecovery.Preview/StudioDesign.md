# Recovery Studio preview

This is a separate product workspace within the native rewrite, not the setup wizard.
It only works against the bundled fictional samples. The older installed Recovery
Studio remains untouched.

## Design

- The window opens into the **snapshot timeline**, with a read-only label, an
  overview of readable captures and captures needing attention, and date-grouped
  history. Search and the status filter intersect instead of competing.
- In a wide window, selection has a dedicated rail. In the compact layout, the same
  details and Preview action move below the bounded history list without moving
  keyboard focus. No recreated list or focus proxy is used during the resize.
- **Preview** names the selected capture and its real projected contents. Review
  options are explicit. **Restore review** shows the resulting scope and source
  confidence in a separate step. Nothing can be restored from this preview.
- Colors use separate light, dark and system High Contrast resources. Status
  always has text. System controls retain their focus and accessibility handling.
  Custom animation is deliberately absent. Arabic mirrors the workspace rather
  than just translating labels.

## Legacy Studio map

| Older entry point | Native state |
| --- | --- |
| Dashboard | The snapshot overview is in the timeline. Real capture/protection, next schedule and restore history are not wired. |
| Snapshots | Fictional timeline, search, status filters, selection and inspection are implemented. Real catalog, pins, notes, retention, import/export and batch operations are not wired. |
| Restore | Preview and a no-action review of options are implemented. No native app or window launch, browser restore, resume or crash takeover is wired. |
| Workspaces / Recovery Kit | Captured workspace and remote session metadata can appear in review. Workspace editing and recovery-kit import/export are not wired. |
| Exclusions / Settings | The core can read existing settings in isolation. The new UI does not yet read or write installed settings. Restore review options are not persistent settings. |
| Diagnostics / About | Preview access/status are visible. Diagnostics export, real runtime health and update controls are not exposed. |

Do not add controls that appear functional until their real behavior is testable.
These are unimplemented paths in the native preview, not recommendations to
remove features from the existing application.

## Windows performance gate

From an isolated checkout on an interactive Windows VM, using the same SDK,
MSBuild, VM SKU, DPI and theme for both builds:

```powershell
./native/Verify-Preview.ps1 -Mode WindowsDesktop -StudioBenchmark
```

Run the ordinary synthetic UIA/pixel gate as a distinct correctness check.
The timing mode starts the identical unpackaged sample EXE with 2,000 and 10,000
presentation rows projected from four read-only sample files. It does not
benchmark scanning 10,000 files. It measures from process start or the UIA
action timestamp to the window's next relevant WinUI
[Rendered event](https://learn.microsoft.com/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.media.compositiontarget.rendered),
matching phase, exact visible result and monotonic timestamps. This is an
app-observed frame marker, not photons or display latency. It checks first useful
timeline, search, status filter, four scroll jumps, preview and review. The first
launch for each size is reported separately, never called a true
filesystem-cold start. The
next five new processes provide warm p50/p95 per phase. Use `-StudioRows 2000`
or `-StudioRows 10000` to make that size the first process on its disposable
VM. Running both back to back only gives a dedicated first launch for the
first size. Record the window
size/DPI, VM type, exact revisions and each raw sample before comparing. Use an
isolated first run per candidate for first-on-runner; warm-process comparison
should alternate variants on the same VM. No system caches are dropped. Add
a native 150%/200% and high-contrast inspection with Narrator and contrast
settings before considering the desktop migration complete.

The existing draft's Desktop job
[153077200355](https://github.com/Bilalmesk/session-recovery/actions/runs/49694789842/job/153077200355)
reported 2,532 ms for the English sample and 1,433 ms for compact Arabic with
2,000 rows. Those are single UIA-polling smoke readings, not a same-fixture A/B
or cold/warm distribution. The older build does not have a status filter
and does not implement this frame-timing mode; compare common phases only after
instrumenting a duplicate of the exact older source with the same marker and
stress-size harness. Do not compare new frame times against the smoke numbers.
