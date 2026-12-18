using SessionRecovery.Core;

namespace SessionRecovery.Presentation;

internal enum BrowserTabPanelPhase
{
    NoSource, Ready, Loading, Choosing, Empty, Reviewing, Reviewed, SourceChanged, Unavailable, Closed
}

/// <summary>Display coordinates and reference identity only. No URL, capture ID, or release capability.</summary>
internal sealed class BrowserTabPanelRow(int window, int tab, bool pinned)
{
    internal int Window { get; } = window;
    internal int Tab { get; } = tab;
    internal bool Pinned { get; } = pinned;
}

internal sealed record BrowserTabPanelView(BrowserTabPanelPhase Phase, IReadOnlyList<BrowserTabPanelRow> Rows,
    bool ReadInFlight)
{
    internal bool CanLoad => Phase == BrowserTabPanelPhase.Ready && !ReadInFlight;
}

/// <summary>Transient, read-only presentation state for one protected browser-tab review panel.</summary>
// There is no installed Studio caller. The host must already possess an
// independently admitted exact source and a reader limited to that authority.
// Neither selecting a context nor presenting checked rows grants any action.
internal sealed class BrowserTabReviewSession(BrowserTabReviewReader admittedReader) : IDisposable
{
    private const int MaxSelected = 32;
    private sealed record Pending(object Generation, ReviewAttempt Lifetime);
    private sealed record Entry(BrowserTabPanelRow Row, BrowserTabChoice Choice);

    private readonly BrowserTabReviewReader reader = admittedReader ??
        throw new ArgumentNullException(nameof(admittedReader));
    private readonly object gate = new();
    private object generation = new();
    private BrowserTabSource? source;
    private BrowserTabPreview? preview;
    private Entry[] entries = [];
    private IReadOnlyList<BrowserTabPanelRow> rows = [];
    private BrowserTabPanelPhase phase = BrowserTabPanelPhase.NoSource;
    private Pending? running;
    private bool closed;

    internal BrowserTabPanelView View
    {
        get { lock (gate) return new(phase, rows, running is not null); }
    }

    /// <summary>Creates a new view generation even for the same exact source. Pass null on departure.</summary>
    internal bool SetAdmittedSource(BrowserTabSource? exact)
    {
        lock (gate)
        {
            if (closed) return false;
            ReplaceContextLocked(exact);
            return true;
        }
    }

    internal Task<bool> LoadAsync(CancellationToken caller = default)
    {
        Pending request;
        BrowserTabSource exact;
        lock (gate)
        {
            if (closed || running is not null || phase != BrowserTabPanelPhase.Ready ||
                caller.IsCancellationRequested || source is not { } selected)
                return Task.FromResult(false);
            exact = selected;
            running = request = new(generation, new ReviewAttempt(caller));
            phase = BrowserTabPanelPhase.Loading;
        }
        return RunAsync(request, ct => reader.Preview(exact, ct), result =>
        {
            if (result is { Status: BrowserTabReviewStatus.Available, Preview: { } found })
                return Publish(request, found.Choices.Count == 0 ? BrowserTabPanelPhase.Empty :
                    BrowserTabPanelPhase.Choosing, found, found.Choices);
            return Publish(request, Failure(result.Status));
        });
    }

    internal Task<bool> ReviewAsync(BrowserTabPanelRow[]? selected, CancellationToken caller = default)
    {
        if (selected is null || selected.Length is < 1 or > MaxSelected)
            return Task.FromResult(false);
        var picks = selected.ToArray();
        var exact = new BrowserTabChoice[picks.Length];
        Pending request;
        BrowserTabPreview prior;
        lock (gate)
        {
            if (closed || running is not null || phase != BrowserTabPanelPhase.Choosing ||
                caller.IsCancellationRequested || preview is null)
                return Task.FromResult(false);
            var seen = new HashSet<int>();
            for (int i = 0; i < picks.Length; i++)
            {
                int index = Array.FindIndex(entries, entry => ReferenceEquals(entry.Row, picks[i]));
                if (index < 0 || !seen.Add(index)) return Task.FromResult(false);
                exact[i] = entries[index].Choice;
            }

            prior = preview;
            ClearRowsLocked();
            running = request = new(generation, new ReviewAttempt(caller));
            phase = BrowserTabPanelPhase.Reviewing;
        }
        return RunAsync(request, ct => reader.RevalidateSelection(prior, exact, ct), result =>
        {
            if (result is { Status: BrowserTabReviewStatus.Available, Selection: { } verified })
                return Publish(request, BrowserTabPanelPhase.Reviewed, choices: verified.Choices);
            return Publish(request, Failure(result.Status));
        });
    }

    /// <summary>Only a currently visible issued row can reveal its stable redacted location.</summary>
    internal bool TryGetExactLocation(BrowserTabPanelRow? row, out string? location)
    {
        lock (gate)
        {
            location = null;
            if (closed || row is null || phase is not (BrowserTabPanelPhase.Choosing or BrowserTabPanelPhase.Reviewed))
                return false;
            foreach (var entry in entries)
            {
                if (!ReferenceEquals(entry.Row, row)) continue;
                location = entry.Choice.ExactUrlForReview();
                return true;
            }
            return false;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
            ReplaceContextLocked(null);
        }
    }

    private void ReplaceContextLocked(BrowserTabSource? exact)
    {
        generation = new object();
        source = exact;
        ClearRowsLocked();
        phase = InitialPhaseLocked();
        // The old sync read may ignore cancellation. Keep its worker slot
        // reserved until it really returns; never block the UI or start a
        // substitute read against some other context while it drains.
        running?.Lifetime.Cancel();
    }

    private BrowserTabPanelPhase InitialPhaseLocked() => closed ? BrowserTabPanelPhase.Closed :
        source is null ? BrowserTabPanelPhase.NoSource : BrowserTabPanelPhase.Ready;

    private void ClearRowsLocked()
    {
        preview = null;
        entries = [];
        rows = [];
    }

    private bool IsCurrentLocked(Pending request) => !closed && ReferenceEquals(running, request) &&
        ReferenceEquals(generation, request.Generation) && !request.Lifetime.IsCancellationRequested;

    private async Task<bool> RunAsync<T>(Pending request, Func<CancellationToken, T> read, Func<T, bool> publish)
    {
        try
        {
            return await Task.Run(() =>
            {
                // Reserve the actual worker entry against the active
                // generation. The potentially synchronous reader runs off
                // dispatcher and outside the gate, under the original token.
                lock (gate)
                    if (!IsCurrentLocked(request)) return false;
                request.Lifetime.Token.ThrowIfCancellationRequested();
                return publish(read(request.Lifetime.Token));
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (request.Lifetime.IsCancellationRequested) { return false; }
        finally
        {
            lock (gate)
            {
                if (ReferenceEquals(running, request))
                {
                    running = null;
                    if (phase is BrowserTabPanelPhase.Loading or BrowserTabPanelPhase.Reviewing)
                        phase = InitialPhaseLocked();
                }
            }
            if (request.Lifetime.IsCancellationRequested) request.Lifetime.Cancel();
            request.Lifetime.Retire();
        }
    }

    private bool Publish(Pending request, BrowserTabPanelPhase next, BrowserTabPreview? admittedPreview = null,
        IReadOnlyList<BrowserTabChoice>? choices = null)
    {
        // Only trusted, already bounded Core output reaches this projection.
        Entry[] nextEntries = choices is null ? [] :
            choices.Select(x => new Entry(new(x.Window, x.Tab, x.Pinned), x)).ToArray();
        lock (gate)
        {
            if (!IsCurrentLocked(request)) return false;
            phase = next;
            preview = admittedPreview;
            entries = nextEntries;
            rows = Array.AsReadOnly(nextEntries.Select(entry => entry.Row).ToArray());
            return true;
        }
    }

    private static BrowserTabPanelPhase Failure(BrowserTabReviewStatus status) =>
        status == BrowserTabReviewStatus.SourceChanged ? BrowserTabPanelPhase.SourceChanged : BrowserTabPanelPhase.Unavailable;
}
