using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SessionRecovery.Core;

// This reference must come from independent admission; it is not a grant.
internal readonly record struct BrowserTabSource(Guid CaptureId, Guid SourceScopeId,
    DateTimeOffset CapturedAtUtc, string StoredSha256)
{
    public override string ToString() => nameof(BrowserTabSource);
}

internal enum BrowserTabReviewStatus { Unavailable, Available, SourceChanged, InvalidSelection }
internal readonly record struct BrowserTabPreviewResult(BrowserTabReviewStatus Status, BrowserTabPreview? Preview = null);
internal readonly record struct BrowserTabSelectionResult(BrowserTabReviewStatus Status, BrowserTabSelection? Selection = null);

// Never serialize a choice or use its display text as a key. Only explicit
// review accesses the restricted URL; default diagnostic text has no values.
internal sealed class BrowserTabChoice(int window, int tab, bool pinned, string url)
{
    internal int Window { get; } = window;
    internal int Tab { get; } = tab;
    internal bool Pinned { get; } = pinned;
    internal string ExactUrlForReview() => url;
}

internal sealed class BrowserTabPreview(object issuer, BrowserTabSource source, BrowserTabChoice[] choices)
{
    internal bool IssuedBy(object expectedIssuer) => ReferenceEquals(issuer, expectedIssuer);
    internal BrowserTabSource Source { get; } = source;
    internal IReadOnlyList<BrowserTabChoice> Choices { get; } = Array.AsReadOnly(choices);
}

// Inert data only: no approval, request handle, browser path or executor.
internal sealed class BrowserTabSelection(BrowserTabChoice[] choices)
{
    internal IReadOnlyList<BrowserTabChoice> Choices { get; } = Array.AsReadOnly(choices);
}

/// <summary>Read-only exact review of caller-admitted protected browser data; no discovery, writes or host wiring.</summary>
internal sealed class BrowserTabReviewReader
{
    private const string ProtectedPurpose = "SessionRecovery.Preview.BrowserTabs.v1";
    private const int MaxBytes = 2 * 1024 * 1024;
    private const int MaxTabs = 256;
    private const int MaxSelected = 32;

    private sealed record ProtectedRecord(string Scope, Guid CaptureId, Guid SourceScopeId,
        JsonElement CapturedAt, ProtectedTab?[]? Tabs);
    private sealed record ProtectedTab(int Window, int Tab, bool Pinned, string? Url);
    private readonly record struct ReadResult(BrowserTabReviewStatus Status, BrowserTabChoice[]? Choices = null);

    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8
    };

    private readonly object issuer = new();
    private readonly Func<BrowserTabSource, CancellationToken, ReadOnlyMemory<byte>?> read;
    private readonly Func<ReadOnlyMemory<byte>, byte[]?> unprotect;

    internal BrowserTabReviewReader(Func<BrowserTabSource, CancellationToken, ReadOnlyMemory<byte>?> readAdmitted)
        : this(readAdmitted, frame => SnapshotEnvelopeV2.Open(frame, out var clear) == EnvelopeStatus.Opened ? clear : null)
    { }

    private BrowserTabReviewReader(Func<BrowserTabSource, CancellationToken, ReadOnlyMemory<byte>?> readAdmitted,
        Func<ReadOnlyMemory<byte>, byte[]?> openOwnedBuffer) =>
        (read, unprotect) = (readAdmitted ?? throw new ArgumentNullException(nameof(readAdmitted)), openOwnedBuffer);

    internal static BrowserTabReviewReader ForContracts(
        Func<BrowserTabSource, CancellationToken, ReadOnlyMemory<byte>?> readAdmitted,
        Func<ReadOnlyMemory<byte>, byte[]?> openOwnedBuffer) => new(readAdmitted, openOwnedBuffer);

    internal BrowserTabPreviewResult Preview(BrowserTabSource source, CancellationToken token = default)
    {
        var current = ReadExact(source, token);
        token.ThrowIfCancellationRequested();
        return current.Choices is { } choices
            ? new(BrowserTabReviewStatus.Available, new(issuer, source, choices))
            : new(current.Status);
    }

    internal BrowserTabSelectionResult RevalidateSelection(BrowserTabPreview? prior,
        IReadOnlyList<BrowserTabChoice>? selected, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (prior is null || !prior.IssuedBy(issuer) || selected is null ||
            selected.Count is < 1 or > MaxSelected)
            return new(BrowserTabReviewStatus.InvalidSelection);

        int count = selected.Count;
        var picks = selected.Take(MaxSelected + 1).ToArray();
        if (picks.Length != count || picks.Length is < 1 or > MaxSelected)
            return new(BrowserTabReviewStatus.InvalidSelection);
        var indexes = new List<int>(picks.Length);
        var seen = new HashSet<int>();
        foreach (var pick in picks)
        {
            token.ThrowIfCancellationRequested();
            int index = 0;
            while (index < prior.Choices.Count && !ReferenceEquals(prior.Choices[index], pick)) index++;
            if (index == prior.Choices.Count || !seen.Add(index))
                return new(BrowserTabReviewStatus.InvalidSelection);
            indexes.Add(index);
        }

        var fresh = ReadExact(prior.Source, token);
        token.ThrowIfCancellationRequested();
        if (fresh.Choices is not { } rows) return new(fresh.Status);
        if (rows.Length != prior.Choices.Count) return new(BrowserTabReviewStatus.SourceChanged);
        for (int i = 0; i < rows.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!SameChoice(prior.Choices[i], rows[i])) return new(BrowserTabReviewStatus.SourceChanged);
        }

        var result = indexes.Select(index => rows[index]).ToArray();
        token.ThrowIfCancellationRequested();
        return new(BrowserTabReviewStatus.Available, new(result));
    }

    private ReadResult ReadExact(BrowserTabSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var unavailable = new ReadResult(BrowserTabReviewStatus.Unavailable);
        if (source.CaptureId == Guid.Empty || source.SourceScopeId == Guid.Empty ||
            source.CapturedAtUtc == default || source.CapturedAtUtc.Offset != TimeSpan.Zero ||
            source.StoredSha256 is not { Length: 64 } || !source.StoredSha256.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f'))
            return unavailable;

        byte[]? frame = null;
        byte[]? clear = null;
        try
        {
            var supplied = read(source, token);
            token.ThrowIfCancellationRequested();
            if (supplied is not ReadOnlyMemory<byte> bytes || bytes.Length is < 1 or > MaxBytes)
                return unavailable;

            // Hash and open the same bounded private copy even if the
            // caller's memory can change. No plaintext or legacy fallback.
            frame = bytes.ToArray();
            string digest = Convert.ToHexStringLower(SHA256.HashData(frame));
            if (!string.Equals(digest, source.StoredSha256, StringComparison.Ordinal))
                return new(BrowserTabReviewStatus.SourceChanged);
            if (SnapshotEnvelopeV2.Inspect(frame, out _) != EnvelopeStatus.ProtectedPayload)
                return unavailable;

            token.ThrowIfCancellationRequested();
            clear = unprotect(frame);
            token.ThrowIfCancellationRequested();
            if (clear is not { Length: > 0 and <= MaxBytes }) return unavailable;
            var record = JsonSerializer.Deserialize<ProtectedRecord>(clear, Json);
            if (record is null || record.Scope != ProtectedPurpose || record.CaptureId != source.CaptureId ||
                record.SourceScopeId != source.SourceScopeId || !SameExplicitUtc(record.CapturedAt, source.CapturedAtUtc) ||
                record.Tabs is not { Length: <= MaxTabs } tabs)
                return unavailable;

            var rows = new BrowserTabChoice[tabs.Length];
            var coordinates = new HashSet<(int Window, int Tab)>();
            for (int i = 0; i < tabs.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                if (tabs[i] is not { Window: >= 1 and <= 128, Tab: >= 1 and <= 4096, Url: { } location } tab ||
                    !coordinates.Add((tab.Window, tab.Tab)) || !BrowserSessionUrl.TryProject(location, out var projected) ||
                    !string.Equals(location, projected, StringComparison.Ordinal))
                    return unavailable; // Do not repair, redact again, or offer a partial record.
                rows[i] = new(tab.Window, tab.Tab, tab.Pinned, projected);
            }

            token.ThrowIfCancellationRequested();
            return new(BrowserTabReviewStatus.Available, rows);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or
            JsonException or PlatformNotSupportedException or InvalidOperationException or OperationCanceledException)
        { return unavailable; }
        finally
        {
            if (clear is not null) CryptographicOperations.ZeroMemory(clear);
            if (frame is not null) CryptographicOperations.ZeroMemory(frame);
        }
    }

    private static bool SameExplicitUtc(JsonElement input, DateTimeOffset expected)
    {
        if (input.ValueKind != JsonValueKind.String || input.GetString() is not { Length: >= 20 and <= 33 } timestamp ||
            timestamp[16] != ':') return false;
        int suffix = timestamp.EndsWith('Z') ? 1 : timestamp.EndsWith("+00:00", StringComparison.Ordinal) ? 6 : 0;
        if (suffix == 0) return false;
        int localLength = timestamp.Length - suffix;
        // TryGetDateTimeOffset can discard excess fractional digits. A
        // binding must be exact, not an accepted representation of another instant.
        if (localLength != 19 && (localLength is < 21 or > 27 || timestamp[19] != '.')) return false;
        return input.TryGetDateTimeOffset(out var actual) && actual.Offset == TimeSpan.Zero && actual == expected;
    }

    private static bool SameChoice(BrowserTabChoice a, BrowserTabChoice b) =>
        a.Window == b.Window && a.Tab == b.Tab && a.Pinned == b.Pinned &&
        string.Equals(a.ExactUrlForReview(), b.ExactUrlForReview(), StringComparison.Ordinal);
}
