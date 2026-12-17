using SessionRecovery.Core;

namespace SessionRecovery.Presentation;

public enum LocalRestoreStage { Choosing, Reviewing, Confirming, Opening, Finished }

/// <summary>Transient consent state for one visible local-capture review. Never persists approval.</summary>
public sealed class LocalRestoreConsent
{
    public const int MaxItems = 32;
    private readonly object gate = new();
    private int revision;
    private LocalRestoreStage stage = LocalRestoreStage.Choosing;
    private string? review;
    private int[] scope = [];

    public LocalRestoreStage Stage { get { lock (gate) return stage; } }

    public int? RequestReview(IEnumerable<int> selected)
    {
        var picks = selected.Take(MaxItems + 1).ToArray();
        if (picks.Length is < 1 or > MaxItems || picks.Any(i => i < 0) || picks.Distinct().Count() != picks.Length)
            return null;
        lock (gate)
        {
            if (stage != LocalRestoreStage.Choosing) return null;
            review = null;
            scope = picks;
            stage = LocalRestoreStage.Reviewing;
            return ++revision;
        }
    }

    public bool Present(int request, string reviewId, IEnumerable<int> reviewed)
    {
        lock (gate)
        {
            if (stage != LocalRestoreStage.Reviewing || request != revision || string.IsNullOrEmpty(reviewId) ||
                !scope.SequenceEqual(reviewed.Take(MaxItems + 1))) return false;
            review = reviewId;
            stage = LocalRestoreStage.Confirming;
            return true;
        }
    }

    public bool BeginOpen(int request, string displayedReviewId, bool exactLocationsConfirmed)
    {
        lock (gate)
        {
            if (!exactLocationsConfirmed || stage != LocalRestoreStage.Confirming || request != revision ||
                !string.Equals(review, displayedReviewId, StringComparison.Ordinal)) return false;
            review = null;
            stage = LocalRestoreStage.Opening;
            return true;
        }
    }

    public bool Finish(int request)
    {
        lock (gate)
        {
            if (stage != LocalRestoreStage.Opening || request != revision) return false;
            stage = LocalRestoreStage.Finished;
            return true;
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            revision++;
            review = null;
            scope = [];
            stage = LocalRestoreStage.Choosing;
        }
    }

    public static bool MayOpen(IReadOnlyList<ApprovedRestoreTarget> selected,
        IReadOnlyDictionary<int, PriorRestoreOutcome> previous) => selected.Count is > 0 and <= MaxItems &&
        selected.All(item => previous.TryGetValue(item.Index, out var status) && status == PriorRestoreOutcome.NotRequested);
}
