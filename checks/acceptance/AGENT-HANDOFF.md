# Session Recovery PR29 — verified Windows acceptance handoff

**Status: PASS / all three jobs green** in [GitHub Actions run 50496626187](https://github.com/Bilalmesk/session-recovery/actions/runs/50496626187), completed 2026-12-19. The earlier native run [50496457241](https://github.com/Bilalmesk/session-recovery/actions/runs/50496457241/job/155810150669) also passed lifecycle/performance; earlier full workflow attempts failed on test-adapter syntax or Windows Python encoding, corrected on this branch only.

## Exact source and evidence

- Merged PR [#29](https://github.com/Bilalmesk/session-recovery/pull/29), source commit `8a7673efe44f8aa4415d73e5e9759e7106ddb7c4`, source tree `572e8014dfe733f25adcf344702a78967f3ea467`.
- Tested acceptance workflow head `68c34acbc5aa974aa09ac12a14a051b4a50dbffe`. A later evidence-only commit does not change the test harness or production files; the successful run is pinned to the tested head, not the evidence commit.
- [Machine-readable final report](results/SessionRecovery-PR29-Windows-Acceptance-Report.json) and [23 result rows](results/SessionRecovery-PR29-Acceptance-Results.csv).
- [Local test script](SessionRecovery-Acceptance.ps1) (parsed and plan-run on hosted Windows; the full local interactive mode is not claimed as tested), [local guide](SessionRecovery-Acceptance-Guide.md), [hosted supervisor](Invoke-AcceptanceLab.ps1), [worker](DesktopLabWorker.ps1), [compiler adapter](Compile-Acceptance.ps1), [performance probe](perf/Program.cs).
- [Desktop lab](https://github.com/Bilalmesk/session-recovery/actions/runs/50496626187/job/155810662983), [browser round trips](https://github.com/Bilalmesk/session-recovery/actions/runs/50496626187/job/155810662901), [source/installer contracts](https://github.com/Bilalmesk/session-recovery/actions/runs/50496626187/job/155810662747).
- The final build's installer SHA-256 is `a8d0682ccf03db92a3a4e40796272b5b1b8bfcf5d72dd1ff08b882229fe34d1b`, inventory SHA-256 is `0faf117a1d7dedfedb5f14a98b55c332d0262c1306f7169571b641d618eabb3b`. Candidate bytes were **not exported**; future builds must record their actual hashes. This is not a release artifact.

## What passed

46 Python installer contract tests; 147 portable native assertion pass lines; zero warnings/errors in both portable .NET builds. Nine disposable browser configurations: brave-native, brave, chrome-native, msedge-native, chromium-native, chromium, chrome, msedge, firefox. Browser fixtures verified synthetic two-page restoration, Brave live capture and exclusion, native site exclusion and protected snapshot read-back, connector disconnection.

Native standard-user installation: silent and checked/unchecked Finish behavior, duplicate refusal (exit 7), manual/automatic protection and three-minute checkpoints, privacy rules, restore cancellation/confirmed fixture restoration, diagnostic explicit copy, graceful close, uninstall and reinstall retention. Four protected captures, five preference revisions and legacy sentinels retained byte-for-byte.

| Sample | UI ready (ms) | Working set (MiB) | Idle CPU (%) |
|---:|---:|---:|---:|
| 1 | 937 | 143.8 | 0.19 |
| 2 | 896 | 144.2 | 0.39 |
| 3 | 902 | 144.3 | 0.00 |

Across both independently passing desktop runs, all six starts were below one second (696–937 ms); working set 143.8–145.4 MiB. Measured on disposable Windows build 26100, not a universal guarantee or a frame-rate benchmark.

## Continue safely

1. Read the report and tests before changing native Studio or installer. Preserve the exact native package identity, explicit Finish choice, installed-payload hash checks, opt-in startup/restore, privacy rules and protected data retention.
2. Treat this as a regression baseline scoped to this exact tree. For a later candidate, review the new source revision/tree, update the isolated reviewed-source pins intentionally, and rerun the source, browser and desktop jobs. Do not reuse an old green result or installer digest as proof of a different build.
3. Do not claim owner-profile recovery, real cross-version in-place upgrade, Windows 10 end-to-end, crash/power-loss recovery or animation FPS from this lab. Installer deliberately refuses in-place upgrade; next Windows 10/actual-owner testing must use a separately approved plan and preserve real profiles.
4. Keep this acceptance branch separate unless the owner specifically approves incorporating reusable test infrastructure via a reviewed PR. No main modification, merge, publication, release, tag, Winget update, real user data access or destructive action authorized by this handoff. Follow explicit owner approval for further actions.

The PowerShell parse fix and UTF-8 workflow encoding fix are acceptance infrastructure only. Production source was never modified.
