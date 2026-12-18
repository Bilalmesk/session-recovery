internal static class CaptureFixtureDiagnosticsContracts
{
    internal static void Run(Action<bool, string> check)
    {
        using var lifetime = new StringWriter();
        CaptureFixtureDiagnostics.Stage(lifetime.WriteLine, CaptureFixtureDiagnostics.ChildStage.Entry);
        CaptureFixtureDiagnostics.Stage(lifetime.WriteLine, CaptureFixtureDiagnostics.ChildStage.Sta);
        CaptureFixtureDiagnostics.Stage(lifetime.WriteLine, CaptureFixtureDiagnostics.ChildStage.SourceInitialized);
        CaptureFixtureDiagnostics.Stage(lifetime.WriteLine, CaptureFixtureDiagnostics.ChildStage.ContentRendered);
        CaptureFixtureDiagnostics.Stage(lifetime.WriteLine, (CaptureFixtureDiagnostics.ChildStage)999);
        check(lifetime.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).SequenceEqual([
            "Capture fixture stage: child-entry.",
            "Capture fixture stage: sta-entry.",
            "Capture fixture stage: source-initialized.",
            "Capture fixture stage: first-content-rendered."
        ]), "capture fixture trace emits four coarse known markers and no arbitrary text");

        var observed = new List<nint>();
        int rechecks = 0;
        var count = CaptureFixtureDiagnostics.Observe(42, [7],
            (_, visit) =>
            {
                foreach (var value in Enumerable.Range(1, 8))
                    if (!visit(value)) break;
            },
            window => (int)window switch
            {
                1 => (99u, 7u), // Foreign process
                2 => (42u, 99u), // Different thread, even though PID matches
                3 => (0u, 0u), // Window disappeared during snapshot
                8 => ++rechecks == 1 ? (42u, 7u) : (0u, 0u), // Disappears after the initial owner check
                _ => (42u, 7u)
            },
            window => { observed.Add(window); return (int)window is 4 or 5 or 7 or 8; },
            window => (int)window is 4 or 7 or 8);
        check(count == new CaptureFixtureDiagnostics.Counts(4, 3, 2, false) &&
            observed.SequenceEqual(new nint[] { 4, 5, 6, 7, 8 }),
            "capture fixture filters foreign windows before inspection and discards vanished windows");

        int calls = 0;
        var threadLimit = CaptureFixtureDiagnostics.Observe(42,
            Enumerable.Range(1, 500).Select(i => (uint)i),
            (_, _) => calls++,
            _ => throw new InvalidOperationException(), _ => false, _ => false);
        check(calls == CaptureFixtureDiagnostics.MaximumThreads && threadLimit is { Bounded: true },
            "capture fixture bounds the number of checked threads");

        calls = 0;
        var windowLimit = CaptureFixtureDiagnostics.Observe(42, [7, 8],
            (_, visit) =>
            {
                for (int i = 0; i < 500; i++)
                {
                    calls++;
                    if (!visit(i + 1)) break;
                }
            },
            _ => (99u, 7u), _ => throw new InvalidOperationException(), _ => false);
        check(calls == CaptureFixtureDiagnostics.MaximumWindows && windowLimit is { Owned: 0, Bounded: true },
            "capture fixture bounds examined windows even when they all fail the ownership test");

        int ownershipReads = 0, falseReturns = 0, threadCalls = 0;
        var overeager = CaptureFixtureDiagnostics.Observe(42, [7, 8],
            (_, visit) =>
            {
                threadCalls++;
                for (int i = 0; i < 500; i++) // Deliberately ignores the stop sentinel.
                    if (!visit(i + 1)) falseReturns++;
            },
            _ => { ownershipReads++; return (99u, 7u); },
            _ => throw new InvalidOperationException(), _ => false);
        check(overeager is { Owned: 0, Bounded: true } && threadCalls == 1 &&
            ownershipReads == CaptureFixtureDiagnostics.MaximumWindows &&
            falseReturns == 501 - CaptureFixtureDiagnostics.MaximumWindows,
            "capture fixture does not query after its budget even when the enumerator ignores stop");

        bool escapedNativeCallback = false;
        var faultReturns = new List<bool>();
        threadCalls = 0;
        CaptureFixtureDiagnostics.Counts? fault = CaptureFixtureDiagnostics.Observe(42, [7, 8],
            (_, visit) =>
            {
                threadCalls++;
                try
                {
                    faultReturns.Add(visit(1));
                    faultReturns.Add(visit(2));
                }
                catch (Exception) { escapedNativeCallback = true; }
            },
            _ => (42u, 7u), _ => throw new IOException("synthetic-callback-private-path"), _ => false);
        check(fault is null && !escapedNativeCallback && threadCalls == 1 &&
            faultReturns.SequenceEqual([false, false]),
            "capture fixture catches callback errors before returning and stops with unavailable evidence");

        var diagnostic = new List<string>();
        CaptureFixtureDiagnostics.Report(() => count, diagnostic.Add);
        CaptureFixtureDiagnostics.Report(() => null, diagnostic.Add);
        CaptureFixtureDiagnostics.Report(() => fault, diagnostic.Add);
        CaptureFixtureDiagnostics.Report(() => throw new IOException("synthetic-private-path"), diagnostic.Add);
        CaptureFixtureDiagnostics.Report(() => count, _ => throw new IOException("output is gone"));
        CaptureFixtureDiagnostics.Stage(_ => throw new IOException("output is gone"),
            CaptureFixtureDiagnostics.ChildStage.Entry);
        check(diagnostic.SequenceEqual([
            "Capture fixture window sample: own=4, visible=3, visible-ownerless=2, bounded=no.",
            "Capture fixture window sample: unavailable.",
            "Capture fixture window sample: unavailable.",
            "Capture fixture window sample: unavailable."
        ]), "capture failure diagnostics never throw, print IDs, or disclose observer errors");
    }
}
