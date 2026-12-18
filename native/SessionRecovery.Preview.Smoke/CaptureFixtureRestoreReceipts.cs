using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

// Test evidence for a capture containing exactly one app and one folder.
// A valid pair proves only request acknowledgement, never a visible effect.
internal static class CaptureFixtureRestoreReceipts
{
    internal enum Kind { Application = 0, Folder = 1 }
    internal readonly record struct Expected(Kind Kind, int? Index = null);
    internal readonly record struct Receipt(Kind Kind, int Index, string ReviewId,
        string IntentFingerprint, string AcceptedFingerprint);

    private sealed record Frame(int Version, string ReviewId, Guid SnapshotId, string SourceSha256,
        int Index, Kind Kind, DateTimeOffset RecordedAt, bool Acknowledged);
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal static IReadOnlyList<Receipt> Verify(string journal, Guid snapshot, byte[] digest,
        params Expected[] expected)
    {
        if (snapshot == Guid.Empty || digest.Length != 32 || expected.Length is < 1 or > 2 ||
            expected.Any(item => !Enum.IsDefined(item.Kind) || item.Index is < 0 or > 1) ||
            expected.Select(item => item.Kind).Distinct().Count() != expected.Length)
            throw new InvalidOperationException("The owned lab receipt scope is invalid.");

        string sha = Convert.ToHexStringLower(digest);
        var intents = Directory.EnumerateFiles(journal, "*.intent.json").Take(expected.Length + 1).ToArray();
        var acknowledgements = Directory.EnumerateFiles(journal, "*.accepted.json").Take(expected.Length + 1).ToArray();
        if (intents.Length != expected.Length || acknowledgements.Length != expected.Length)
            throw new InvalidOperationException("The owned lab requires exactly the expected receipt pairs.");

        var byKind = new Dictionary<Kind, Receipt>();
        var indexes = new HashSet<int>();
        var reviews = new HashSet<string>(StringComparer.Ordinal);
        foreach (string intentPath in intents)
        {
            var (first, firstHash) = Read(intentPath);
            if (!Bound(first, false) || !indexes.Add(first.Index) || !reviews.Add(first.ReviewId))
                throw new InvalidOperationException("The intent does not belong to a unique owned target.");

            string stem = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(
                FormattableString.Invariant($"sr-restore-request-v1:{snapshot:N}:{sha}:{first.Index}"))));
            if (Path.GetFileName(intentPath) != stem + ".intent.json")
                throw new InvalidOperationException("The receipt filename is not bound to the captured target.");
            string? acceptedPath = acknowledgements.SingleOrDefault(path => Path.GetFileName(path) == stem + ".accepted.json");
            if (acceptedPath is null)
                throw new InvalidOperationException("The corresponding acknowledgement is missing.");
            var (second, secondHash) = Read(acceptedPath);
            if (!Bound(second, true) || first.Kind != second.Kind || first.Index != second.Index ||
                first.ReviewId != second.ReviewId || second.RecordedAt < first.RecordedAt ||
                !byKind.TryAdd(first.Kind, new(first.Kind, first.Index, first.ReviewId, firstHash, secondHash)))
                throw new InvalidOperationException("The owned request does not match its acknowledgement.");
        }

        var result = new List<Receipt>(expected.Length);
        foreach (var item in expected)
        {
            if (!byKind.TryGetValue(item.Kind, out var actual) || (item.Index is { } index && actual.Index != index))
                throw new InvalidOperationException("The lab receipt is not for the expected target kind and index.");
            result.Add(actual);
        }
        return result.AsReadOnly();

        bool Bound(Frame frame, bool isAcknowledged) =>
            frame.Version == 1 && frame.SnapshotId == snapshot && frame.SourceSha256 == sha &&
            frame.Index is 0 or 1 && Enum.IsDefined(frame.Kind) && frame.Acknowledged == isAcknowledged &&
            frame.RecordedAt != default && frame.RecordedAt.Offset == TimeSpan.Zero &&
            frame.ReviewId is { Length: 64 } && frame.ReviewId.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

    private static (Frame, string) Read(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Directory)) != 0)
            throw new IOException("The owned lab receipt is not an ordinary file.");
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is < 1 or > 4096) throw new IOException("The owned lab receipt is not a bounded frame.");
        byte[] bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new IOException("The owned lab receipt changed while checking it.");
        var frame = JsonSerializer.Deserialize<Frame>(bytes, Json) ??
            throw new JsonException("The owned lab receipt has no frame.");
        return (frame, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }
}
