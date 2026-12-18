using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using SessionRecovery.Core;
using SessionRecovery.Presentation;

internal static class SnapshotComparisonSessionContracts
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        using var fixture = new ScratchCopies();
        using var mismatched = new ScratchCopies();
        string directory = fixture.DirectoryPath;
        DateTimeOffset now = new(2026, 5, 3, 18, 0, 0, TimeSpan.Zero);
        Guid installation = Guid.Parse("f856f05c-fdc8-4b68-a1d4-e81352642f0e");
        var culture = CultureInfo.GetCultureInfo("en-US");
        var arabic = CultureInfo.GetCultureInfo("ar-MA");
        void Save(string target, string id, int minutes, bool current, bool imported = false, string? captured = null)
        {
            var payload = new Dictionary<string, object?>
            {
                ["schemaVersion"] = 1, ["stateHash"] = "synthetic-presentation",
                ["capturedAt"] = captured ?? now.AddMinutes(minutes).ToString("O"),
                ["provenance"] = new { installationId = installation }, ["imported"] = imported,
                ["apps"] = new[] { new { exe = current ? @"C:\Unshown\New.exe" : @"C:\Unshown\Old.exe",
                    args = new[] { "SYNTHETIC-UNSHOWN-ARG" } } },
                ["explorer"] = new[] { @"C:\Unshown\Folder" },
                ["browsers"] = current ? new[] { new { profiles = new[] { new {
                    tabs = new[] { new { url = "https://unshown.invalid/sample" } } } } } } : []
            };
            if (!current) payload["devWorkspaces"] = new object[0];
            File.WriteAllText(Path.Combine(target, "session-" + id + ".json"), JsonSerializer.Serialize(payload));
        }

        Save(directory, "older", -30, current: false);
        Save(directory, "middle", -20, current: false, captured: "2026-05-03T20:40:00+03:00");
        Save(directory, "newer", -10, current: true, captured: "2026-05-03T17:50:00Z");
        Save(directory, "same-instant", -10, current: false, captured: "2026-05-03T20:50:00+03:00");
        Save(directory, "imported", -5, current: true, imported: true);
        Save(directory, "ambiguous-local-time", -60, current: false, captured: "2026-05-03T08:00:00");
        Save(directory, "unknown-offset", -60, current: false, captured: "2026-05-03T17:55:00-00:00");
        File.Copy(Path.Combine(directory, "session-newer.json"), Path.Combine(directory, "session-zz-newer-replica.json"));
        string Fingerprint() => string.Join(";", Directory.EnumerateFiles(directory).Order().Select(path =>
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))));
        string before = Fingerprint();
        var reader = new SnapshotReader();
        var catalog = await reader.LoadAsync(directory, installation, now);
        RestorePreview? loaded = null;
        int reads = 0;
        async Task<RestorePreview> Read(SnapshotSummary row, CancellationToken token)
        {
            Interlocked.Increment(ref reads);
            var result = await reader.ReadComparablePreviewAsync(directory, row, installationId: installation,
                now: now, cancellationToken: token);
            loaded = result;
            return result;
        }
        using var session = new SnapshotComparisonSession(catalog, culture, Read);
        using var outside = new SnapshotComparisonSession(catalog, directory, installation, culture, now);
        SnapshotComparisonChoice Choice(SnapshotComparisonSession workflow, string id) =>
            workflow.Choices.Single(x => x.Snapshot.FileName == "session-" + id + ".json");
        var newer = Choice(session, "newer");
        var older = Choice(session, "older");
        var middle = Choice(session, "middle");
        var equalTime = Choice(session, "same-instant");
        check(catalog.Rows.Where(row => row.FileName is "session-ambiguous-local-time.json" or "session-unknown-offset.json")
                .Count(row => row.Status == SnapshotStatus.Verified && row.CapturedAt is not null) == 2 &&
            session.Choices.All(choice => choice.Snapshot.FileName is not
                ("session-ambiguous-local-time.json" or "session-unknown-offset.json" or "session-zz-newer-replica.json")),
            "ordinary verified rows with ambiguous time remain displayable but cannot become comparison choices; exact replicas collapse");
        check(newer.Label.Contains("17:50:00", StringComparison.Ordinal) &&
            middle.Label.Contains("17:40:00", StringComparison.Ordinal), "comparison choice labels use the verified instant, not the local wall clock");

        check(session.Choices.Count == 4 && !session.ChoicesTruncated &&
            session.Choices.Where(x => x.Snapshot.CapturedAt == newer.Snapshot.CapturedAt)
                .Select(x => x.ToString()).Distinct().Count() == 2,
            "comparison lists only eligible dated rows and disambiguates identical displayed instants safely");
        check(session.View.Phase == SnapshotComparisonPhase.ChooseCurrent &&
            !await session.CompareAsync() && reads == 0 && session.Current is null && session.Reference is null,
            "comparison does not read or preselect a pair on open");
        check(!session.SelectCurrent(Choice(outside, "newer")) && !session.SelectReference(older) &&
            !await session.CompareAsync() && reads == 0, "comparison rejects foreign choice tokens and reference without a current choice");
        check(session.SelectCurrent(newer) && session.View.Phase == SnapshotComparisonPhase.ChooseReference &&
            session.ReferenceChoices.SequenceEqual([middle, older]) &&
            !session.SelectReference(newer) && !session.SelectReference(equalTime) &&
            !await session.CompareAsync() && reads == 0,
            "same-row or equal-time comparison cannot begin and older choice starts blank");
        check(session.SelectReference(older) && session.View.Phase == SnapshotComparisonPhase.Ready &&
            reads == 0 && await session.CompareAsync() && reads == 2 && loaded?.Status == PreviewStatus.Available,
            "the explicit compare command reopens exactly the chosen pair through the exact reader");
        var report = session.View;
        check(report.Phase == SnapshotComparisonPhase.Results && report.Rows.Count == 4 &&
            report.Rows[0] is { Added: "1", Removed: "1", Available: true } &&
            report.Rows[1] is { Added: "0", Removed: "0", Available: true } &&
            report.Rows[2] is { Added: "1", Removed: "0", Available: true } &&
            report.Rows[3] is { Added: "Unavailable", Removed: "Unavailable", Available: false },
            "comparison presentation distinguishes exact directional counts, zero and unavailable");

        using var arabicSession = new SnapshotComparisonSession(catalog, directory, installation, arabic, now);
        check(arabicSession.SelectCurrent(Choice(arabicSession, "newer")) &&
            arabicSession.SelectReference(Choice(arabicSession, "older")) && await arabicSession.CompareAsync() &&
            arabicSession.View.AddedHeading == "أُضيف" && arabicSession.View.RemovedHeading == "أُزيل" &&
            arabicSession.View.Rows[^1].AccessibleName.Contains("غير متاح"),
            "Arabic comparison supplies accessible labels and unavailable text through the same exact reader");
        var publicText = JsonSerializer.Serialize(report) + JsonSerializer.Serialize(session.Choices) +
            string.Join(" ", session.Choices.Select(x => x.ToString()));
        check(!publicText.Contains("unshown", StringComparison.OrdinalIgnoreCase) &&
            !publicText.Contains("session-", StringComparison.OrdinalIgnoreCase) &&
            !System.Text.RegularExpressions.Regex.IsMatch(publicText, "[a-f0-9]{64}"),
            "comparison view and choice labels do not expose paths, URLs, arguments, filenames or digests");

        check(session.SelectCurrent(middle) && session.Current == middle && session.Reference is null &&
            session.View.Rows.Count == 0 && !await session.CompareAsync(),
            "new current selection clears reference and previously rendered counts");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        check(session.SelectReference(older) && !await session.CompareAsync(cancelled.Token) &&
            session.View.Phase == SnapshotComparisonPhase.Ready && reads == 2,
            "pre-cancelled comparison is not started and does not erase a valid pair");
        await CheckInitialStatusOfEmptySource(catalog, mismatched.DirectoryPath, installation, culture, now, check);
        check(session.SelectCurrent(older) && session.View.Phase == SnapshotComparisonPhase.NoOlderSnapshot &&
            !session.View.CanCompare && session.ReferenceChoices.Count == 0 && !await session.CompareAsync(),
            "oldest available row has an explicit no-older message and cannot request a comparison");

        // Same filenames and installation stamp, but different exact bytes.
        string mismatch = Path.Combine(mismatched.DirectoryPath, "session-older.json");
        Save(mismatched.DirectoryPath, "older", -30, current: true);
        File.SetLastWriteTimeUtc(mismatch, File.GetLastWriteTimeUtc(Path.Combine(directory, "session-older.json")));
        using var wrongSource = new SnapshotComparisonSession(catalog, mismatched.DirectoryPath, installation, culture, now);
        check(wrongSource.SelectCurrent(Choice(wrongSource, "newer")) &&
            wrongSource.SelectReference(Choice(wrongSource, "older")) && await wrongSource.CompareAsync() &&
            wrongSource.View.Phase == SnapshotComparisonPhase.SourceChanged && wrongSource.View.Rows.Count == 0 &&
            !wrongSource.View.CanCompare && !await wrongSource.CompareAsync(),
            "a same-name, same-time replaced source cannot show stale counts or switch source");

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int delayedReads = 0;
        async Task<RestorePreview> Delayed(SnapshotSummary row, CancellationToken token)
        {
            if (Interlocked.Increment(ref delayedReads) == 1)
            {
                entered.SetResult();
                await release.Task;
                return await Read(row, CancellationToken.None); // Emulates a non-cooperative reader.
            }
            return await Read(row, token);
        }
        using var race = new SnapshotComparisonSession(catalog, culture, Delayed);
        check(race.SelectCurrent(Choice(race, "newer")) && race.SelectReference(Choice(race, "older")),
            "comparison race fixture selects an exact pair");
        var oldRequest = race.CompareAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        check(race.View.Phase == SnapshotComparisonPhase.Comparing && !await race.CompareAsync(),
            "a duplicate Compare cannot run while the same pair is in flight");
        check(race.SelectCurrent(Choice(race, "middle")) && race.SelectReference(Choice(race, "older")) &&
            await race.CompareAsync() && race.View.Rows[0].Added == "0",
            "comparison after selection change can publish a different exact pair");
        var newest = race.View;
        release.SetResult();
        check(!await oldRequest && ReferenceEquals(race.View, newest) && delayedReads == 3,
            "late old comparison neither reads its second source nor replaces the newer rendered result");

        for (int scenario = 0; scenario < 3; scenario++)
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var sawCancellation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool failObserver = scenario == 1;
            async Task<RestorePreview> DuringExit(SnapshotSummary row, CancellationToken token)
            {
                using var registration = token.Register(() =>
                {
                    sawCancellation.TrySetResult();
                    if (failObserver) throw new IOException("synthetic cancellation observer failure");
                });
                started.TrySetResult();
                await finish.Task;
                return await Read(row, CancellationToken.None);
            }
            using var exit = new SnapshotComparisonSession(catalog, culture, DuringExit);
            _ = exit.SelectCurrent(Choice(exit, "newer"));
            _ = exit.SelectReference(Choice(exit, "older"));
            using var external = new CancellationTokenSource();
            Task<bool> pending = exit.CompareAsync(external.Token);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            SnapshotComparisonPhase expected;
            if (scenario == 2) { exit.Dispose(); expected = SnapshotComparisonPhase.Closed; }
            else if (scenario == 1) { exit.Reset(); expected = SnapshotComparisonPhase.ChooseCurrent; }
            else { external.Cancel(); expected = SnapshotComparisonPhase.Ready; }
            await sawCancellation.Task.WaitAsync(TimeSpan.FromSeconds(5));
            finish.SetResult();
            check(!await pending && exit.View.Rows.Count == 0 && exit.View.Phase == expected,
                scenario switch
                {
                    2 => "dispose invalidates an in-flight comparison before its late result",
                    1 => "leaving invalidates late results even with a failing cancellation observer",
                    _ => "external cancellation leaves only explicit retry"
                });
            exit.Dispose();
            check(exit.View.Phase == SnapshotComparisonPhase.Closed && !await exit.CompareAsync(),
                "disposed comparison cannot read or present again");
        }
        var blockedEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockedReleaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observerExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseObserver = new ManualResetEventSlim();
        using var callerCancellation = new CancellationTokenSource();
        async Task<RestorePreview> BlockingObserver(SnapshotSummary row, CancellationToken token)
        {
            _ = token.Register(() =>
            {
                observerEntered.TrySetResult();
                try
                {
                    releaseObserver.Wait(TimeSpan.FromSeconds(15));
                    throw new IOException("synthetic blocked observer fault");
                }
                finally { observerExited.TrySetResult(); }
            });
            blockedEntered.TrySetResult();
            await blockedReleaseRead.Task;
            return await Read(row, CancellationToken.None);
        }
        using (var blocked = new SnapshotComparisonSession(catalog, culture, BlockingObserver))
        {
            _ = blocked.SelectCurrent(Choice(blocked, "newer"));
            _ = blocked.SelectReference(Choice(blocked, "older"));
            Task<bool> pending = blocked.CompareAsync(callerCancellation.Token);
            await blockedEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task stopCall = Task.Run(callerCancellation.Cancel);
            try
            {
                await observerEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await stopCall.WaitAsync(TimeSpan.FromSeconds(5));
                blockedReleaseRead.TrySetResult();
                check(!await pending.WaitAsync(TimeSpan.FromSeconds(5)) && !observerExited.Task.IsCompleted &&
                    blocked.View.Phase == SnapshotComparisonPhase.Ready,
                    "caller cancellation and request retirement do not run or wait for a blocked throwing reader observer");
            }
            finally
            {
                blockedReleaseRead.TrySetResult();
                releaseObserver.Set();
                await observerExited.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        foreach (int heldRead in new[] { 1, 2 })
        {
            using var caller = new CancellationTokenSource();
            using var allowRelay = new ManualResetEventSlim();
            var readEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var returnRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var leadingCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int lateReads = 0;
            CancellationToken observedReaderToken = default;
            async Task<RestorePreview> HoldExactRead(SnapshotSummary row, CancellationToken token)
            {
                if (Interlocked.Increment(ref lateReads) == heldRead)
                {
                    observedReaderToken = token;
                    readEntered.TrySetResult();
                    await returnRead.Task;
                }
                return await Read(row, CancellationToken.None);
            }
            using var delayedRelay = new SnapshotComparisonSession(catalog, culture, HoldExactRead);
            _ = delayedRelay.SelectCurrent(Choice(delayedRelay, "newer"));
            _ = delayedRelay.SelectReference(Choice(delayedRelay, "older"));
            Task<bool> pending = delayedRelay.CompareAsync(caller.Token);
            await readEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // Cancel runs callbacks in LIFO order; this later callback holds
            // the caller after its flag flips and before the relay can run.
            using var block = caller.Token.Register(() =>
            {
                leadingCallback.TrySetResult();
                allowRelay.Wait(TimeSpan.FromSeconds(15));
            });
            Task stopCaller = Task.Run(caller.Cancel);
            try
            {
                await leadingCallback.Task.WaitAsync(TimeSpan.FromSeconds(5));
                check(caller.IsCancellationRequested && !observedReaderToken.IsCancellationRequested,
                    "caller flag is already set while an earlier LIFO callback delays relay");
                returnRead.TrySetResult();
                check(!await pending.WaitAsync(TimeSpan.FromSeconds(5)) && lateReads == heldRead &&
                    !stopCaller.IsCompleted && observedReaderToken.IsCancellationRequested &&
                    delayedRelay.View.Phase == SnapshotComparisonPhase.Ready && delayedRelay.View.Rows.Count == 0,
                    heldRead == 1 ? "caller cancellation flag prevents the second read before relay"
                        : "caller cancellation flag suppresses publication before relay");
            }
            finally
            {
                returnRead.TrySetResult();
                allowRelay.Set();
                await stopCaller.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        using (var many = new ScratchCopies())
        {
            for (int i = 0; i < 258; i++)
                Save(many.DirectoryPath, "bounded-" + i.ToString(CultureInfo.InvariantCulture), -1 - i, current: false);
            var large = await reader.LoadAsync(many.DirectoryPath, installation, now);
            using var bounded = new SnapshotComparisonSession(large, many.DirectoryPath, installation, culture, now);
            check(bounded.ChoicesTruncated && bounded.Choices.Count == 256 &&
                Choice(bounded, "bounded-255") == bounded.Choices[^1] &&
                bounded.Current is null && !await bounded.CompareAsync(),
                "large catalog choices are bounded, truncation is explicit and the session does not auto-select");
        }
        check(before == Fingerprint(), "comparison leaves all catalog fixture bytes unchanged");
    }

    private static async Task CheckInitialStatusOfEmptySource(SnapshotCatalog catalog, string empty, Guid installation,
        CultureInfo culture, DateTimeOffset now, Action<bool, string> check)
    {
        using var emptyCatalog = new SnapshotComparisonSession(catalog, empty, installation, culture, now);
        _ = emptyCatalog.SelectCurrent(emptyCatalog.Choices.First());
        _ = emptyCatalog.SelectReference(emptyCatalog.ReferenceChoices.First());
        var result = await emptyCatalog.CompareAsync();
        check(result && emptyCatalog.View.Phase == SnapshotComparisonPhase.Unavailable &&
            emptyCatalog.View.Rows.Count == 0, "missing source shows unavailable rather than fabricated differences");
    }
}
