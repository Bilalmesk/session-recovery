using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SessionRecovery.Core;

// The only OS executor in this slice is the test harness, never the product.
// It can launch only this exact harness executable and only as a labelled,
// newly owned fixture. No shell, URL, document, external exe or user profile.
internal static class WindowsRestoreLab
{
    private const string MainVerb = "--windows-restore-lab";
    private const string WorkerVerb = "--windows-restore-worker";
    private const string WindowVerb = "--windows-restore-fixture-window";
    private const string RootEnv = "SR_SYNTHETIC_RESTORE_ROOT";
    private const string TokenEnv = "SR_SYNTHETIC_RESTORE_TOKEN";
    private const string CaptureName = "fixture-capture.srse";
    private const string UndoName = "fixture-undo.srse";
    private static readonly ReceiptSelection AppFixture = new(0, RestoreReceiptScope.App);
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(16);
    private enum Interruption { BeforeClaim, AfterClaim, AfterStart, AfterRequest, Complete }
    private sealed record LabAuth(Guid Attempt, string CaptureSha, string UndoSha, string ReviewId);
    private sealed record CaptureData(Guid Scope, string Kind, DateTimeOffset CapturedAt, Bounds Placement);
    private sealed record Indicator(int Pid, long StartedUtcTicks);
    private readonly record struct Bounds(int X, int Y, int Width, int Height);
    private sealed record Scope(string Root, Guid Token, string Host);

    internal static bool Handles(string[] args) => args.FirstOrDefault() is MainVerb or WorkerVerb or WindowVerb;

    internal static bool IsHostedBoundary => OperatingSystem.IsWindows() && Environment.UserInteractive &&
        RuntimeInformation.OSArchitecture == Architecture.X64 &&
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted" &&
        Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") == "Bilalmesk/session-recovery" &&
        Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME") == "pull_request" &&
        Environment.GetEnvironmentVariable("GITHUB_REF") == "refs/pull/11/merge" &&
        Environment.GetEnvironmentVariable("GITHUB_RUN_ATTEMPT") == "1" &&
        Environment.GetEnvironmentVariable("GITHUB_HEAD_REF") == "bilalmesk/native-preview-ci";

    internal const string Refusal = "The real capture and restore fixture requires the approved disposable hosted Windows runner.";

    internal static void VerifyFixtureCodec(Action<bool, string> check)
    {
        var scope = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");
        var original = new Bounds(72, 80, 430, 232);
        var capture = new CaptureData(scope, "capture", DateTimeOffset.UnixEpoch, original);
        var undo = capture with { Kind = "pre-restore-undo" };
        var marker = new Indicator(1111, 2222);
        check(JsonSerializer.Deserialize<CaptureData>(JsonSerializer.SerializeToUtf8Bytes(capture)) == capture &&
            JsonSerializer.Deserialize<CaptureData>(JsonSerializer.SerializeToUtf8Bytes(undo)) == undo &&
            JsonSerializer.Deserialize<Indicator>(JsonSerializer.SerializeToUtf8Bytes(marker)) == marker,
            "native fixture capture, Undo and owned identity wire values round-trip without an executable path");
    }

    internal static async Task RunAsync(string[] args)
    {
        // Defense in depth, independently of the PowerShell workflow guard.
        if (!IsHostedBoundary) throw new InvalidOperationException(Refusal);
        string host = Path.Combine(AppContext.BaseDirectory, "SessionRecovery.Contracts.exe");
        if (!string.Equals(Environment.ProcessPath, host, StringComparison.OrdinalIgnoreCase) || !File.Exists(host))
            throw new InvalidOperationException("The fixture must run as its exact native test apphost, not an arbitrary launcher.");
        if (args is [MainVerb])
        {
            var root = Directory.CreateTempSubdirectory("sr-native-restore-lab-");
            var scope = new Scope(root.FullName, Guid.NewGuid(), host);
            WriteNew(Path.Combine(scope.Root, "only-fixtures.marker"), Encoding.ASCII.GetBytes(scope.Token.ToString("N")));
            await ControllerAsync(scope);
            root.Delete(recursive: true);
        }
        else
        {
            var scope = VerifyChildScope(host);
            if (args is [WorkerVerb, var mode] && IsMode(mode, out var stop))
                await WorkerAsync(scope, stop);
            else if (args is [WindowVerb, "initial"])
                WindowFixture(scope, null);
            else if (args is [WindowVerb, var fileMode] && IsMode(fileMode, out var windowStop))
                WindowFixture(scope, windowStop);
            else throw new ArgumentException("Unexpected fixture mode.");
        }
    }

    private static bool IsMode(string value, out Interruption mode) =>
        Enum.TryParse(value, out mode) && Enum.IsDefined(mode) && mode.ToString() == value;

    private static Scope VerifyChildScope(string host)
    {
        var raw = Environment.GetEnvironmentVariable(RootEnv);
        if (raw is null || !Guid.TryParseExact(Environment.GetEnvironmentVariable(TokenEnv), "N", out var token) ||
            token == Guid.Empty || !string.Equals(Path.GetFullPath(raw), raw, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetDirectoryName(raw), Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),
                StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(raw).StartsWith("sr-native-restore-lab-", StringComparison.Ordinal) ||
            File.GetAttributes(raw).HasFlag(FileAttributes.ReparsePoint) ||
            ReadText(Path.Combine(raw, "only-fixtures.marker")) != token.ToString("N"))
            throw new InvalidOperationException("Fixture control scope not verified.");
        return new Scope(raw, token, host);
    }

    private static async Task ControllerAsync(Scope scope)
    {
        using var baseline = Start(scope, WindowVerb, "initial");
        try
        {
            await WaitForWindowAsync(baseline, Caption(scope, null));
            Bounds original = CaptureWindow(baseline, Caption(scope, null));
            SealObservation(scope, CaptureName, "capture", original);

            // A separate live, pre-restore measurement. A prior source capture
            // is not itself the undo snapshot, even when bounds happen to match.
            Bounds preRestore = CaptureWindow(baseline, Caption(scope, null));
            SealObservation(scope, UndoName, "pre-restore-undo", preRestore);
            string sourceHash = Digest(Path.Combine(scope.Root, CaptureName));
            string undoHash = Digest(Path.Combine(scope.Root, UndoName));
            if (sourceHash == undoHash || ReadCapture(scope, CaptureName, sourceHash, "capture") != original ||
                ReadCapture(scope, UndoName, undoHash, "pre-restore-undo") != preRestore)
                throw new InvalidOperationException("Native owned-window capture or encrypted Undo checkpoint failed.");

            foreach (var mode in Enum.GetValues<Interruption>())
            {
                string folder = CaseFolder(scope, mode);
                Directory.CreateDirectory(folder);
                var plan = new RestoreReceiptPlan(Guid.NewGuid(), sourceHash, undoHash, [AppFixture]);
                WriteNew(Path.Combine(folder, "approval.json"), JsonSerializer.SerializeToUtf8Bytes(
                    new LabAuth(plan.Attempt, sourceHash, undoHash, plan.ReviewId)));
                using var worker = Start(scope, WorkerVerb, mode.ToString());
                try
                {
                    string expected = mode == Interruption.Complete ? "VERIFIED" : "INTERRUPT";
                    if (await worker.StandardOutput.ReadLineAsync().WaitAsync(Bound) != expected)
                        throw new InvalidOperationException("The owned restore worker missed its bound checkpoint.");
                    if (mode != Interruption.Complete) StopWorker(worker);
                    else if (!worker.WaitForExit(3000) || worker.ExitCode != 0)
                        throw new InvalidOperationException("Verified fixture worker did not exit cleanly.");

                    // Read persisted evidence anew, not from the dead worker or a
                    // surviving in-memory flag. Unacknowledged external effects
                    // are UNKNOWN even when the lab can inspect its own counter.
                    var receipt = Observe(scope, mode, plan, sourceHash, undoHash);
                    var outcome = mode switch
                    {
                        Interruption.BeforeClaim => RestoreReceiptOutcome.NotStarted,
                        Interruption.AfterClaim or Interruption.AfterStart => RestoreReceiptOutcome.Unknown,
                        Interruption.AfterRequest => RestoreReceiptOutcome.LaunchRequested,
                        _ => RestoreReceiptOutcome.Verified
                    };
                    bool launched = mode is Interruption.AfterStart or Interruption.AfterRequest or Interruption.Complete;
                    if (!receipt.Valid || receipt.Items.Single().Outcome != outcome ||
                        receipt.MayReviewUndo != (mode == Interruption.Complete) ||
                        receipt.FreshReviewOnly.Count != (mode == Interruption.BeforeClaim ? 1 : 0) ||
                        CountStarts(folder) != (launched ? 1 : 0))
                        throw new InvalidOperationException("Unexpected interrupted restore receipt, Undo or counted starts.");

                    if (launched)
                    {
                        using var visible = VerifiedChild(scope, mode);
                        AssertBounds(original, CaptureWindow(visible, Caption(scope, mode)));
                    }

                    // A deliberate duplicate admission attempt must never cause
                    // another launch, including the case interrupted before claim.
                    using var duplicate = Start(scope, WorkerVerb, mode.ToString());
                    try
                    {
                        if (await duplicate.StandardOutput.ReadLineAsync().WaitAsync(Bound) != "ALREADY-CONSUMED" ||
                            !duplicate.WaitForExit(4000) || duplicate.ExitCode != 0 ||
                            CountStarts(folder) != (launched ? 1 : 0))
                            throw new InvalidOperationException("A previously admitted approval was not rejected.");
                    }
                    finally { if (!duplicate.HasExited) StopWorker(duplicate); }
                    Console.WriteLine($"PASS native counted restore fixture {mode}: {outcome}, at most one owned launch.");
                }
                finally
                {
                    if (!worker.HasExited) StopWorker(worker);
                    if (File.Exists(Path.Combine(folder, "window.json")))
                    {
                        using var fixture = VerifiedChild(scope, mode);
                        CloseFixture(fixture);
                    }
                }
            }

            AssertBounds(preRestore, CaptureWindow(baseline, Caption(scope, null)));
            if (Digest(Path.Combine(scope.Root, CaptureName)) != sourceHash ||
                Digest(Path.Combine(scope.Root, UndoName)) != undoHash)
                throw new InvalidOperationException("Fixture restore rewrote its source or pre-restore Undo.");
            Console.WriteLine("PASS Win32 owned-window capture, same-fixture restore, interruption receipt and reviewable Undo checkpoint; no actual Undo was run.");
        }
        finally { CloseFixture(baseline); }
    }

    private static async Task WorkerAsync(Scope scope, Interruption mode)
    {
        string folder = CaseFolder(scope, mode);
        var auth = JsonSerializer.Deserialize<LabAuth>(ReadBounded(Path.Combine(folder, "approval.json")))
            ?? throw new InvalidOperationException("Fixture approval unavailable.");
        var plan = new RestoreReceiptPlan(auth.Attempt, auth.CaptureSha, auth.UndoSha, [AppFixture]);
        var source = Path.Combine(scope.Root, CaptureName);
        var checkpoint = Path.Combine(scope.Root, UndoName);
        if (!plan.IsBoundTo(auth.ReviewId, Digest(source), Digest(checkpoint)))
            throw new InvalidOperationException("Fixture review or protected Undo no longer matches.");
        var expected = ReadCapture(scope, CaptureName, auth.CaptureSha, "capture");
        _ = ReadCapture(scope, UndoName, auth.UndoSha, "pre-restore-undo");

        var admission = Path.Combine(folder, "approval.consumed");
        try { WriteNew(admission, Encoding.ASCII.GetBytes(auth.ReviewId)); }
        catch (IOException) when (File.Exists(admission))
        {
            Console.WriteLine("ALREADY-CONSUMED");
            return;
        }
        if (mode == Interruption.BeforeClaim) Interrupt();
        Step(folder, auth.ReviewId, RestoreReceiptPhase.Claimed);
        if (mode == Interruption.AfterClaim) Interrupt();

        using var effect = Start(scope, WindowVerb, mode.ToString());
        if (mode == Interruption.AfterStart)
        {
            await WaitForPublishedFixtureAsync(scope, mode, effect);
            Interrupt();
        }
        Step(folder, auth.ReviewId, RestoreReceiptPhase.LaunchAcknowledged);
        if (mode == Interruption.AfterRequest)
        {
            await WaitForPublishedFixtureAsync(scope, mode, effect);
            Interrupt();
        }
        await WaitForPublishedFixtureAsync(scope, mode, effect);
        AssertBounds(expected, CaptureWindow(effect, Caption(scope, mode)));
        Step(folder, auth.ReviewId, RestoreReceiptPhase.EffectVerified);
        Console.WriteLine("VERIFIED");

        static void Interrupt()
        {
            Console.WriteLine("INTERRUPT");
            Console.Out.Flush();
            Thread.Sleep(TimeSpan.FromSeconds(45));
            throw new TimeoutException("The disposable controller did not stop its exact worker.");
        }
    }

    private static ReceiptReconciliation Observe(Scope scope, Interruption mode, RestoreReceiptPlan plan, string capture, string undo)
    {
        string folder = CaseFolder(scope, mode);
        var evidence = new List<ReceiptEvidence>();
        foreach (var phase in Enum.GetValues<RestoreReceiptPhase>())
        {
            string item = JournalEntry(folder, phase);
            if (!File.Exists(item)) continue;
            var known = ReadText(item) == Stamp(plan.ReviewId, phase);
            evidence.Add(new(known ? plan.Attempt : Guid.Empty, AppFixture, phase));
        }
        return plan.Reconcile(evidence, capture, undo);
    }

    private static void Step(string folder, string reviewId, RestoreReceiptPhase phase) =>
        WriteNew(JournalEntry(folder, phase), Encoding.ASCII.GetBytes(Stamp(reviewId, phase)));
    private static string JournalEntry(string folder, RestoreReceiptPhase phase) => Path.Combine(folder, $"receipt-{phase}");
    private static string Stamp(string reviewId, RestoreReceiptPhase phase) => $"{reviewId}:{phase}";
    private static string CaseFolder(Scope scope, Interruption mode) => Path.Combine(scope.Root, mode.ToString());
    private static string Caption(Scope scope, Interruption? mode) =>
        $"Session Recovery fictional window {scope.Token:N} {mode?.ToString() ?? "initial"}";

    private static void WriteNew(string path, byte[] content)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        stream.Write(content);
        stream.Flush(flushToDisk: true);
    }

    private static byte[] ReadBounded(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Refused redirected synthetic fixture input.");
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is < 1 or > 65536) throw new IOException("Fixture input outside independent lab size limit.");
        byte[] data = new byte[(int)file.Length];
        file.ReadExactly(data);
        return data;
    }

    private static string ReadText(string path) => Encoding.ASCII.GetString(ReadBounded(path));
    private static string Digest(string path) => Convert.ToHexStringLower(SHA256.HashData(ReadBounded(path)));
    private static int CountStarts(string folder)
    {
        string path = Path.Combine(folder, "counted-starts");
        if (!File.Exists(path)) return 0;
        byte[] values = ReadBounded(path);
        if (values.Any(x => x != (byte)'1')) throw new IOException("Invalid lab counter.");
        return values.Length;
    }

    private static void SealObservation(Scope scope, string name, string kind, Bounds placement)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new CaptureData(scope.Token, kind, DateTimeOffset.UtcNow, placement));
        try { WriteNew(Path.Combine(scope.Root, name), SnapshotEnvelopeV2.Seal(json)); }
        finally { CryptographicOperations.ZeroMemory(json); }
    }

    private static Bounds ReadCapture(Scope scope, string name, string expected, string kind)
    {
        byte[] frame = ReadBounded(Path.Combine(scope.Root, name));
        if (Convert.ToHexStringLower(SHA256.HashData(frame)) != expected ||
            SnapshotEnvelopeV2.Open(frame, out var clear) != EnvelopeStatus.Opened || clear is null)
            throw new InvalidOperationException("Could not validate the lab capture.");
        try
        {
            var input = JsonSerializer.Deserialize<CaptureData>(clear);
            if (input?.Scope != scope.Token || input.Kind != kind ||
                input.Placement is not { X: >= 0 and <= 350, Y: >= 0 and <= 300, Width: >= 390 and <= 600, Height: >= 170 and <= 350 })
                throw new InvalidOperationException("The isolated fixture window is outside its known display range.");
            return input.Placement;
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    private static Process Start(Scope scope, string verb, string mode)
    {
        var start = new ProcessStartInfo(scope.Host)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = scope.Root,
            RedirectStandardOutput = verb == WorkerVerb
        };
        start.ArgumentList.Add(verb);
        start.ArgumentList.Add(mode);
        start.Environment[RootEnv] = scope.Root;
        start.Environment[TokenEnv] = scope.Token.ToString("N");
        return Process.Start(start) ?? throw new InvalidOperationException("The owned lab child did not start.");
    }

    private static void WindowFixture(Scope scope, Interruption? mode)
    {
        Bounds b = new(72, 80, 430, 232);
        if (mode is { } phase)
        {
            string folder = CaseFolder(scope, phase);
            var auth = JsonSerializer.Deserialize<LabAuth>(ReadBounded(Path.Combine(folder, "approval.json")))
                ?? throw new InvalidOperationException("Missing lab window approval.");
            var plan = new RestoreReceiptPlan(auth.Attempt, auth.CaptureSha, auth.UndoSha, [AppFixture]);
            if (ReadText(Path.Combine(folder, "approval.consumed")) != auth.ReviewId ||
                ReadText(JournalEntry(folder, RestoreReceiptPhase.Claimed)) != Stamp(auth.ReviewId, RestoreReceiptPhase.Claimed) ||
                !plan.IsBoundTo(auth.ReviewId, Digest(Path.Combine(scope.Root, CaptureName)), Digest(Path.Combine(scope.Root, UndoName))))
                throw new InvalidOperationException("The owned fixture had no exact durable claim.");
            b = ReadCapture(scope, CaptureName, auth.CaptureSha, "capture");
            using var count = new FileStream(Path.Combine(folder, "counted-starts"), FileMode.Append, FileAccess.Write, FileShare.Read);
            count.WriteByte((byte)'1');
            count.Flush(flushToDisk: true);
            WriteNew(Path.Combine(folder, "unique-fixture-window"), "single-owned-window"u8.ToArray());
        }

        // Built-in class, fixed safe title and signed integer geometry; no
        // shell hook, screenshot, executable from the capture, or global enumeration.
        nint handle = CreateWindowEx(0, "STATIC", Caption(scope, mode), 0x10CF0000,
            b.X, b.Y, b.Width, b.Height, 0, 0, 0, 0);
        if (handle == 0) throw new InvalidOperationException("Could not create the isolated Win32 fixture.");
        ShowWindow(handle, 4);
        if (mode is { } opened)
        {
            using var self = Process.GetCurrentProcess();
            string folder = CaseFolder(scope, opened);
            string staged = Path.Combine(folder, "window.pending");
            WriteNew(staged, JsonSerializer.SerializeToUtf8Bytes(
                new Indicator(self.Id, self.StartTime.ToUniversalTime().Ticks)));
            File.Move(staged, Path.Combine(folder, "window.json"), overwrite: false);
        }
        var start = Stopwatch.GetTimestamp();
        while (IsWindow(handle) && Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(75))
        {
            while (PeekMessage(out var input, 0, 0, 0, 1))
            {
                TranslateMessage(ref input);
                DispatchMessage(ref input);
            }
            Thread.Sleep(15);
        }
        if (IsWindow(handle)) DestroyWindow(handle);
    }

    private static Process VerifiedChild(Scope scope, Interruption mode)
    {
        var id = JsonSerializer.Deserialize<Indicator>(ReadBounded(Path.Combine(CaseFolder(scope, mode), "window.json")))
            ?? throw new InvalidOperationException("Owned fixture window marker missing.");
        var child = Process.GetProcessById(id.Pid);
        try
        {
            if (child.StartTime.ToUniversalTime().Ticks != id.StartedUtcTicks ||
                !string.Equals(child.MainModule?.FileName, scope.Host, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Refusing unknown child for fixture verification and cleanup.");
            _ = CaptureWindow(child, Caption(scope, mode));
            return child;
        }
        catch { child.Dispose(); throw; }
    }

    private static async Task WaitForPublishedFixtureAsync(Scope scope, Interruption mode, Process child)
    {
        await WaitForWindowAsync(child, Caption(scope, mode));
        long start = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(start) < Bound && !child.HasExited)
        {
            if (File.Exists(Path.Combine(CaseFolder(scope, mode), "window.json")))
            {
                using var same = VerifiedChild(scope, mode);
                if (same.Id != child.Id) throw new InvalidOperationException("The reported fixture is not the exact child.");
                return;
            }
            await Task.Delay(30);
        }
        throw new TimeoutException("The owned fixture did not publish its marker.");
    }

    private static async Task WaitForWindowAsync(Process process, string caption)
    {
        long start = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(start) < Bound)
        {
            if (process.HasExited) throw new InvalidOperationException("The owned test fixture exited before it displayed a window.");
            process.Refresh();
            if (IsOwnedVisible(process, caption)) return;
            await Task.Delay(40);
        }
        throw new TimeoutException("The exact owned fixture window was not visible.");
    }

    private static bool IsOwnedVisible(Process process, string caption)
    {
        nint window = process.MainWindowHandle;
        return window != 0 && IsWindowVisible(window) && process.MainWindowTitle == caption &&
            GetWindowThreadProcessId(window, out uint pid) != 0 && pid == process.Id;
    }

    private static Bounds CaptureWindow(Process process, string caption)
    {
        process.Refresh();
        if (!IsOwnedVisible(process, caption) || !GetWindowRect(process.MainWindowHandle, out var rect))
            throw new InvalidOperationException("Refused capture of a non-fixture or unverified HWND.");
        return new Bounds(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    private static void AssertBounds(Bounds expected, Bounds found)
    {
        if (Math.Abs(expected.X - found.X) > 4 || Math.Abs(expected.Y - found.Y) > 4 ||
            Math.Abs(expected.Width - found.Width) > 4 || Math.Abs(expected.Height - found.Height) > 4)
            throw new InvalidOperationException("Isolated fixture placement changed unexpectedly.");
    }

    // Process instances come only from our Start(), or the helper above which
    // verifies exact executable, current start stamp and private window token.
    private static void CloseFixture(Process fixture)
    {
        if (!fixture.HasExited && (!fixture.CloseMainWindow() || !fixture.WaitForExit(5000)))
            throw new InvalidOperationException("The owned fixture did not close. It will time out; no process tree was stopped.");
    }

    private static void StopWorker(Process exactWorker)
    {
        if (exactWorker.HasExited) return;
        exactWorker.Kill(entireProcessTree: false);
        if (!exactWorker.WaitForExit(5000)) throw new TimeoutException("The owned fixture worker did not stop.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public nint Hwnd; public uint Msg; public nuint WParam; public nint LParam; public uint Time; public int X, Y; public uint Private; }
    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(uint ext, string cls, string caption, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(out Message message, nint window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] private static extern nint DispatchMessage(ref Message message);
}
