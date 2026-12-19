# Session Recovery · Windows 10 x64 acceptance checklist

Use this for a feature-complete candidate with a separately supplied SHA-256. It lists expected results. It does not certify a build. Use the exact installer supplied for testing. The application is named **Session Recovery Desktop Test** so that it can coexist with the older installation. No data migration is expected. Treat a missing control as a gap. Do not use a production interruption, force a shutdown, or risk unsaved work.

| # | Action | Expected result |
|---|---|---|
| 1 | Check the installer with Get-FileHash -Algorithm SHA256 and compare all 64 characters with the supplied digest. | Exact match. Stop on any mismatch. |
| 2 | Install as a standard user in a clean profile. Leave Run on Finish unchecked. | No elevation request, no launch, one distinct Apps entry. Existing installs and data remain unchanged. |
| 3 | Open the C# app manually. Review history and settings. | No legacy captures or settings appear. Fresh defaults and an empty history use a separate data root. |
| 4 | Open two disposable apps and an Explorer folder. Save a capture, reopen Studio and check the timeline. | The selected items persist. Review alone launches nothing. Notes, search, pin, compare and refresh work. |
| 5 | Add an exclusion and test a manual save and an automatic interval with harmless fixtures. | Excluded items do not appear. An automatic snapshot appears on schedule. Pause survives restart and timed pause expires. Explicit capture still works. |
| 6 | Review a restore. Deselect one app and cancel. Repeat with explicit confirmation. | Cancellation opens nothing. Only reviewed items are requested. Existing windows are reused where applicable. The result distinguishes requested, observed and uncertain outcomes. |
| 7 | Use disposable windows with different sizes and maximized state. Change display layout if practical. | Restored windows remain on a visible monitor. No off-screen placement. |
| 8 | Try the four browser modes with harmless test tabs, including duplicates, a private window and an already-open tab. | Smart, Captured, Native and None follow their chosen behavior. Private items stay out. No duplicate tabs. Groups and redaction follow settings. |
| 9 | Try a temporary editor document, developer workspace, terminal and VLC file. | Supported files and workspaces reopen. Media resumes near the captured position. Unsaved-work indicators make no promise to recover text. |
| 10 | Save and reopen a named workspace. Try the tray, startup, low-battery and low-space settings. | These operate only on the new profile. Background state and pause are consistent throughout Studio and the tray. |
| 11 | Exercise undo, history, a no-launch recovery drill, health, privacy scan and the recovery timeline. | A safety checkpoint precedes restore. Undo offers the correct checkpoint. The drill launches nothing. Findings and outcomes describe actual observations. |
| 12 | Test a Recovery Kit with disposable captures and a test password. Try a wrong password. Check JSON round-trip, retention tiers and pinned entries. | Import is explicit. Wrong passwords fail safely. Pinned entries persist. Cleanup leaves existing user files alone. |
| 13 | Try language, right-to-left layout, keyboard navigation, display scaling, themes and settings persistence. | Controls remain readable and reachable, preferences persist, and switching language does not alter data. |
| 14 | In capture history open Support report, generate, change one choice, regenerate, and optionally copy. | No copy occurs on opening or generating. Changing a choice retires the old preview. Only Copy writes the visible report. It contains bounded build, stage, code and outcome fields without identifying information. |
| 15 | Close the app and uninstall. Reinstall the same verified file and check Run on Finish. | Installed binaries and registration are removed. Captures, settings and unrelated files persist. Checked Finish opens one installed app and displays retained history. |
| 16 | Owner recovery trial, when ready, using only disposable work and a normal restart with the relevant logon prompt mode. | An eligible pre-logon checkpoint is available for review. No unapproved replay. Record only which stages worked and what visibly returned. A normal restart does not prove power-loss recovery. |

### Reproducible trials

17. **Selective restore**. In review enter `*.exe;Work*` in Include and `*private*` in Except, then choose **Select matches**. Matching apps and folders should be checked, with exclusions taking priority. Confirm that no application opens until you review the exact list and explicitly consent.
18. **Compare**. Save two captures with one extra folder in the second. Choose the first in From and the second in To. Expect one addition. Reverse them and expect one removal. Neither action should open the folder.
19. **History and undo**. Enable the safety checkpoint in Protection. Leave a second disposable app open before restoring the first. Review the outcome in Diagnostics. A requested app and an observed window are different results. Review undo and cancel. The second app should remain untouched.
20. **Browser privacy**. With disposable tabs, exclude one domain and a separate exact address, then choose Captured mode. Review the saved list. Excluded entries, queries and fragments should be absent. Repeat with and without repeated tabs enabled. Native mode delegates to the browser, so it should reject active site rules.
21. **Playback**. Use a disposable file in VLC with its automatic resume setting enabled and a known saved position. Test two intervals during playback and two while paused. The estimate should advance during playback and hold during pause. An unknown position should stay unknown. Record any drift.
22. **Recovery Kit**. Use a new test password of 12 or more characters. Preview import, cancel, try a wrong password and finally import the valid file. Expect no changes on cancellation or failure and no replacement of existing captures. Keep exported files private.
23. **Sign-in and power**. Save all work first. If testing hibernation, enable the option, choose it from the tray and cancel. There should be no sleep request. Only when ready, accept the action with disposable apps open. Expect a verified pinned checkpoint on resume. Leave actual sleep and restart trials marked unrun until observed.

Use **not run**, **passed**, **failed** or **uncertain** for each row. For a failed stage, share only an allowlisted code and what was observed. Never paste raw logs, screenshots, paths, titles, links or snapshot content.
