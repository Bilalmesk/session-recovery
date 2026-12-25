using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SessionRecovery.Core;

public enum ApprovedRestoreKind { Application, Folder }
public enum RestoreReviewStatus { Ready, CaptureUnavailable, InvalidSelection, TargetUnavailable, Unsupported }
public enum PriorRestoreOutcome { NotRequested, Unknown, RequestAcknowledged }
public enum ApprovedRestoreStatus { RequestsRecorded, NotApproved, AlreadyUsed, CaptureChanged, TargetChanged,
    Cancelled, ReceiptUnavailable, PriorRequest, UnknownOutcome }

public sealed record ApprovedRestoreTarget(int Index, ApprovedRestoreKind Kind, string Path)
{
    public AppContextData? Context { get; init; }
    public override string ToString() => $"{Kind} #{Index}";
}
public enum RestoreIssue { Missing, Access, Busy, Unsafe, Duplicate, Large, Linked }
public sealed record RestoreReviewResult(RestoreReviewStatus Status, ApprovedRestorePlan? Plan = null)
{
    public IReadOnlyDictionary<int,RestoreIssue> Issues { get; init; } = new Dictionary<int,RestoreIssue>();
}
internal sealed class TargetReviewException(RestoreIssue issue) : IOException
{
    public RestoreIssue Issue { get; }=issue;
}
public enum DesktopPlacementStatus { NotRequested, Verified, Unavailable, Unverified }

public sealed record ApprovedRestoreResult(ApprovedRestoreStatus Status, int AcknowledgedRequests,
    int? UncertainIndex = null)
{
    public int AlreadyOpen { get; init; }
    public int LayoutStatus { get; init; }
    public DesktopPlacementStatus DesktopStatus { get; init; }
}

/// <summary>Manual launch only for the Preview's own protected local-capture store.</summary>
public sealed class ApprovedRestore
{
    internal const int MaxSelected = 32;
    internal sealed record Capture(Guid Id, string SourceSha256, IReadOnlyList<ApprovedRestoreTarget> Targets);
    internal interface ITargetLease : IDisposable
    {
        string Identity { get; }
        // Must request only the verified typed target. Any exception is ambiguous.
        void Request();
        bool AlreadyOpen => false;
        IRequestedWindow? TakeWindow() => null;
    }

    private readonly Func<Guid, string, Capture?> read;
    private readonly Func<ApprovedRestoreTarget, CancellationToken, ITargetLease> pin;
    private readonly RestoreRequestJournal journal;
    internal DesktopTuning Timing { get; private init; } = new();

    private ApprovedRestore(Func<Guid, string, Capture?> read, Func<ApprovedRestoreTarget, CancellationToken, ITargetLease> pin,
        RestoreRequestJournal journal)
    { this.read = read; this.pin = pin; this.journal = journal; }

    internal static ApprovedRestore ForContract(Func<Guid, string, Capture?> read,
        Func<ApprovedRestoreTarget, CancellationToken, ITargetLease> pin, string syntheticJournal) =>
        new(read, pin, new(syntheticJournal));

    public static ApprovedRestore OpenPreviewProfile() => OpenProfile(CaptureDataProfile.Preview);

    public static ApprovedRestore OpenProfile(CaptureDataProfile profile)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var paths = CaptureProfilePaths.ForCurrentWindowsUser(profile);
        var store = LocalCaptureStore.OpenProtected(paths.Captures, profile);
        return new((id, fingerprint) =>
        {
            var snapshot = store.Read(id, fingerprint);
            if (snapshot is null) return null;
            return new Capture(snapshot.Id, snapshot.SourceSha256, Array.AsReadOnly(snapshot.Targets.Select((x, index) =>
                new ApprovedRestoreTarget(index, x.Kind switch
                {
                    LocalCaptureTargetKind.Application => ApprovedRestoreKind.Application,
                    LocalCaptureTargetKind.Folder => ApprovedRestoreKind.Folder,
                    _ => throw new IOException("Unsupported captured target.")
                }, profile==CaptureDataProfile.DesktopTest && OperatingSystem.IsWindows() &&
                    x.Kind==LocalCaptureTargetKind.Application && RegisteredDesktopApp.Matches(x.Path)
                        ? RegisteredDesktopApp.Installed()??x.Path : x.Path) { Context = x.Context }).ToArray()));
        }, WindowsApprovedRestore.Pin,
            new RestoreRequestJournal(paths.RestoreRequests))
        {
            Timing=profile==CaptureDataProfile.DesktopTest ?
                DesktopPreferenceStore.ForCurrentUser().Read().Protection.Tuning??new DesktopTuning() : new DesktopTuning()
        };
    }

    /// <summary>Builds a fresh review; this never launches or creates a receipt.</summary>
    public RestoreReviewResult Review(Guid snapshotId, string sourceSha256, IReadOnlyList<int> selectedIndexes,
        CancellationToken token = default)
    {
        if (snapshotId == Guid.Empty || !IsSha256(sourceSha256) || selectedIndexes.Count is < 1 or > MaxSelected)
            return new(RestoreReviewStatus.InvalidSelection);
        var selected = selectedIndexes.Take(MaxSelected + 1).ToArray();
        if (selected.Length is < 1 or > MaxSelected || selected.Any(i => i < 0) ||
            selected.Distinct().Count() != selected.Length)
            return new(RestoreReviewStatus.InvalidSelection);
        var capture = Read(snapshotId, sourceSha256, token);
        if (capture is null) return new(RestoreReviewStatus.CaptureUnavailable);
        var targets = new List<ApprovedRestorePlan.Binding>(selected.Length);
        var issues=new Dictionary<int,RestoreIssue>();
        var observed = new HashSet<(ApprovedRestoreKind, string)>();
        foreach (int index in selected)
        {
            token.ThrowIfCancellationRequested();
            if (index >= capture.Targets.Count || capture.Targets[index].Index != index ||
                !Enum.IsDefined(capture.Targets[index].Kind))
                return new(RestoreReviewStatus.InvalidSelection);
            var target = capture.Targets[index];
            try
            {
                using var targetLease = pin(target, token);
                if (!IsSha256(targetLease.Identity)) return new(RestoreReviewStatus.InvalidSelection);
                if (!observed.Add((target.Kind,targetLease.Identity)))
                {
                    issues[index]=RestoreIssue.Duplicate;
                    continue;
                }
                targets.Add(new(target, targetLease.Identity));
            }
            catch (PlatformNotSupportedException) { return new(RestoreReviewStatus.Unsupported); }
            catch (Exception error) when (IsExpected(error))
            {
                issues[index]=error switch
                {
                    TargetReviewException reason=>reason.Issue,
                    FileNotFoundException or DirectoryNotFoundException or System.ComponentModel.Win32Exception {NativeErrorCode:2 or 3}=>RestoreIssue.Missing,
                    UnauthorizedAccessException or System.ComponentModel.Win32Exception {NativeErrorCode:5}=>RestoreIssue.Access,
                    System.ComponentModel.Win32Exception {NativeErrorCode:32 or 33}=>RestoreIssue.Busy,
                    _=>RestoreIssue.Unsafe
                };
            }
        }
        token.ThrowIfCancellationRequested();
        if(issues.Count!=0) return new(issues.Values.All(v=>v==RestoreIssue.Duplicate)
            ?RestoreReviewStatus.InvalidSelection:RestoreReviewStatus.TargetUnavailable) {Issues=issues};
        return new(RestoreReviewStatus.Ready, new ApprovedRestorePlan(this, snapshotId, sourceSha256, targets.ToArray()));
    }

    private Capture? Read(Guid id, string fingerprint, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var capture = read(id, fingerprint);
            token.ThrowIfCancellationRequested();
            return capture is not null && capture.Id == id &&
                string.Equals(capture.SourceSha256, fingerprint, StringComparison.Ordinal) ? capture : null;
        }
        catch (Exception error) when (IsExpected(error)) { return null; }
    }

    internal ApprovedRestoreResult Execute(ApprovedRestorePlan plan, CancellationToken token,
        List<IRequestedWindow>? windows = null, List<int>? requestedIndices = null)
    {
        int acknowledged = 0, present = 0;
        int? claimed = null;
        ApprovedRestoreResult Result(ApprovedRestoreStatus status) => new(status, acknowledged, claimed) { AlreadyOpen = present };
        try
        {
            token.ThrowIfCancellationRequested();
            using var run = journal.Open();
            // Preflight every selection; a later denied/previous request must not silently shrink the review.
            var checks = new List<(ApprovedRestorePlan.Binding Binding, ITargetLease Lease)>();
            try
            {
                if (!SameScope(plan, token)) return Result(ApprovedRestoreStatus.CaptureChanged);
                foreach (var binding in plan.Bindings)
                {
                    token.ThrowIfCancellationRequested();
                    if (run.HasClaim(plan, binding.View.Index)) return Result(ApprovedRestoreStatus.PriorRequest);
                    ITargetLease guard;
                    try { guard = pin(binding.View, token); }
                    catch (Exception error) when (IsExpected(error) || error is PlatformNotSupportedException)
                    { return Result(ApprovedRestoreStatus.TargetChanged); }
                    if (!string.Equals(guard.Identity, binding.Identity, StringComparison.Ordinal))
                    {
                        guard.Dispose();
                        return Result(ApprovedRestoreStatus.TargetChanged);
                    }
                    checks.Add((binding, guard));
                }
                foreach (var (binding, lease) in checks.OrderBy(c=>Timing.RuleFor(c.Binding.View).Rank).ThenByDescending(c => c.Binding.View.Context?.Unsaved == true))
                {
                    int delay=Timing.RuleFor(binding.View).Delay;
                    if(delay>0) Task.Delay(TimeSpan.FromSeconds(delay),token).GetAwaiter().GetResult();
                    if (!SameScope(plan, token)) return Result(ApprovedRestoreStatus.CaptureChanged);
                    int index = binding.View.Index;
                    token.ThrowIfCancellationRequested();
                    if (lease.AlreadyOpen) { present++; continue; }
                    run.Claim(plan, binding);
                    claimed = index;
                    // Atomic cancellation boundary: once the durable intent exists this request
                    // owns dispatch. Cancellation stops the next target, not the OS operation.
                    lease.Request();
                    run.Acknowledge(plan, binding);
                    acknowledged++;
                    claimed = null;
                    if (windows is not null && binding.View.Kind == ApprovedRestoreKind.Application &&
                        lease.TakeWindow() is { } window)
                    {
                        windows.Add(window);
                        requestedIndices?.Add(index);
                    }
                }
                return Result(ApprovedRestoreStatus.RequestsRecorded);
            }
            finally
            {
                foreach (var (_, lease) in checks) lease.Dispose();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested && claimed is null)
        { return Result(ApprovedRestoreStatus.Cancelled); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A process could already have launched before an exception/failed flush.
            // The durable claim survives, and no automatic or implicit retry is possible.
            return Result(claimed is null ? ApprovedRestoreStatus.ReceiptUnavailable : ApprovedRestoreStatus.UnknownOutcome);
        }
    }

    internal IReadOnlyDictionary<int, PriorRestoreOutcome> ReadPriorOutcomes(ApprovedRestorePlan plan) =>
        journal.Observe(plan);

    private bool SameScope(ApprovedRestorePlan plan, CancellationToken token)
    {
        var capture = Read(plan.SnapshotId, plan.SourceSha256, token);
        return capture is not null && plan.Bindings.All(b =>
            b.View.Index < capture.Targets.Count && b.View == capture.Targets[b.View.Index]);
    }

    internal static bool IsSha256(string? value) => value is { Length: 64 } &&
        value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static bool IsExpected(Exception e) => e is IOException or UnauthorizedAccessException or
        ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception or CryptographicException;
}

public sealed partial class ApprovedRestorePlan
{
    internal readonly record struct Binding(ApprovedRestoreTarget View, string Identity);
    private readonly ApprovedRestore engine;
    private Approval? approved;
    internal Guid SnapshotId { get; }
    public Guid SnapshotIdForReview => SnapshotId;
    internal string SourceSha256 { get; }
    internal IReadOnlyList<Binding> Bindings { get; }
    public string ReviewId { get; }
    public IReadOnlyList<ApprovedRestoreTarget> Targets { get; }
    public IEnumerable<ApprovedRestoreTarget> LaunchSequence =>
        Targets.OrderBy(t=>engine.Timing.RuleFor(t).Rank).ThenByDescending(t=>t.Context?.Unsaved==true);
    public int DelaySeconds(ApprovedRestoreTarget item)=>engine.Timing.RuleFor(item).Delay;

    private readonly Dictionary<int,int> attempts;
    public bool Repeated(int index)=>attempts.GetValueOrDefault(index)>0;
    public bool HasPreviousRequests=>attempts.Count>0;

    // Each new review uses the first unclaimed slot for every selected item.
    // A partial write or an unknown outcome cannot advance to another slot.
    public ApprovedRestorePlan ForFreshReview(CancellationToken token)
    {
        var next=this;
        for(int n=0;n<128;n++)
        {
            token.ThrowIfCancellationRequested();
            var previous=next.ReadPriorOutcomes();
            if(previous.Count!=Bindings.Count || previous.Values.Any(o=>o==PriorRestoreOutcome.Unknown) ||
                previous.Values.All(o=>o==PriorRestoreOutcome.NotRequested)) return next;
            var slots=new Dictionary<int,int>(next.attempts);
            foreach(var (index,state) in previous)
                if(state==PriorRestoreOutcome.RequestAcknowledged) slots[index]=slots.GetValueOrDefault(index)+1;
            next=new ApprovedRestorePlan(engine,SnapshotId,SourceSha256,Bindings.ToArray(),slots);
        }
        return next;
    }

    internal ApprovedRestorePlan(ApprovedRestore engine, Guid snapshotId, string sourceSha256, Binding[] bindings,Dictionary<int,int>? slots=null)
    {
        attempts=slots??new();
        this.engine = engine;
        SnapshotId = snapshotId;
        SourceSha256 = sourceSha256;
        Bindings = Array.AsReadOnly((Binding[])bindings.Clone());
        Targets = Array.AsReadOnly(bindings.Select(b => b.View).ToArray());
        byte[] review = JsonSerializer.SerializeToUtf8Bytes(new { snapshotId, sourceSha256,
            targets = bindings.Select(b => new { b.View.Index, b.View.Kind, b.View.Path, b.View.Context, b.Identity, Attempt=attempts.GetValueOrDefault(b.View.Index) }) });
        try { ReviewId = Convert.ToHexStringLower(SHA256.HashData(review)); }
        finally { CryptographicOperations.ZeroMemory(review); }
    }

    public interface IApproval { }
    private sealed class Approval : IApproval
    {
        private int spent;
        internal bool Spend() => Interlocked.Exchange(ref spent, 1) == 0;
    }

    /// <summary>Call only from the separate explicit confirmation of the still-visible exact review.</summary>
    public IApproval? Approve(string displayedReviewId)
    {
        if (!string.Equals(ReviewId, displayedReviewId, StringComparison.Ordinal)) return null;
        var candidate = new Approval();
        return Interlocked.CompareExchange(ref approved, candidate, null) is null ? candidate : null;
    }

    /// <summary>Consumes approval once. Acknowledged means Windows accepted a request, not that the app restored.</summary>
    public ApprovedRestoreResult Execute(IApproval? approval, CancellationToken token = default)
    {
        if (approval is not Approval ticket || !ReferenceEquals(Volatile.Read(ref approved), ticket))
            return new(ApprovedRestoreStatus.NotApproved, 0);
        if (!ticket.Spend()) return new(ApprovedRestoreStatus.AlreadyUsed, 0);
        return engine.Execute(this, token);
    }

    /// <summary>Read the durable outcomes for this selection after reopening the same capture.</summary>
    public IReadOnlyDictionary<int, PriorRestoreOutcome> ReadPriorOutcomes() => engine.ReadPriorOutcomes(this);

    internal string ClaimId(int index) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(
            Repeated(index)
                ?FormattableString.Invariant($"sr-restore-repeat-v1:{SnapshotId:N}:{SourceSha256}:{index}:{attempts[index]}")
                :FormattableString.Invariant($"sr-restore-request-v1:{SnapshotId:N}:{SourceSha256}:{index}"))));
}
