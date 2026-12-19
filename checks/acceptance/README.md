# PR29 hosted-only acceptance adapters

Authorized test branch only. Source pinned to 8a7673efe44f8aa4415d73e5e9759e7106ddb7c4 / tree 572e8014dfe733f25adcf344702a78967f3ea467. No production changes, release, tag, Winget, personal profile, installer upload, or merge.

The original local PowerShell artifact is parse-checked and plan-run. The hosted lifecycle uses the repository's existing Windows standard-user lab compiler/supervisor/worker with a separate explicit branch gate and exact reviewed source checkout, additional duplicate-install refusal, retained capture reinstall, and native UI performance probe. The host is disposable and the local account is created by the supervisor; approval was granted for the fixture uninstalls. Browser job invokes the exact checked-in nine-case browser fixture on a separate disposable runner.

Acceptance budgets: three launches, actual Capture UI ready <=20s, working set <=750 MiB, idle CPU <=15% of available logical CPU, graceful exit. These are operator-selected budgets, not release claims. No owner restoration or actual personal data is tested.

## Final verified results and continuation

[Agent handoff](AGENT-HANDOFF.md) — final full-green run, tested source/branch pins, test evidence, and next-step boundaries. [JSON report](results/SessionRecovery-PR29-Windows-Acceptance-Report.json) · [CSV results](results/SessionRecovery-PR29-Acceptance-Results.csv) · [Local guide](SessionRecovery-Acceptance-Guide.md).
