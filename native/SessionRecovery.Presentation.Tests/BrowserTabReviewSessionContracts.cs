using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using SessionRecovery.Core;
using SessionRecovery.Presentation;

internal static class BrowserTabReviewSessionContracts
{
    private const string First = "https://review.test/First";
    private const string Third = "https://second.test/%D9%85%D9%84%D9%81";
    private static readonly TimeSpan TestLimit = TimeSpan.FromSeconds(8);

    internal static async Task RunAsync(Action<bool, string> check)
    {
        using var fixture = new Fixture();
        var a = fixture.Create([(1, 2, true, First), (1, 4, false, First), (3, 1, false, Third)]);
        var b = fixture.Create([(1, 2, false, "https://other.test/Current")]);
        var empty = fixture.Create([]);
        var wrong = fixture.Create([(1, 2, false, First)], "A different fixture purpose");
        using var session = new BrowserTabReviewSession(fixture.Reader);

        check(!await session.LoadAsync() && session.View.Phase == BrowserTabPanelPhase.NoSource &&
            fixture.Requests.IsEmpty, "browser review has no discovery, spontaneous reads, or default source");
        check(session.SetAdmittedSource(a) && session.View.CanLoad && await session.LoadAsync(),
            "an explicit independently admitted exact source publishes a protected preview");
        var firstRows = session.View.Rows.ToArray();
        check(firstRows.Select(row => (row.Window, row.Tab, row.Pinned)).SequenceEqual(
            [(1, 2, true), (1, 4, false), (3, 1, false)]) && session.View.Phase == BrowserTabPanelPhase.Choosing &&
            session.TryGetExactLocation(firstRows[0], out var first) && first == First &&
            fixture.Requests.Single() == a,
            "current source exposes only its deliberate canonical locations and opaque-coordinate choices");
        check(!(JsonSerializer.Serialize(session.View) + session.View + string.Join(" ", firstRows.AsEnumerable()))
            .Contains("review.test", StringComparison.Ordinal),
            "ordinary browser panel views, row diagnostics and serialization do not contain tab URLs");

        var fabricated = new BrowserTabPanelRow(1, 2, true);
        check(!session.TryGetExactLocation(fabricated, out var refused) && refused is null &&
            !await session.ReviewAsync([fabricated]) && !await session.ReviewAsync([firstRows[0], firstRows[0]]) &&
            !await session.ReviewAsync([]) && !await session.ReviewAsync(new BrowserTabPanelRow[33]) &&
            fixture.Requests.Count == 1,
            "fabricated, duplicate, empty and over-budget choices deny without taking a protected read");

        check(await session.ReviewAsync([firstRows[2], firstRows[1], firstRows[0]]) &&
            session.View.Phase == BrowserTabPanelPhase.Reviewed && fixture.Requests.SequenceEqual([a, a]),
            "selection reopens exactly the same independently admitted protected bytes");
        var checkedRows = session.View.Rows.ToArray();
        check(checkedRows.Select(row => (row.Window, row.Tab)).SequenceEqual([(3, 1), (1, 4), (1, 2)]) &&
            checkedRows.Zip(new[] { Third, First, First }).All(pair =>
                session.TryGetExactLocation(pair.First, out var exact) && exact == pair.Second) &&
            !session.TryGetExactLocation(firstRows[0], out _) && !await session.ReviewAsync(firstRows),
            "review issues fresh exact locations in selection order and retires even equivalent preview rows");

        check(session.SetAdmittedSource(a) && session.View.Rows.Count == 0 &&
            !session.TryGetExactLocation(checkedRows[0], out _) &&
            await session.LoadAsync() && !session.TryGetExactLocation(firstRows[0], out _) &&
            !await session.ReviewAsync([firstRows[0]]),
            "re-entering the very same source still invalidates retired UI-generation row handles");

        var changedRow = session.View.Rows[0];
        fixture.Replace(a, b);
        check(await session.ReviewAsync([changedRow]) && session.View.Phase == BrowserTabPanelPhase.SourceChanged &&
            session.View.Rows.Count == 0 && !session.TryGetExactLocation(changedRow, out var previous) && previous is null &&
            !session.View.CanLoad,
            "a replaced protected source never publishes prior preview or selection and needs fresh admission");
        fixture.Restore(a);

        check(session.SetAdmittedSource(wrong) && await session.LoadAsync() &&
            session.View.Phase == BrowserTabPanelPhase.Unavailable && session.View.Rows.Count == 0,
            "wrong protected purpose maps to unavailable without old views or metadata");
        check(session.SetAdmittedSource(empty) && await session.LoadAsync() &&
            session.View.Phase == BrowserTabPanelPhase.Empty && session.View.Rows.Count == 0 &&
            !await session.ReviewAsync([]),
            "empty authenticated capture is distinct from unavailable and cannot be reviewed as a choice");

        using var pause = new ReadPause();
        fixture.BeforeRead = pause.Wait;
        check(session.SetAdmittedSource(a), "an explicit source starts the next controlled browser review");
        Task<bool> inFlight = session.LoadAsync();
        try
        {
            await pause.Entered.Task.WaitAsync(TestLimit);
            check(session.SetAdmittedSource(b) && session.View.Phase == BrowserTabPanelPhase.Ready &&
                session.View.ReadInFlight && !session.View.CanLoad && !await session.LoadAsync(),
                "source change retires pending read immediately without starting a second worker");
        }
        finally { fixture.BeforeRead = null; pause.Release.Set(); }
        check(!await inFlight.WaitAsync(TestLimit) && !session.View.ReadInFlight && session.View.Rows.Count == 0 &&
            await session.LoadAsync() && session.View.Rows.Single().Tab == 2 && fixture.Requests.Last() == b &&
            session.TryGetExactLocation(session.View.Rows.Single(), out var current) && current == "https://other.test/Current",
            "the old source cannot publish after replacement; explicit next load reads only the new exact context");

        var retained = session.View.Rows[0];
        using var duringReview = new ReadPause();
        fixture.BeforeRead = duringReview.Wait;
        Task<bool> rechecking = session.ReviewAsync([retained]);
        try
        {
            await duringReview.Entered.Task.WaitAsync(TestLimit);
            check(session.View.Phase == BrowserTabPanelPhase.Reviewing &&
                !session.TryGetExactLocation(retained, out _) && session.SetAdmittedSource(null) &&
                session.View.Phase == BrowserTabPanelPhase.NoSource,
                "pending review clears preview values and loss of admitted context clears its session view");
        }
        finally { fixture.BeforeRead = null; duringReview.Release.Set(); }
        check(!await rechecking.WaitAsync(TestLimit) && session.View.Rows.Count == 0 && !session.View.ReadInFlight,
            "a reading selection cannot survive context departure");

        // Block a newer caller cancellation callback before the registered
        // relay, so the Core operation can finish with a still-live relay
        // token. The controller must check the original caller flag too.
        using var finalRead = new ReadPause();
        fixture.BeforeRead = finalRead.Wait;
        using var caller = new CancellationTokenSource();
        using var unblockCaller = new ManualResetEventSlim();
        var callerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        check(session.SetAdmittedSource(a), "context can be reopened only by an explicit admitted source");
        var interrupted = session.LoadAsync(caller.Token);
        await finalRead.Entered.Task.WaitAsync(TestLimit);
        using var blocker = caller.Token.UnsafeRegister(_ =>
        {
            callerEntered.TrySetResult();
            if (!unblockCaller.Wait(TestLimit)) throw new TimeoutException("fixture caller callback stayed blocked");
        }, null);
        var cancel = Task.Run(() => caller.Cancel());
        try
        {
            await callerEntered.Task.WaitAsync(TestLimit);
            fixture.BeforeRead = null;
            finalRead.Release.Set();
            check(!await interrupted.WaitAsync(TestLimit) && session.View.Phase == BrowserTabPanelPhase.Ready &&
                session.View.Rows.Count == 0 && !session.View.ReadInFlight,
                "caller cancellation cannot publish behind a delayed callback even if the real exact review completed");
        }
        finally { finalRead.Release.Set(); unblockCaller.Set(); }
        await cancel.WaitAsync(TestLimit);

        using var closing = new ReadPause();
        fixture.BeforeRead = closing.Wait;
        var onClose = session.LoadAsync();
        try
        {
            await closing.Entered.Task.WaitAsync(TestLimit);
            session.Dispose();
            check(session.View.Phase == BrowserTabPanelPhase.Closed && !session.SetAdmittedSource(b) &&
                !session.TryGetExactLocation(retained, out _) && !await session.LoadAsync(),
                "closing retires the view and handles immediately and does not wait for the protected call");
        }
        finally { fixture.BeforeRead = null; closing.Release.Set(); }
        check(!await onClose.WaitAsync(TestLimit) && session.View.Phase == BrowserTabPanelPhase.Closed &&
            !session.View.ReadInFlight, "disposed view cannot republish or retain pending read results");

        if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows())
        {
            using var disk = new ScratchCopies();
            using var publisher = fixture.OpenScratchPublisher(disk.DirectoryPath);
            var saved = publisher.Publish(
                """[{"Window":2,"Tab":5,"Pinned":false,"Url":"https://publisher.test/Synthetic"}]"""u8,
                new DateTimeOffset(2026, 12, 18, 8, 0, 0, TimeSpan.Zero));
            check(saved.Status == BrowserCapturePublicationStatus.Published && saved.Receipt is not null,
                "an exact, protected, app-owned synthetic producer supplies a process-local receipt");
            var owned = saved.Receipt!;
            using var panel = new BrowserTabReviewSession(publisher.OpenReview(owned)!);
            check(panel.SetAdmittedSource(owned.Source) && await panel.LoadAsync() &&
                await panel.ReviewAsync([panel.View.Rows.Single()]) && panel.View.Phase == BrowserTabPanelPhase.Reviewed &&
                panel.TryGetExactLocation(panel.View.Rows.Single(), out var take) && take == "https://publisher.test/Synthetic",
                "owned publisher receipt reaches the existing selection-generation review via exact protected readback");
        }
    }

    private sealed class ReadPause : IDisposable
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal ManualResetEventSlim Release { get; } = new();
        internal void Wait()
        {
            Entered.TrySetResult();
            if (!Release.Wait(TestLimit)) throw new TimeoutException("fixture read stayed blocked");
        }
        public void Dispose() => Release.Dispose();
    }

    // Independently admitted encrypted fixture bytes only. No browser/file
    // discovery, protected profile, network, real DPAPI, app or restore.
    private sealed class Fixture : IDisposable
    {
        private readonly AesGcm crypto;
        private readonly ConcurrentDictionary<BrowserTabSource, byte[]> original = new(), current = new();
        internal ConcurrentQueue<BrowserTabSource> Requests { get; } = new();
        internal Action? BeforeRead { get; set; }
        internal BrowserTabReviewReader Reader { get; }

        internal Fixture()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            try { crypto = new AesGcm(key, 16); }
            finally { CryptographicOperations.ZeroMemory(key); }
            Reader = BrowserTabReviewReader.ForContracts(Read, Open);
        }

        internal BrowserTabSource Create((int Window, int Tab, bool Pinned, string Url)[] tabs,
            string purpose = "SessionRecovery.Preview.BrowserTabs.v1")
        {
            Guid capture = Guid.NewGuid(), scope = Guid.NewGuid();
            DateTimeOffset at = new(2026, 12, 18, 7, 0, 0, TimeSpan.Zero);
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Scope = purpose, CaptureId = capture, SourceScopeId = scope, CapturedAt = at.ToString("O"),
                Tabs = tabs.Select(x => new { x.Window, x.Tab, x.Pinned, x.Url }).ToArray()
            });
            byte[] frame;
            try { frame = SealFixture(plain); }
            finally { CryptographicOperations.ZeroMemory(plain); }
            BrowserTabSource source = new(capture, scope, at, Convert.ToHexStringLower(SHA256.HashData(frame)));
            current[source] = original[source] = frame;
            return source;
        }

        internal BrowserCapturePublisher OpenScratchPublisher(string directory) =>
            BrowserCapturePublisher.ForContracts(directory, SealFixture, Open);

        private byte[] SealFixture(byte[] plain)
        {
            var frame = new byte[24 + 28 + plain.Length + 32];
            "SRSE\r\n\u001a\n"u8.CopyTo(frame);
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(8), 2);
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(10), 24);
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(12), 1);
            BinaryPrimitives.WriteUInt64LittleEndian(frame.AsSpan(16), (ulong)plain.Length + 28);
            RandomNumberGenerator.Fill(frame.AsSpan(24, 12));
            crypto.Encrypt(frame.AsSpan(24, 12), plain, frame.AsSpan(52, plain.Length), frame.AsSpan(36, 16));
            SHA256.HashData(frame.AsSpan(0, frame.Length - 32), frame.AsSpan(frame.Length - 32));
            return frame;
        }

        internal void Replace(BrowserTabSource a, BrowserTabSource b) => current[a] = original[b];
        internal void Restore(BrowserTabSource source) => current[source] = original[source];
        private ReadOnlyMemory<byte>? Read(BrowserTabSource source, CancellationToken token)
        {
            Requests.Enqueue(source);
            BeforeRead?.Invoke();
            return current.TryGetValue(source, out var result) ? new ReadOnlyMemory<byte>(result) : null;
        }

        private byte[] Open(ReadOnlyMemory<byte> frame)
        {
            var body = frame.Span[24..^32];
            var clear = new byte[body.Length - 28];
            try { crypto.Decrypt(body[..12], body[28..], body.Slice(12,16), clear); return clear; }
            catch { CryptographicOperations.ZeroMemory(clear); throw; }
        }

        public void Dispose() => crypto.Dispose();
    }
}
