using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using SessionRecovery.Core;

internal static class DryRestoreContracts
{
    private sealed class BogusApproval : DryRestorePlan.IApproval { }

    internal static async Task RunAsync(string fixtures, Guid installation, DateTimeOffset now, Action<bool, string> check)
    {
        var home = Directory.CreateDirectory(Path.Combine(fixtures, "dry-restore")).FullName;
        var path = Path.Combine(home, "session-selected.json");
        string clean = """
            {
              "schemaVersion":1,"capturedAt":"2026-12-14T09:00:00Z","stateHash":"example",
              "provenance":{"format":1,"installationId":"INSTALLATION"},
              "syntheticFixture":"restore-dry-run-v1",
              "apps":[
                {"name":"Editor","exe":"fixture://apps/editor","args":["fixture-private-arg"],"documents":["fixture://docs/draft","fixture://docs/draft"]},
                {"name":"Terminal","exe":"fixture://apps/terminal","unsavedWindows":1,"documents":["fixture://docs/outline"]},
                {"name":"Unknown","exe":"not-an-allowlisted-fixture","documents":[]}
              ],
              "explorer":["fixture://folders/project","fixture://folders/project","fixture://folders/archive"],
              "browsers":[{
                "name":"Sample Browser","exe":"fixture://apps/browser","kind":"chromium",
                "profiles":[
                  {"directory":"fixture://profiles/a","tabs":[
                    {"url":"fixture://tabs/atlas"},{"url":"fixture://tabs/atlas"},{"url":"fixture://tabs/timetable"},
                    {"url":"https://outside.example.invalid/private"}
                  ]},
                  {"directory":"fixture://profiles/b","tabs":[{"url":"fixture://tabs/atlas"}]}
                ]
              }]
            }
            """.Replace("INSTALLATION", installation.ToString("D"), StringComparison.Ordinal);
        File.WriteAllText(path, clean, Encoding.UTF8);
        var original = File.ReadAllBytes(path);
        var oldMtime = File.GetLastWriteTimeUtc(path);
        var reader = new SnapshotReader();
        var row = (await reader.LoadAsync(home, installation, now)).Rows.Single();
        check(row.Status == SnapshotStatus.Verified && !row.RequiresConfirmation, "dry restore: verified synthetic origin");

        DemoSelection editor = new(DemoKind.App, 0), terminal = new(DemoKind.App, 1);
        DemoSelection draft = new(DemoKind.Document, 0, 0);
        DemoSelection draftAgain = new(DemoKind.Document, 0, 1);
        DemoSelection outline = new(DemoKind.Document, 1, 0);
        DemoSelection project = new(DemoKind.Folder, 0), projectAgain = new(DemoKind.Folder, 1);
        DemoSelection profileA = new(DemoKind.BrowserProfile, 0, 0), profileB = new(DemoKind.BrowserProfile, 0, 1);
        DemoSelection atlas = new(DemoKind.BrowserTab, 0, 0, 0), atlasAgain = new(DemoKind.BrowserTab, 0, 0, 1);
        DemoSelection timetable = new(DemoKind.BrowserTab, 0, 0, 2), otherAtlas = new(DemoKind.BrowserTab, 0, 1, 0);
        DemoSelection[] scope = [otherAtlas, terminal, profileB, draftAgain, project, profileA, atlas,
            timetable, outline, editor, draft, projectAgain, atlasAgain];

        var pausedCapture = new CapturePause(PauseState.Active);
        var opts = new PreviewOptions { LaunchOrder = ["Editor", "Editor"], TabMode = TabMode.Smart };
        Task<DemoReview> Review(DemoSelection[] picks, PreviewOptions? options = null, SnapshotSummary? selected = null,
            Guid? id = null, CancellationToken token = default) =>
            DryRestorePlanner.ReviewAsync(home, selected ?? row, id ?? installation, now, options ?? opts,
                pausedCapture, picks, token);
        static DryRestorePlan Ready(DemoReview review) => review.Status == DemoPlanStatus.Ready && review.Plan is { } plan
            ? plan : throw new InvalidOperationException("Expected a reviewable fixture plan.");

        var plan = Ready(await Review(scope));
        DemoStep[] expected =
        [
            new(DemoOperation.Application, DemoTarget.Editor),
            new(DemoOperation.Document, DemoTarget.Draft, DemoTarget.Editor),
            new(DemoOperation.Application, DemoTarget.Terminal),
            new(DemoOperation.Document, DemoTarget.Outline, DemoTarget.Terminal),
            new(DemoOperation.Folder, DemoTarget.Project),
            new(DemoOperation.CapturedBrowser, DemoTarget.ProfileA, DemoTarget.Browser),
            new(DemoOperation.CapturedTab, DemoTarget.Atlas, DemoTarget.ProfileA),
            new(DemoOperation.CapturedTab, DemoTarget.Timetable, DemoTarget.ProfileA),
            new(DemoOperation.CapturedBrowser, DemoTarget.ProfileB, DemoTarget.Browser),
            new(DemoOperation.CapturedTab, DemoTarget.Atlas, DemoTarget.ProfileB)
        ];
        check(plan.Steps.SequenceEqual(expected) && plan.CaptureState == PauseState.Active,
            "dry restore: ordered exact app/doc/folder/profile/tab scope and per-profile dedup");
        var reordered = Ready(await Review(scope.Reverse().ToArray()));
        check(reordered.ReviewId == plan.ReviewId && reordered.Steps.SequenceEqual(expected),
            "dry restore: stable output independent of selection input ordering");
        var changedScope = Ready(await Review(scope.Where(x => x != draftAgain).ToArray()));
        check(changedScope.ReviewId != plan.ReviewId && changedScope.Steps.SequenceEqual(plan.Steps),
            "dry restore: exact approval changes even when normalized work is equal");
        check(Ready(await Review([editor, terminal], opts with { LaunchOrder = [] })).Steps[0].Target == DemoTarget.Terminal,
            "dry restore: unsaved work leads when no explicit priority is configured");
        var noDedupe = Ready(await Review(scope, opts with { DeduplicateTabs = false }));
        check(noDedupe.Steps.Count == expected.Length + 1 &&
            noDedupe.Steps.Count(x => x == new DemoStep(DemoOperation.CapturedTab, DemoTarget.Atlas, DemoTarget.ProfileA)) == 2,
            "dry restore: explicit no-dedup only preserves repeated chosen tabs");
        var native = Ready(await Review([profileA], opts with { TabMode = TabMode.Native }));
        check(native.Steps.SequenceEqual([new(DemoOperation.NativeBrowser, DemoTarget.ProfileA, DemoTarget.Browser)]) &&
            native.ReviewId != plan.ReviewId, "dry restore: explicitly scoped native profile plans no captured tabs");
        foreach (var invalid in new DemoSelection[][] { [], [draft], [atlas], [editor, editor],
            [new(DemoKind.App, 99)], [profileA], [editor, new(DemoKind.Document, 0, -1)], [new((DemoKind)97, 0)] })
            check((await Review(invalid)).Status == DemoPlanStatus.InvalidScope, "dry restore: invalid or broadened selection refused");
        check((await Review([profileA, atlas], opts with { TabMode = TabMode.Native })).Status == DemoPlanStatus.InvalidScope &&
            (await Review([profileA, atlas], opts with { TabMode = TabMode.None })).Status == DemoPlanStatus.InvalidScope &&
            (await Review([profileA, atlas], opts with { RestoreBrowsers = false })).Status == DemoPlanStatus.InvalidScope,
            "dry restore: unavailable or wider browser scope cannot be silently accepted");
        check((await Review([editor], opts with { ForceRunningApps = true })).Status == DemoPlanStatus.InvalidScope,
            "dry restore: force cannot cross mock safety gate");
        check((await Review([new(DemoKind.App, 2)])).Status == DemoPlanStatus.NotAllowed &&
            (await Review([profileA, new(DemoKind.BrowserTab, 0, 0, 3)])).Status == DemoPlanStatus.NotAllowed,
            "dry restore: unknown executable or external address cannot reach adapter");

        var recorded = new ConcurrentQueue<DemoStep>();
        ValueTask<bool> Record(DemoStep step, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            recorded.Enqueue(step);
            return ValueTask.FromResult(true);
        }
        var reject = await plan.SimulateAsync(null, () => false, Record);
        check(reject == new DemoRun(DemoRunStatus.NotAccepted, 0, 0) && recorded.IsEmpty,
            "dry restore: no acceptance, no work");
        check(plan.Accept(changedScope.ReviewId) is null &&
            (await plan.SimulateAsync(new BogusApproval(), () => false, Record)).Status == DemoRunStatus.NotAccepted &&
            (await plan.SimulateAsync(reordered.Accept(reordered.ReviewId), () => false, Record)).Status == DemoRunStatus.NotAccepted &&
            recorded.IsEmpty, "dry restore: foreign, forged and edited approval rejected");
        var approval = plan.Accept(plan.ReviewId);
        var tries = await Task.WhenAll(plan.SimulateAsync(approval, () => false, Record),
            plan.SimulateAsync(approval, () => false, Record));
        check(tries.Count(x => x == new DemoRun(DemoRunStatus.Completed, expected.Length, expected.Length)) == 1 &&
            tries.Count(x => x == new DemoRun(DemoRunStatus.ApprovalUsed, 0, 0)) == 1 &&
            recorded.SequenceEqual(expected), "dry restore: approved ordered run, no replay even concurrently");
        check(original.SequenceEqual(File.ReadAllBytes(path)) && oldMtime == File.GetLastWriteTimeUtc(path) &&
            Directory.EnumerateFiles(home).Count() == 1, "dry restore: successful simulation neither changes nor adds source files");
        check(!JsonSerializer.Serialize(recorded).Contains("fixture-private-arg", StringComparison.Ordinal) &&
            !JsonSerializer.Serialize(recorded).Contains("://", StringComparison.Ordinal),
            "dry restore: mock actions expose no source arguments or path/address strings");
        recorded.Clear();

        var paused = await plan.SimulateAsync(plan.Accept(plan.ReviewId), () => recorded.Count == 1, Record);
        check(paused == new DemoRun(DemoRunStatus.Paused, 1, 1) && recorded.SequenceEqual(expected.Take(1)),
            "dry restore: explicit simulation pause blocks remaining mock steps");
        recorded.Clear();
        var failed = await plan.SimulateAsync(plan.Accept(plan.ReviewId), () => false, (step, _) =>
        {
            if (recorded.Count == 1) throw new InvalidOperationException("fixture-private-exception");
            recorded.Enqueue(step);
            return ValueTask.FromResult(true);
        });
        check(failed == new DemoRun(DemoRunStatus.Failed, 1, 2) && recorded.Count == 1,
            "dry restore: sanitized exception halts dependency chain without retry");
        var declined = await plan.SimulateAsync(plan.Accept(plan.ReviewId), () => false, (_, _) => ValueTask.FromResult(false));
        check(declined == new DemoRun(DemoRunStatus.Failed, 0, 1),
            "dry restore: explicit adapter rejection stops immediately");

        using (var cancelled = new CancellationTokenSource())
        {
            var stopped = await plan.SimulateAsync(plan.Accept(plan.ReviewId), () => false, (_, _) =>
            {
                cancelled.Cancel();
                return ValueTask.FromResult(true);
            }, cancelled.Token);
            check(stopped == new DemoRun(DemoRunStatus.Cancelled, 1, 1),
                "dry restore: cancellation between mock steps preserves completed count");
            check((await plan.SimulateAsync(plan.Accept(plan.ReviewId), () => false, Record, cancelled.Token)) ==
                new DemoRun(DemoRunStatus.Cancelled, 0, 0), "dry restore: pre-cancel performs no dispatch");
        }

        var staleApproval = plan.Accept(plan.ReviewId);
        File.WriteAllText(path, clean.Replace("fixture-private-arg", "replaced-source", StringComparison.Ordinal), Encoding.UTF8);
        File.SetLastWriteTimeUtc(path, oldMtime);
        recorded.Clear();
        check((await Review([editor])).Status == DemoPlanStatus.Changed &&
            (await plan.SimulateAsync(staleApproval, () => false, Record)).Status == DemoRunStatus.SourceChanged &&
            recorded.IsEmpty, "dry restore: replacement reusing name/mtime invalidates planning and approval");

        async Task<SnapshotSummary> Replace(string input, Guid id)
        {
            File.WriteAllText(path, input, Encoding.UTF8);
            return (await reader.LoadAsync(home, id, now)).Rows.Single();
        }
        var imported = await Replace(clean.Insert(clean.IndexOf('{') + 1, "\"imported\":true,"), installation);
        check((await Review([editor], selected: imported)).Status == DemoPlanStatus.Untrusted, "dry restore: imported source denied");
        var unmarked = await Replace(clean.Replace("restore-dry-run-v1", "ordinary-capture", StringComparison.Ordinal), installation);
        check((await Review([editor], selected: unmarked)).Status == DemoPlanStatus.Untrusted, "dry restore: non-fixture source denied");
        var futureOrigin = await Replace(clean.Replace("\"format\":1", "\"format\":8", StringComparison.Ordinal), installation);
        check((await Review([editor], selected: futureOrigin)).Status == DemoPlanStatus.Untrusted,
            "dry restore: unrecognized provenance version cannot authorize simulation");
        var mismatch = await Replace(clean, Guid.NewGuid());
        check((await Review([editor], selected: mismatch)).Status == DemoPlanStatus.Untrusted &&
            (await Review([editor], id: Guid.NewGuid())).Status == DemoPlanStatus.Untrusted, "dry restore: mismatched origin denied");
        var warning = await Replace(clean.Replace("\"stateHash\":\"example\"", "\"stats\":{\"apps\":75}", StringComparison.Ordinal),
            installation);
        check((await Review([editor], selected: warning)).Status == DemoPlanStatus.Untrusted,
            "dry restore: structurally uncertain capture never reaches recorder");
        var ambiguous = await Replace(clean.Replace("\"exe\":\"fixture://apps/editor\"",
            "\"exe\":\"fixture://apps/editor\",\"EXE\":\"unsafe\"", StringComparison.Ordinal), installation);
        check((await Review([editor], selected: ambiguous)).Plan is null, "dry restore: ambiguous nested executable alias refused");
        File.WriteAllBytes(path, original);
        File.SetLastWriteTimeUtc(path, oldMtime);
        var finallyReady = Ready(await Review([editor]));
        check((await finallyReady.SimulateAsync(finallyReady.Accept(finallyReady.ReviewId), () => true, Record)).Status ==
            DemoRunStatus.Paused && original.SequenceEqual(File.ReadAllBytes(path)) && oldMtime == File.GetLastWriteTimeUtc(path),
            "dry restore: no writes, capture has original bytes and mtime on exit");
    }
}
