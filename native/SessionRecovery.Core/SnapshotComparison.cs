using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SessionRecovery.Core;

public readonly record struct CapturedItemChanges(int Added, int Removed);

/// <summary>Distinct recorded identities; null means unavailable, not zero changes.</summary>
public sealed record CapturedSnapshotChanges(CapturedItemChanges? Applications, CapturedItemChanges? Folders,
    CapturedItemChanges? BrowserTabs, CapturedItemChanges? WorkspaceFolders);

public static class SnapshotComparison
{
    /// <summary>
    /// Compare two already-loaded exact previews, older reference to newer capture.
    /// No reads, authority decision, or inference about running applications or tabs.
    /// </summary>
    public static CapturedSnapshotChanges Compare(RestorePreview reference, RestorePreview current,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(current);
        token.ThrowIfCancellationRequested();
        return SnapshotComparisonProjection.Compare(reference.Comparison, current.Comparison, token);
    }
}

internal sealed class SnapshotComparisonProjection
{
    private const int MaxEntries = 10_000;
    private const int MaxFields = 128;
    private const int MaxIdentityChars = 8_192;
    private const int MaxWindowsComponentChars = 255;
    private const int MaxCategoryChars = 1_048_576;
    private static readonly Lazy<byte[]> ProcessKey = new(() => RandomNumberGenerator.GetBytes(32));

    private enum Category { Apps, Folders, Tabs, Workspaces }

    private readonly Guid installation;
    private readonly DateTimeOffset capturedAt;
    private readonly HashSet<string>? apps, folders, tabs, workspaceFolders;

    private SnapshotComparisonProjection(JsonElement root, Guid installation, DateTimeOffset capturedAt,
        CancellationToken token)
    {
        (this.installation, this.capturedAt) = (installation, capturedAt);
        apps = Capture(root, Category.Apps, token);
        folders = Capture(root, Category.Folders, token);
        tabs = Capture(root, Category.Tabs, token);
        workspaceFolders = Capture(root, Category.Workspaces, token);
    }

    internal static SnapshotComparisonProjection? Project(JsonElement root, Guid installation,
        DateTimeOffset capturedAt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        JsonElement timestamp = SnapshotProjection.Get(root, "capturedAt");
        if (SnapshotProjection.Text(timestamp) is not { Length: >= 20 and <= 40 } text || text[16] != ':')
            return null;

        // Legacy preview parsing accepts timestamps that assume the machine's
        // local offset. Comparison requires an explicit, unambiguous instant.
        bool numericOffset = text.Length >= 25 && text[^6] is '+' or '-' && text[^3] == ':' &&
            char.IsAsciiDigit(text[^5]) && char.IsAsciiDigit(text[^4]) &&
            char.IsAsciiDigit(text[^2]) && char.IsAsciiDigit(text[^1]) &&
            !text.EndsWith("-00:00", StringComparison.Ordinal);
        if ((!text.EndsWith('Z') && !numericOffset) ||
            !timestamp.TryGetDateTimeOffset(out var explicitInstant) || explicitInstant != capturedAt)
            return null;

        return new(root, installation, explicitInstant, token);
    }

    internal static CapturedSnapshotChanges Compare(SnapshotComparisonProjection? older,
        SnapshotComparisonProjection? newer, CancellationToken token)
    {
        if (older is null || newer is null || older.installation == Guid.Empty ||
            older.installation != newer.installation || older.capturedAt >= newer.capturedAt)
            return new(null, null, null, null);

        CapturedItemChanges? Difference(HashSet<string>? reference, HashSet<string>? current)
        {
            if (reference is null || current is null) return null;
            int CountAbsent(HashSet<string> source, HashSet<string> counterpart)
            {
                int count = 0;
                foreach (string key in source)
                {
                    token.ThrowIfCancellationRequested();
                    if (!counterpart.Contains(key)) count++;
                }
                return count;
            }
            return new(CountAbsent(current, reference), CountAbsent(reference, current));
        }

        var result = new CapturedSnapshotChanges(Difference(older.apps, newer.apps), Difference(older.folders, newer.folders),
            Difference(older.tabs, newer.tabs), Difference(older.workspaceFolders, newer.workspaceFolders));
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static HashSet<string>? Capture(JsonElement root, Category category, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int visited = 0, characters = 0;
        var keys = new HashSet<string>(StringComparer.Ordinal);

        IEnumerable<JsonElement> Items(JsonElement collection)
        {
            if (collection.ValueKind != JsonValueKind.Array) throw new JsonException();
            foreach (var item in collection.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if (++visited > MaxEntries) throw new JsonException();
                yield return item;
            }
        }

        // Reject multiple spellings of any identity-bearing field. Values of
        // unrelated properties (profile names, app arguments, etc.) are not read.
        JsonElement Field(JsonElement obj, string name)
        {
            if (obj.ValueKind != JsonValueKind.Object) throw new JsonException();
            int fields = 0;
            JsonElement match = default;
            foreach (var property in obj.EnumerateObject())
            {
                token.ThrowIfCancellationRequested();
                if (++fields > MaxFields) throw new JsonException();
                if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                if (match.ValueKind != JsonValueKind.Undefined) throw new JsonException();
                match = property.Value;
            }
            return match;
        }

        void Add(JsonElement raw)
        {
            token.ThrowIfCancellationRequested();
            if (raw.ValueKind != JsonValueKind.String || raw.GetString() is not { Length: > 0 and <= MaxIdentityChars } identity ||
                string.IsNullOrWhiteSpace(identity) || identity.Any(char.IsControl) ||
                (category == Category.Tabs ? !IsLiteralUrl(identity) : !IsWindowsPath(identity, category == Category.Apps)))
                throw new JsonException();
            characters += identity.Length;
            if (characters > MaxCategoryChars) throw new JsonException();

            // Keyed for this process only, so neither literal values nor reusable
            // digests leave this projection. Never use a URI's normalized output.
            byte[] bytes = Encoding.UTF8.GetBytes(identity);
            try { _ = keys.Add(Convert.ToHexString(HMACSHA256.HashData(ProcessKey.Value, bytes))); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }

        try
        {
            switch (category)
            {
                case Category.Apps:
                    foreach (var app in Items(Field(root, "apps"))) Add(Field(app, "exe"));
                    break;
                case Category.Folders:
                    foreach (var folder in Items(Field(root, "explorer"))) Add(folder);
                    break;
                case Category.Tabs:
                    foreach (var browser in Items(Field(root, "browsers")))
                        foreach (var profile in Items(Field(browser, "profiles")))
                            foreach (var tab in Items(Field(profile, "tabs"))) Add(Field(tab, "url"));
                    break;
                case Category.Workspaces:
                    foreach (var workspace in Items(Field(root, "devWorkspaces")))
                        foreach (var folder in Items(Field(workspace, "folders"))) Add(folder);
                    break;
            }
            token.ThrowIfCancellationRequested();
            return keys;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            // Unknown or incomplete is not a valid empty category.
            return null;
        }
    }

    private static bool IsLiteralUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.IsWellFormedOriginalString();

    private static bool IsWindowsPath(ReadOnlySpan<char> value, bool executable)
    {
        static bool Separator(char ch) => ch is '\\' or '/';
        if (value.IndexOfAny("<>\"|?*") >= 0) return false;
        ReadOnlySpan<char> remainder;
        if (value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && Separator(value[2]))
        {
            remainder = value[3..];
        }
        else
        {
            // Only conventional UNC server/share names. No device namespaces,
            // single-rooted paths, DNS queries, or canonicalization.
            if (!value.StartsWith(@"\\", StringComparison.Ordinal) || value.Contains(':')) return false;
            var unc = value[2..];
            int endServer = unc.IndexOf('\\');
            if (endServer <= 0 || !IsConventionalServer(unc[..endServer])) return false;
            var fromShare = unc[(endServer + 1)..];
            int endShare = fromShare.IndexOf('\\');
            var share = endShare < 0 ? fromShare : fromShare[..endShare];
            if (!IsOrdinaryWindowsSegment(share) || share.IndexOfAny("/[]+,=;") >= 0 ||
                share.Equals("PIPE", StringComparison.OrdinalIgnoreCase) ||
                share.Equals("MAILSLOT", StringComparison.OrdinalIgnoreCase) ||
                share.Equals("IPC$", StringComparison.OrdinalIgnoreCase))
                return false;
            remainder = endShare < 0 ? [] : fromShare[(endShare + 1)..];
        }

        if (remainder.Contains(':')) return false; // No alternate data streams.
        while (!remainder.IsEmpty)
        {
            int endSegment = remainder.IndexOfAny('\\', '/');
            if (!IsOrdinaryWindowsSegment(endSegment < 0 ? remainder : remainder[..endSegment])) return false;
            if (endSegment < 0) return true;
            remainder = remainder[(endSegment + 1)..];
        }
        return !executable; // Directory roots and a final separator are not app targets.
    }

    private static bool IsConventionalServer(ReadOnlySpan<char> server)
    {
        if (server.Length is < 1 or > 253) return false;
        while (true)
        {
            int dot = server.IndexOf('.');
            var label = dot < 0 ? server : server[..dot];
            if (label.Length is < 1 or > 63 ||
                !char.IsAsciiLetterOrDigit(label[0]) || !char.IsAsciiLetterOrDigit(label[^1]))
                return false;
            foreach (char ch in label)
                if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_')) return false;
            if (dot < 0) return true;
            server = server[(dot + 1)..];
        }
    }

    private static bool IsOrdinaryWindowsSegment(ReadOnlySpan<char> segment)
    {
        const StringComparison ignoreCase = StringComparison.OrdinalIgnoreCase;
        if (segment.Length is < 1 or > MaxWindowsComponentChars || segment[^1] is ' ' or '.') return false;
        // DOS device names stay reserved when followed by an extension.
        int dot = segment.IndexOf('.');
        var stem = (dot < 0 ? segment : segment[..dot]).TrimEnd(' ');
        if (stem.Equals("CON", ignoreCase) || stem.Equals("PRN", ignoreCase) ||
            stem.Equals("AUX", ignoreCase) || stem.Equals("NUL", ignoreCase) ||
            stem.Equals("CONIN$", ignoreCase) || stem.Equals("CONOUT$", ignoreCase) ||
            stem.Equals("CLOCK$", ignoreCase))
            return false;
        return stem.Length != 4 ||
            !(stem.StartsWith("COM", ignoreCase) || stem.StartsWith("LPT", ignoreCase)) ||
            stem[3] is not (>= '0' and <= '9' or '¹' or '²' or '³');
    }
}
