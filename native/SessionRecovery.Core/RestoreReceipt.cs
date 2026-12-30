using System.Security.Cryptography;

namespace SessionRecovery.Core;

// Receipt vocabulary is separate from progress messages. None of these
// states authorizes a launch or proves that a user document was recovered.
internal enum RestoreReceiptPhase { Claimed, LaunchAcknowledged, EffectVerified }
internal enum RestoreReceiptOutcome { NotStarted, Unknown, LaunchRequested, Verified }
internal enum RestoreReceiptScope { App, Folder, BrowserTab }

internal readonly record struct ReceiptSelection(int Id, RestoreReceiptScope Scope);
internal readonly record struct ReceiptEvidence(Guid Attempt, ReceiptSelection Selection, RestoreReceiptPhase Phase);
internal readonly record struct ReceiptItem(ReceiptSelection Selection, RestoreReceiptOutcome Outcome);
internal sealed record ReceiptReconciliation(bool Valid, IReadOnlyList<ReceiptItem> Items,
    IReadOnlyList<ReceiptSelection> FreshReviewOnly, bool MayReviewUndo);

internal sealed class RestoreReceiptPlan
{
    private readonly string capturedSha;
    private readonly string checkpointSha;
    private readonly ReceiptSelection[] selections;
    internal Guid Attempt { get; }
    internal string ReviewId { get; }

    internal RestoreReceiptPlan(Guid attempt, string capturedSha, string checkpointSha,
        IEnumerable<ReceiptSelection> selection)
    {
        if (attempt == Guid.Empty || !IsSha256(capturedSha) || !IsSha256(checkpointSha))
            throw new ArgumentException("An exact source and pre-restore checkpoint are required.");
        selections = selection.Take(1001).ToArray();
        if (selections.Length is < 1 or > 1000 ||
            selections.Any(item => item.Id < 0 || !Enum.IsDefined(item.Scope)) ||
            selections.Distinct().Count() != selections.Length)
            throw new ArgumentException("A finite and unique set of reviewed targets is required.");
        Attempt = attempt;
        this.capturedSha = capturedSha.ToLowerInvariant();
        this.checkpointSha = checkpointSha.ToLowerInvariant();
        // IDs are ordinals and kinds only, never paths, URLs, args, or installed software names.
        var binding = $"{Attempt:N}:{this.capturedSha}:{this.checkpointSha}:" +
            string.Join(",", selections.Select(x => FormattableString.Invariant($"{x.Id}/{(int)x.Scope}")));
        ReviewId = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(binding)));
    }

    // This is plan binding, not consent. A caller must separately verify the
    // currently reviewed selection and exact checkpoint before issuing approval.
    internal bool IsBoundTo(string displayedReview, string captured, string checkpoint) =>
        string.Equals(ReviewId, displayedReview, StringComparison.Ordinal) &&
        IsCaptured(captured) && IsCheckpoint(checkpoint);

    internal ReceiptReconciliation Reconcile(IEnumerable<ReceiptEvidence> evidence,
        string? currentCapture, string? currentCheckpoint)
    {
        var phases = selections.ToDictionary(target => target, _ => (RestoreReceiptPhase?)null);
        bool valid = true;
        foreach (var entry in evidence)
        {
            if (entry.Attempt != Attempt || !phases.TryGetValue(entry.Selection, out var prior) ||
                (prior, entry.Phase) is not ((null, RestoreReceiptPhase.Claimed) or
                    (RestoreReceiptPhase.Claimed, RestoreReceiptPhase.LaunchAcknowledged) or
                    (RestoreReceiptPhase.LaunchAcknowledged, RestoreReceiptPhase.EffectVerified)))
            {
                valid = false;
                break;
            }
            phases[entry.Selection] = entry.Phase;
        }

        var items = selections.Select(selection => new ReceiptItem(selection, !valid
            ? RestoreReceiptOutcome.Unknown
            : phases[selection] switch
            {
                null => RestoreReceiptOutcome.NotStarted,
                RestoreReceiptPhase.Claimed => RestoreReceiptOutcome.Unknown,
                RestoreReceiptPhase.LaunchAcknowledged => RestoreReceiptOutcome.LaunchRequested,
                RestoreReceiptPhase.EffectVerified => RestoreReceiptOutcome.Verified,
                _ => RestoreReceiptOutcome.Unknown
            })).ToArray();

        // No receipt ever resumes the prior approval. Only a genuinely unclaimed
        // item with unchanged inputs may be shown in a new explicit review.
        var candidates = valid && IsCaptured(currentCapture) && IsCheckpoint(currentCheckpoint)
            ? items.Where(x => x.Outcome == RestoreReceiptOutcome.NotStarted).Select(x => x.Selection).ToArray()
            : [];
        // A checkpoint can offer a separately reviewed Undo even if the original
        // source has since vanished, but only after a proven effect.
        bool undo = valid && IsCheckpoint(currentCheckpoint) && items.Any(x => x.Outcome == RestoreReceiptOutcome.Verified);
        return new ReceiptReconciliation(valid, Array.AsReadOnly(items), Array.AsReadOnly(candidates), undo);
    }

    private bool IsCaptured(string? current) => string.Equals(capturedSha, current, StringComparison.OrdinalIgnoreCase);
    private bool IsCheckpoint(string? current) => string.Equals(checkpointSha, current, StringComparison.OrdinalIgnoreCase);
    private static bool IsSha256(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
