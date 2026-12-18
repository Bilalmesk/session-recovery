using System.Globalization;
using SessionRecovery.Core;

namespace SessionRecovery.Presentation;

public enum SnapshotComparisonPhase
{
    ChooseCurrent, ChooseReference, NoOlderSnapshot, Ready, Comparing, Results, SourceChanged, Unavailable, Closed
}

/// <summary>A dated choice issued by one catalog session; no file or captured identity is displayable.</summary>
public sealed class SnapshotComparisonChoice
{
    internal SnapshotSummary Snapshot { get; }
    internal DateTimeOffset CaptureInstantUtc { get; }
    public string Label { get; }

    internal SnapshotComparisonChoice(SnapshotSummary snapshot, DateTimeOffset captureInstantUtc, string label) =>
        (Snapshot, CaptureInstantUtc, Label) = (snapshot, captureInstantUtc, label);
    public override string ToString() => Label;
}

public sealed record SnapshotComparisonRow(string Category, string Added, string Removed, bool Available, string AccessibleName);

public sealed record SnapshotComparisonView(SnapshotComparisonPhase Phase, string Message, string AddedHeading,
    string RemovedHeading, IReadOnlyList<SnapshotComparisonRow> Rows)
{
    public bool CanCompare => Phase is SnapshotComparisonPhase.Ready or SnapshotComparisonPhase.Results
        or SnapshotComparisonPhase.Unavailable;
}

/// <summary>One transient comparison panel for an existing trusted legacy catalog, not a catalog loader.</summary>
public sealed class SnapshotComparisonSession : IDisposable
{
    private readonly object gate = new();
    private readonly CultureInfo culture;
    private readonly Func<SnapshotSummary, CancellationToken, Task<RestorePreview>> read;
    private SnapshotComparisonChoice? current, reference;
    private SnapshotComparisonView view;
    private Attempt? active;
    private bool closed;

    public SnapshotComparisonSession(SnapshotCatalog catalog, string directory, Guid installation,
        CultureInfo culture, DateTimeOffset? now = null)
        : this(catalog, culture, CreateReader(directory, installation, now)) { }

    internal SnapshotComparisonSession(SnapshotCatalog catalog, CultureInfo culture,
        Func<SnapshotSummary, CancellationToken, Task<RestorePreview>> read)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(culture);
        this.culture = CultureInfo.ReadOnly((CultureInfo)culture.Clone());
        this.read = read ?? throw new ArgumentNullException(nameof(read));
        var rows = catalog.GetComparisonCandidates(out bool truncated);
        ChoicesTruncated = truncated;
        var choices = new List<SnapshotComparisonChoice>(rows.Count);
        foreach (var row in rows)
        {
            if (!row.TryGetComparableCaptureInstant(out var captured)) continue;
            string ordinal = (choices.Count + 1).ToString(this.culture);
            string timestamp = captured.ToString("dd MMM yyyy · HH:mm:ss", this.culture);
            choices.Add(new(row, captured, L($"Snapshot {ordinal} · {timestamp} UTC",
                $"لقطة {ordinal} · {timestamp} UTC")));
        }
        Choices = choices.AsReadOnly();
        view = Describe(SnapshotComparisonPhase.ChooseCurrent);
    }

    public IReadOnlyList<SnapshotComparisonChoice> Choices { get; }
    public bool ChoicesTruncated { get; }
    public SnapshotComparisonChoice? Current { get { lock (gate) return current; } }
    public SnapshotComparisonChoice? Reference { get { lock (gate) return reference; } }
    public SnapshotComparisonView View { get { lock (gate) return view; } }

    public IReadOnlyList<SnapshotComparisonChoice> ReferenceChoices
    {
        get
        {
            lock (gate)
                return !closed && current is { } chosen
                    ? Array.AsReadOnly(Choices.Where(row => IsOlder(row, chosen)).ToArray()) : [];
        }
    }

    public bool SelectCurrent(SnapshotComparisonChoice? choice)
    {
        bool accepted;
        lock (gate)
        {
            if (closed) return false;
            accepted = choice is null || Choices.Contains(choice);
            if (accepted && ReferenceEquals(choice, current)) return true;
            current = accepted ? choice : null;
            reference = null;
            InvalidateLocked();
        }
        return accepted;
    }

    public bool SelectReference(SnapshotComparisonChoice? choice)
    {
        bool accepted;
        lock (gate)
        {
            if (closed) return false;
            accepted = choice is null || (current is { } chosen && Choices.Contains(choice) && IsOlder(choice, chosen));
            if (accepted && ReferenceEquals(choice, reference)) return true;
            reference = accepted ? choice : null;
            InvalidateLocked();
        }
        return accepted;
    }

    /// <summary>Returns true if this exact attempt published a current view, including an unavailable view.</summary>
    public async Task<bool> CompareAsync(CancellationToken token = default)
    {
        Attempt request;
        SnapshotComparisonChoice older, newer;
        lock (gate)
        {
            if (closed || active is not null || !view.CanCompare || token.IsCancellationRequested ||
                current is not { } selected || reference is not { } earlier) return false;
            (older, newer) = (earlier, selected);
            active = request = new Attempt(token);
            view = Describe(SnapshotComparisonPhase.Comparing);
        }

        try
        {
            if (BeginRead(request, older.Snapshot) is not { } firstRead) return false;
            var first = await firstRead.ConfigureAwait(false);
            if (first.Status != PreviewStatus.Available)
                return Publish(request, Describe(SourcePhase(first.Status)));
            if (BeginRead(request, newer.Snapshot) is not { } secondRead) return false;
            var second = await secondRead.ConfigureAwait(false);
            if (request.IsCancellationRequested) return false;
            if (second.Status != PreviewStatus.Available)
                return Publish(request, Describe(SourcePhase(second.Status)));
            var output = SnapshotComparison.Compare(first, second, request.Token);
            return Publish(request, DescribeResult(output));
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { return false; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Publish(request, Describe(SnapshotComparisonPhase.Unavailable));
        }
        finally
        {
            lock (gate)
            {
                if (ReferenceEquals(active, request))
                {
                    active = null;
                    if (view.Phase == SnapshotComparisonPhase.Comparing)
                        view = Describe(SelectionPhaseLocked());
                }
            }
            if (request.IsCancellationRequested) request.Cancel();
            request.Retire();
        }
    }

    /// <summary>Leave the panel, or discard its catalog/selection context; no result survives.</summary>
    public void Reset() => Clear(close: false);
    public void Dispose() => Clear(close: true);

    private void Clear(bool close)
    {
        lock (gate)
        {
            if (closed) return;
            closed = close;
            current = reference = null;
            InvalidateLocked();
        }
    }

    private void InvalidateLocked()
    {
        var prior = active;
        active = null;
        // CancelAsync marks the token before returning but schedules any reader
        // callbacks. The old request cannot start another read after this gate.
        prior?.Cancel();
        view = Describe(SelectionPhaseLocked());
    }

    private SnapshotComparisonPhase SelectionPhaseLocked() => closed ? SnapshotComparisonPhase.Closed
        : current is null ? SnapshotComparisonPhase.ChooseCurrent
        : reference is null ? Choices.Any(row => IsOlder(row, current))
            ? SnapshotComparisonPhase.ChooseReference : SnapshotComparisonPhase.NoOlderSnapshot
        : SnapshotComparisonPhase.Ready;

    private Task<RestorePreview>? BeginRead(Attempt request, SnapshotSummary snapshot)
    {
        lock (gate)
        {
            if (!ReferenceEquals(active, request) || request.IsCancellationRequested) return null;
            // The reader starts an async exact read and returns immediately.
            // Check ownership at the call itself, not at a detached preflight.
            return read(snapshot, request.Token);
        }
    }

    private bool Publish(Attempt request, SnapshotComparisonView next)
    {
        lock (gate)
        {
            if (!ReferenceEquals(active, request) || request.IsCancellationRequested) return false;
            view = next;
            return true;
        }
    }

    // Cancellation and retirement can arrive on different threads. Own the
    // linked source until async callbacks settle; never dispose it during Cancel.
    private sealed class Attempt
    {
        private readonly object ownership = new();
        private readonly CancellationTokenSource source = new();
        private readonly CancellationToken caller;
        private readonly CancellationTokenRegistration callerRegistration;
        private bool retired;
        private Task? cancellation;
        internal CancellationToken Token { get; }
        // The caller flag changes before its callbacks run. A different caller
        // callback can delay our relay without delaying the cancellation itself.
        internal bool IsCancellationRequested => caller.IsCancellationRequested || Token.IsCancellationRequested;

        internal Attempt(CancellationToken token)
        {
            caller = token;
            Token = source.Token;
            callerRegistration = token.UnsafeRegister(static attempt => ((Attempt)attempt!).Cancel(), this);
        }

        internal void Cancel()
        {
            lock (ownership)
                if (!retired) cancellation ??= source.CancelAsync();
        }

        internal void Retire()
        {
            Task? pending;
            lock (ownership)
            {
                retired = true;
                pending = cancellation;
            }
            _ = callerRegistration.Unregister();
            if (pending is null) source.Dispose();
            else _ = DisposeAfterCancellationAsync(pending);
        }

        private async Task DisposeAfterCancellationAsync(Task pending)
        {
            try { await pending.ConfigureAwait(false); }
            catch (Exception) { /* A failed callback cannot restore an invalidated request. */ }
            finally { source.Dispose(); }
        }
    }

    private SnapshotComparisonView DescribeResult(CapturedSnapshotChanges result)
    {
        SnapshotComparisonRow Row(string category, CapturedItemChanges? change)
        {
            string missing = L("Unavailable", "غير متاح");
            string added = change?.Added.ToString(culture) ?? missing;
            string removed = change?.Removed.ToString(culture) ?? missing;
            return new(category, added, removed, change is not null, change is null
                ? L($"{category}: unavailable", $"{category}: غير متاح")
                : L($"{category}. Added: {added}. Removed: {removed}.", $"{category}. أُضيف: {added}. أُزيل: {removed}."));
        }
        var rows = Array.AsReadOnly(new[]
        {
            Row(L("Applications", "التطبيقات"), result.Applications),
            Row(L("Explorer folders", "مجلدات مستكشف الملفات"), result.Folders),
            Row(L("Browser tabs", "علامات تبويب المتصفح"), result.BrowserTabs),
            Row(L("Workspace folders", "مجلدات مساحة العمل"), result.WorkspaceFolders)
        });
        return Describe(rows.Any(row => row.Available) ? SnapshotComparisonPhase.Results
            : SnapshotComparisonPhase.Unavailable, rows);
    }

    private SnapshotComparisonView Describe(SnapshotComparisonPhase phase, IReadOnlyList<SnapshotComparisonRow>? rows = null) =>
        new(phase, phase switch
        {
            SnapshotComparisonPhase.ChooseCurrent => Choices.Count == 0
                ? L("No snapshots in this catalog can be compared.", "لا توجد لقطات قابلة للمقارنة في هذا السجل.")
                : L("Choose the newer snapshot.", "اختر اللقطة الأحدث."),
            SnapshotComparisonPhase.ChooseReference => L("Choose an older snapshot to compare.", "اختر لقطة أقدم للمقارنة."),
            SnapshotComparisonPhase.NoOlderSnapshot => L("No older snapshot is available for this selection.",
                "لا توجد لقطة أقدم متاحة للمقارنة مع هذا الاختيار."),
            SnapshotComparisonPhase.Ready => L("Ready to compare the selected snapshots.", "اللقطتان المحددتان جاهزتان للمقارنة."),
            SnapshotComparisonPhase.Comparing => L("Checking both selected snapshots…", "جارٍ التحقق من اللقطتين المحددتين…"),
            SnapshotComparisonPhase.Results => L("Changes in the saved snapshots, not live activity.",
                "هذه التغييرات في اللقطات المحفوظة، وليست نشاطًا مباشرًا."),
            SnapshotComparisonPhase.SourceChanged => L("A selected snapshot changed. Reload the catalog and choose both snapshots again.",
                "تغيّرت إحدى اللقطتين. أعد تحميل السجل واختر اللقطتين من جديد."),
            SnapshotComparisonPhase.Unavailable => L("The selected snapshots cannot be compared.", "لا يمكن مقارنة اللقطتين المحددتين."),
            _ => ""
        }, L("Added", "أُضيف"), L("Removed", "أُزيل"), rows ?? []);

    private string L(string en, string ar) => culture.TwoLetterISOLanguageName == "ar" ? ar : en;
    private static SnapshotComparisonPhase SourcePhase(PreviewStatus status) => status == PreviewStatus.SourceChanged
        ? SnapshotComparisonPhase.SourceChanged : SnapshotComparisonPhase.Unavailable;

    private static bool IsOlder(SnapshotComparisonChoice candidate, SnapshotComparisonChoice newer) =>
        candidate.CaptureInstantUtc < newer.CaptureInstantUtc &&
        !string.Equals(candidate.Snapshot.FileName, newer.Snapshot.FileName, StringComparison.OrdinalIgnoreCase);

    private static Func<SnapshotSummary, CancellationToken, Task<RestorePreview>> CreateReader(string directory, Guid installation,
        DateTimeOffset? now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (installation == Guid.Empty) throw new ArgumentException("An existing installation stamp is required.", nameof(installation));
        string source = Path.GetFullPath(directory);
        DateTimeOffset nowForBoth = now ?? DateTimeOffset.Now;
        var reader = new SnapshotReader();
        return (row, token) =>
        {
            token.ThrowIfCancellationRequested();
            return reader.ReadComparablePreviewAsync(source, row, installationId: installation,
                now: nowForBoth, cancellationToken: token);
        };
    }
}
