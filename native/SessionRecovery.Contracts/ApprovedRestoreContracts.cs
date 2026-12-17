using System.Security.Cryptography;
using System.Text;
using SessionRecovery.Core;

internal static class ApprovedRestoreContracts
{
    private const string FixtureRootKey = "SR_APPROVED_RESTORE_SYNTHETIC_ROOT";
    private const string FixtureTokenKey = "SR_APPROVED_RESTORE_SYNTHETIC_TOKEN";
    private const string FixtureExe = "Owned-Launch.exe";
    private static string Sha(string label) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(label)));
    private static bool HostedWindows => Environment.UserInteractive &&
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted" &&
        Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") == "Bilalmesk/session-recovery";

    private sealed class Lease(string identity, Action request) : ApprovedRestore.ITargetLease
    {
        public string Identity { get; } = identity;
        public void Request() => request();
        public void Dispose() { }
    }

    private sealed class Mock
    {
        internal static string Fingerprint { get; } = Sha("our-capture");
        internal Guid Id { get; } = Guid.NewGuid();
        internal List<int> Requests { get; } = [];
        internal ApprovedRestore.Capture? Capture { get; set; }
        internal Func<ApprovedRestoreTarget, string> Identity { get; set; } = t => Sha(t.Path);
        internal Action<int>? OnRequest { get; set; }
        internal Action? OnRead { get; set; }
        internal Mock() => Capture = new(Id, Fingerprint, [
            new(0, ApprovedRestoreKind.Application, @"C:\Synthetic Only\example.exe"),
            new(1, ApprovedRestoreKind.Folder, @"C:\Synthetic Only\example folder"),
            new(2, ApprovedRestoreKind.Application, @"C:\Synthetic Only\other.exe")]);
        internal ApprovedRestore Engine(string root) => ApprovedRestore.ForContract((id, digest) =>
        {
            OnRead?.Invoke();
            return Capture is { } current && current.Id == id && digest == current.SourceSha256 ? current : null;
        }, (target, _) => new Lease(Identity(target), () => { Requests.Add(target.Index); OnRequest?.Invoke(target.Index); }), root);
        internal ApprovedRestorePlan Plan(string root, params int[] picks) =>
            Engine(root).Review(Id, Fingerprint, picks).Plan ?? throw new InvalidOperationException("Missing synthetic plan.");
    }

    internal static async Task RunAsync(string root, Action<bool, string> check)
    {
        string Receipts(string name) => Path.Combine(root, "restore-requests-" + name);
        var test = new Mock();
        var normalJournal = Receipts("normal");
        var engine = test.Engine(normalJournal);
        var review = engine.Review(test.Id, Mock.Fingerprint, [1, 0]);
        var plan = review.Plan!;
        var approve = plan.Approve(plan.ReviewId);
        check(review.Status == RestoreReviewStatus.Ready && plan.Targets.Select(x => x.Index).SequenceEqual([1, 0]) &&
            !Directory.Exists(normalJournal), "review preserves explicit scope order and causes no disk writes");
        check(plan.Approve(plan.ReviewId) is null && plan.Approve(test.Plan(normalJournal, 0, 1).ReviewId) is null &&
            plan.ReviewId != test.Plan(normalJournal, 0).ReviewId, "one approval only, exact scope and order bound");
        check(test.Plan(normalJournal, 0, 1).Execute(approve).Status == ApprovedRestoreStatus.NotApproved &&
            plan.Execute(null).Status == ApprovedRestoreStatus.NotApproved && test.Requests.Count == 0,
            "review proof is neither consent nor transferable");
        check(plan.ReadPriorOutcomes().Values.All(x => x == PriorRestoreOutcome.NotRequested) &&
            !Directory.Exists(normalJournal), "prior outcomes read without creating a receipt directory");
        test.OnRequest = i =>
        {
            string intent = Path.Combine(normalJournal, $"{plan.ClaimId(i)}.intent.json");
            string accepted = Path.Combine(normalJournal, $"{plan.ClaimId(i)}.accepted.json");
            check(File.Exists(intent) && new FileInfo(intent).Length > 0 && !File.Exists(accepted),
                "flushed intent visible before OS adapter and no premature acknowledgment");
        };
        check(plan.Execute(approve) == new ApprovedRestoreResult(ApprovedRestoreStatus.RequestsRecorded, 2) &&
            test.Requests.SequenceEqual([1, 0]), "explicit app/folder request executed once, in reviewed order");
        check(plan.Execute(approve).Status == ApprovedRestoreStatus.AlreadyUsed && Directory.GetFiles(normalJournal, "*.json")
            .All(name => !File.ReadAllText(name).Contains("Synthetic Only", StringComparison.Ordinal)), "one-shot and redacted receipts");
        var replay = test.Plan(normalJournal, 2, 1);
        check(replay.ReadPriorOutcomes()[1] == PriorRestoreOutcome.RequestAcknowledged &&
            replay.Execute(replay.Approve(replay.ReviewId)).Status == ApprovedRestoreStatus.PriorRequest &&
            test.Requests.Count == 2, "reopened receipt blocks even overlapping scope without partial launch");

        var wrongSource = engine.Review(test.Id, Sha("different"), [0]);
        check(wrongSource.Status == RestoreReviewStatus.CaptureUnavailable &&
            engine.Review(Guid.NewGuid(), Mock.Fingerprint, [0]).Status == RestoreReviewStatus.CaptureUnavailable,
            "a matching file supplied outside the protected provider has no execution entrypoint");
        check(engine.Review(test.Id, Mock.Fingerprint, [0, 0]).Status == RestoreReviewStatus.InvalidSelection &&
            engine.Review(test.Id, Mock.Fingerprint, [0, 10]).Status == RestoreReviewStatus.InvalidSelection &&
            engine.Review(test.Id, Mock.Fingerprint, []).Status == RestoreReviewStatus.InvalidSelection, "bound unique ordinals only");
        test.Identity = _ => Sha("same file");
        check(engine.Review(test.Id, Mock.Fingerprint, [0, 2]).Status == RestoreReviewStatus.InvalidSelection,
            "same executable in two source rows does not launch twice");

        var captured = new Mock();
        var staleSourceJournal = Receipts("stale-source");
        var stale = captured.Plan(staleSourceJournal, 0, 1);
        var saved = captured.Capture!;
        captured.Capture = saved with { SourceSha256 = Sha("changed") };
        check(stale.Execute(stale.Approve(stale.ReviewId)).Status == ApprovedRestoreStatus.CaptureChanged &&
            captured.Requests.Count == 0 && Directory.GetFiles(staleSourceJournal, "*.json").Length == 0,
            "exact captured bytes re-read before launch");
        captured.Capture = saved;
        var swapped = captured.Plan(Receipts("swapped"), 0, 1);
        captured.Capture = saved with { Targets = [saved.Targets[0], saved.Targets[1] with { Path = @"C:\wrong" }] };
        check(swapped.Execute(swapped.Approve(swapped.ReviewId)).Status == ApprovedRestoreStatus.CaptureChanged &&
            captured.Requests.Count == 0, "same digest assertion does not mask a changed typed path");
        captured.Capture = saved;
        var exeChanged = captured.Plan(Receipts("changed-exe"), 0, 1);
        captured.Identity = t => t.Index == 1 ? Sha("replaced folder") : Sha(t.Path);
        check(exeChanged.Execute(exeChanged.Approve(exeChanged.ReviewId)).Status == ApprovedRestoreStatus.TargetChanged &&
            captured.Requests.Count == 0, "all selected target identities must match before any launch");

        var during = new Mock();
        var duringPlan = during.Plan(Receipts("during"), 1, 0);
        during.OnRequest = _ => during.Capture = null;
        check(duringPlan.Execute(duringPlan.Approve(duringPlan.ReviewId)) ==
            new ApprovedRestoreResult(ApprovedRestoreStatus.CaptureChanged, 1) &&
            during.Requests.SequenceEqual([1]), "removal between steps stops the remaining launch");

        var failed = new Mock();
        var failedJournal = Receipts("unknown");
        var failurePlan = failed.Plan(failedJournal, 0, 1);
        failed.OnRequest = _ => throw new IOException("possible launch, then loss of acknowledgment");
        check(failurePlan.Execute(failurePlan.Approve(failurePlan.ReviewId)) ==
            new ApprovedRestoreResult(ApprovedRestoreStatus.UnknownOutcome, 0, 0) &&
            failed.Requests.SequenceEqual([0]), "ambiguous start is not retried and following item is untouched");
        var afterInterrupted = failed.Plan(failedJournal, 1, 0);
        check(afterInterrupted.ReadPriorOutcomes()[0] == PriorRestoreOutcome.Unknown &&
            afterInterrupted.ReadPriorOutcomes()[1] == PriorRestoreOutcome.NotRequested &&
            afterInterrupted.Execute(afterInterrupted.Approve(afterInterrupted.ReviewId)).Status ==
                ApprovedRestoreStatus.PriorRequest && failed.Requests.Count == 1,
            "new engine instance never replays unknown start even with new approved order");

        var interruptedReceipt = new Mock();
        var interruptionJournal = Receipts("short-receipt");
        var interruptedPlan = interruptedReceipt.Plan(interruptionJournal, 0);
        Directory.CreateDirectory(interruptionJournal);
        File.WriteAllText(Path.Combine(interruptionJournal, $"{interruptedPlan.ClaimId(0)}.intent.json"), "{");
        check(interruptedPlan.ReadPriorOutcomes()[0] == PriorRestoreOutcome.Unknown &&
            interruptedPlan.Execute(interruptedPlan.Approve(interruptedPlan.ReviewId)).Status ==
                ApprovedRestoreStatus.PriorRequest && interruptedReceipt.Requests.Count == 0,
            "truncated durable intent blocks replay instead of being treated as not started");

        var ackFault = new Mock();
        var ackJournal = Receipts("ack-fault");
        var ackPlan = ackFault.Plan(ackJournal, 0, 1);
        ackFault.OnRequest = index => File.WriteAllText(Path.Combine(ackJournal,
            $"{ackPlan.ClaimId(index)}.accepted.json"), "damaged");
        check(ackPlan.Execute(ackPlan.Approve(ackPlan.ReviewId)) ==
            new ApprovedRestoreResult(ApprovedRestoreStatus.UnknownOutcome, 0, 0) &&
            ackPlan.ReadPriorOutcomes()[0] == PriorRestoreOutcome.Unknown && ackFault.Requests.SequenceEqual([0]),
            "failed acknowledgment flush remains uncertain, never advances");

        var cancelled = new Mock();
        using var token = new CancellationTokenSource();
        cancelled.OnRequest = _ => token.Cancel();
        var cancelPlan = cancelled.Plan(Receipts("cancel-after"), 0, 1);
        check(cancelPlan.Execute(cancelPlan.Approve(cancelPlan.ReviewId), token.Token) ==
            new ApprovedRestoreResult(ApprovedRestoreStatus.Cancelled, 1) &&
            cancelled.Requests.SequenceEqual([0]) && cancelPlan.ReadPriorOutcomes()[0] == PriorRestoreOutcome.RequestAcknowledged,
            "cancellation after committed dispatch does not hide the accepted request");
        var cancelledPrePlan = cancelled.Plan(Receipts("cancel-before"), 1);
        check(cancelledPrePlan.Execute(cancelledPrePlan.Approve(cancelledPrePlan.ReviewId), token.Token).Status
            == ApprovedRestoreStatus.Cancelled && !Directory.Exists(Receipts("cancel-before")), "pre-cancel writes nothing");

        var busy = new Mock();
        string busyJournal = Receipts("busy");
        var concurrent = busy.Plan(busyJournal, 0);
        using (new RestoreRequestJournal(busyJournal).Open())
            check(concurrent.Execute(concurrent.Approve(concurrent.ReviewId)).Status ==
                ApprovedRestoreStatus.ReceiptUnavailable && busy.Requests.Count == 0, "exclusive receipt writer before launching");
        string badJournal = Receipts("unavailable");
        File.WriteAllText(badJournal, "not a directory");
        var broken = busy.Plan(badJournal, 0);
        check(broken.Execute(broken.Approve(broken.ReviewId)).Status == ApprovedRestoreStatus.ReceiptUnavailable &&
            busy.Requests.Count == 0, "failed intent persistence never dispatches");

        using var entered = new ManualResetEventSlim();
        using var continueExecution = new ManualResetEventSlim();
        var racing = new Mock();
        var racingPlan = racing.Plan(Receipts("racing"), 0);
        var ticket = racingPlan.Approve(racingPlan.ReviewId);
        racing.OnRequest = _ => { entered.Set(); if (!continueExecution.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException(); };
        var first = Task.Run(() => racingPlan.Execute(ticket));
        try
        {
            check(entered.Wait(TimeSpan.FromSeconds(8)) &&
                racingPlan.Execute(ticket).Status == ApprovedRestoreStatus.AlreadyUsed, "racing approval use dispatches at most once");
        }
        finally { continueExecution.Set(); }
        check((await first).AcknowledgedRequests == 1 && racing.Requests.SequenceEqual([0]),
            "first caller's committed request survives a racing caller");

        if (OperatingSystem.IsWindows() && HostedWindows && !WindowsApprovedRestore.IsElevated())
            await RunWindowsFixtureAsync(root, check);
        else Console.WriteLine("SKIP: real direct process launch fixture requires a disposable, non-elevated hosted Windows runner.");
    }

    internal static bool TryRunFixture(string[] args)
    {
        if (Environment.ProcessPath is not { } processPath ||
            !string.Equals(Path.GetFileName(processPath), FixtureExe, StringComparison.OrdinalIgnoreCase)) return false;
        if (args.Length != 0 || !OperatingSystem.IsWindows() || !HostedWindows ||
            Environment.GetEnvironmentVariable(FixtureRootKey) is not { } root ||
            !Guid.TryParseExact(Environment.GetEnvironmentVariable(FixtureTokenKey), "N", out var token) ||
            token == Guid.Empty ||
            !string.Equals(processPath, Path.Combine(root, FixtureExe), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetTempPath()),
                Path.GetDirectoryName(Path.GetDirectoryName(root)), StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(Path.GetDirectoryName(root))!.StartsWith("sr-contracts-", StringComparison.Ordinal) ||
            File.ReadAllText(Path.Combine(root, "owned-marker")) != token.ToString("N"))
            throw new InvalidOperationException("The launched child is not the approved synthetic fixture.");
        using var receipt = new FileStream(Path.Combine(root, "child-started"), FileMode.CreateNew);
        receipt.Write("NO CAPTURED ARGUMENTS"u8);
        receipt.Flush(true);
        return true;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task RunWindowsFixtureAsync(string root, Action<bool, string> check)
    {
        string app = Path.Combine(AppContext.BaseDirectory, "SessionRecovery.Contracts.exe");
        if (!File.Exists(app)) throw new IOException("The hosted restore fixture needs the test-owned app host.");
        string fixture = Directory.CreateDirectory(Path.Combine(root, "approved-owned-fixture")).FullName;
        foreach (string source in Directory.EnumerateFiles(AppContext.BaseDirectory))
        {
            var name = Path.GetFileName(source);
            if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
                File.Copy(source, Path.Combine(fixture, name));
        }
        string exe = Path.Combine(fixture, FixtureExe);
        File.Copy(app, exe);
        string token = Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(fixture, "owned-marker"), token);
        var id = Guid.NewGuid();
        var capture = new ApprovedRestore.Capture(id, Mock.Fingerprint, [new(0, ApprovedRestoreKind.Application, exe)]);
        var plan = ApprovedRestore.ForContract((_, _) => capture, WindowsApprovedRestore.Pin,
            Path.Combine(root, "native-request-receipts")).Review(id, capture.SourceSha256, [0]).Plan;
        check(plan is not null, "real Windows apphost target review");
        try
        {
            Environment.SetEnvironmentVariable(FixtureRootKey, fixture);
            Environment.SetEnvironmentVariable(FixtureTokenKey, token);
            check(plan!.Execute(plan.Approve(plan.ReviewId)) == new ApprovedRestoreResult(ApprovedRestoreStatus.RequestsRecorded, 1),
                "real Windows non-elevated direct launch acknowledged");
        }
        finally
        {
            Environment.SetEnvironmentVariable(FixtureRootKey, null);
            Environment.SetEnvironmentVariable(FixtureTokenKey, null);
        }
        string started = Path.Combine(fixture, "child-started");
        var until = DateTime.UtcNow.AddSeconds(10);
        while ((!File.Exists(started) || new FileInfo(started).Length == 0) && DateTime.UtcNow < until)
            await Task.Delay(100);
        check(File.Exists(started) && File.ReadAllText(started) == "NO CAPTURED ARGUMENTS",
            "exact fixture starts with no captured or implicit app arguments");
    }
}
