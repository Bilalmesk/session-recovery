using System.Globalization;
using System.Text.Json;

namespace SessionRecovery.Core;

internal static class SnapshotProjection
{
    internal static SnapshotSummary Build(string name, string sha, JsonElement root, Guid? installationId,
        DateTimeOffset now, CancellationToken token, bool indexContent = true)
    {
        SnapshotSummary Reject(SnapshotStatus status, SnapshotIssue issue) => new(name, sha, status, [issue]);
        if (root.ValueKind != JsonValueKind.Object)
            return Reject(SnapshotStatus.Corrupt, SnapshotIssue.InvalidJson);

        // PowerShell property access ignores case. Never prefer one of two
        // conflicting identifiers, import flags or timestamps.
        RejectAliases(root);
        JsonElement stamp = Get(root, "capturedAt");
        string? time = Text(stamp);
        if (string.IsNullOrWhiteSpace(time))
            return Reject(SnapshotStatus.Corrupt, SnapshotIssue.MissingCapturedAt);
        if (!DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
            return Reject(SnapshotStatus.Corrupt, SnapshotIssue.InvalidCapturedAt);

        var issues = new HashSet<SnapshotIssue>();
        if (at - now > TimeSpan.FromMinutes(5)) issues.Add(SnapshotIssue.FutureCapturedAt);
        var schema = Get(root, "schemaVersion");
        if (schema.ValueKind == JsonValueKind.Undefined) issues.Add(SnapshotIssue.MissingSchemaVersion);
        else if (!MatchesNumber(schema, 1)) return Reject(SnapshotStatus.Unsupported, SnapshotIssue.UnsupportedSchema);
        if (string.IsNullOrWhiteSpace(Text(Get(root, "stateHash"))))
            issues.Add(SnapshotIssue.MissingStateHash);

        var terms = new List<string>();
        void Index(JsonElement field)
        {
            if (indexContent && Text(field) is { Length: > 0 } value) terms.Add(value);
        }

        IEnumerable<JsonElement> Entries(JsonElement collection, SnapshotIssue? missing = null)
        {
            switch (collection.ValueKind)
            {
                case JsonValueKind.Null or JsonValueKind.Undefined:
                    if (missing is { } issue) issues.Add(issue);
                    yield break;
                case JsonValueKind.Array:
                    foreach (var item in collection.EnumerateArray())
                    {
                        token.ThrowIfCancellationRequested();
                        yield return item;
                    }
                    yield break;
                default:
                    // Old PowerShell pipelines occasionally unwrap a singleton.
                    issues.Add(SnapshotIssue.InvalidCollection);
                    yield return collection;
                    yield break;
            }
        }

        int apps = 0, folders = 0, browsers = 0, tabs = 0, documents = 0;
        foreach (var app in Entries(Get(root, "apps"), SnapshotIssue.MissingApps))
        {
            apps++;
            var exe = Get(app, "exe");
            if (string.IsNullOrWhiteSpace(Text(exe))) issues.Add(SnapshotIssue.AppWithoutExe);
            Index(Get(app, "name"));
            Index(exe);
            var docs = Get(app, "documents");
            if (docs.ValueKind == JsonValueKind.Array) documents += docs.GetArrayLength();
            else if (docs.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                issues.Add(SnapshotIssue.InvalidDocuments);
        }
        foreach (var folder in Entries(Get(root, "explorer"), SnapshotIssue.MissingExplorer))
        {
            folders++;
            Index(folder);
        }
        foreach (var browser in Entries(Get(root, "browsers"), SnapshotIssue.MissingBrowsers))
        {
            browsers++;
            Index(Get(browser, "name"));
            foreach (var profile in Entries(Get(browser, "profiles"), SnapshotIssue.ProfileWithoutTabs))
            {
                Index(Get(profile, "displayName"));
                foreach (var tab in Entries(Get(profile, "tabs"), SnapshotIssue.ProfileWithoutTabs))
                {
                    tabs++;
                    Index(Get(tab, "title"));
                    Index(Get(tab, "url"));
                }
            }
        }
        var stats = Get(root, "stats");
        void CheckStat(string key, int actual)
        {
            var value = Get(stats, key);
            if (value.ValueKind != JsonValueKind.Undefined && !MatchesNumber(value, actual))
                issues.Add(SnapshotIssue.StatsMismatch);
        }

        CheckStat("apps", apps);
        CheckStat("folders", folders);
        CheckStat("browsers", browsers);
        CheckStat("tabs", tabs);

        // An ID only identifies the source installation, not authenticity. An
        // imported snapshot stays untrusted even with the current installation ID.
        var provenance = Get(root, "provenance");
        if (provenance.ValueKind == JsonValueKind.Object) RejectAliases(provenance);
        bool local = installationId is { } id && id != Guid.Empty
            && Get(root, "imported").ValueKind is JsonValueKind.Undefined or JsonValueKind.False
            && string.Equals(id.ToString("D"), Text(Get(provenance, "installationId")), StringComparison.OrdinalIgnoreCase);

        bool comparable = local && issues.Count == 0;
        return new SnapshotSummary(name, sha, issues.Count == 0 ? SnapshotStatus.Verified : SnapshotStatus.Warning,
            issues.ToArray(), at, new SnapshotCounts(apps, folders, browsers, tabs, documents),
            !comparable, terms.ToArray(), comparable ? ExplicitComparisonInstant(stamp, time, at) : null);
    }

    private static DateTimeOffset? ExplicitComparisonInstant(JsonElement stamp, string text, DateTimeOffset previewInstant)
    {
        // Legacy preview may assume the machine's local offset. Comparison
        // labels, ordering and exact reads share this explicit-instant rule.
        if (text.Length is < 20 or > 40 || text[16] != ':') return null;
        bool numericOffset = text.Length >= 25 && text[^6] is '+' or '-' && text[^3] == ':' &&
            char.IsAsciiDigit(text[^5]) && char.IsAsciiDigit(text[^4]) &&
            char.IsAsciiDigit(text[^2]) && char.IsAsciiDigit(text[^1]) &&
            !text.EndsWith("-00:00", StringComparison.Ordinal);
        return (text.EndsWith('Z') || numericOffset) &&
            stamp.TryGetDateTimeOffset(out var exact) && exact == previewInstant ? exact.ToUniversalTime() : null;
    }

    internal static void RejectAliases(JsonElement value)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in value.EnumerateObject())
            if (!names.Add(property.Name)) throw new JsonException();
    }

    internal static string? Text(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool MatchesNumber(JsonElement value, int expected) => value.ValueKind switch
    {
        JsonValueKind.Number => value.TryGetInt32(out var count) && count == expected,
        JsonValueKind.String => int.TryParse(value.GetString(), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var n) && n == expected,
        _ => false
    };

    internal static JsonElement Get(JsonElement value, string key)
    {
        if (value.ValueKind != JsonValueKind.Object) return default;
        if (value.TryGetProperty(key, out var result)) return result;
        foreach (var member in value.EnumerateObject())
            if (string.Equals(member.Name, key, StringComparison.OrdinalIgnoreCase)) return member.Value;
        return default;
    }
}
