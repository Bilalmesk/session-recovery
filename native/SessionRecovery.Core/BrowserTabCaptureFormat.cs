using System.Text.Json;
using System.Text.Json.Serialization;

namespace SessionRecovery.Core;

// One shared payload policy for publishing and reviewing, not a browser reader
// or an identity/admission mechanism.
internal sealed record ProtectedBrowserTab(int Window, int Tab, bool Pinned, string? Url);

internal static class BrowserTabCaptureFormat
{
    internal const string ProtectedPurpose = "SessionRecovery.Preview.BrowserTabs.v1";
    internal const int MaxBytes = 2 * 1024 * 1024;
    private const int MaxTabs = 256;

    internal static readonly JsonSerializerOptions Json = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            AllowDuplicateProperties = false,
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            MaxDepth = 8
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    internal static BrowserTabChoice[]? ProjectRetained(ProtectedBrowserTab?[]? tabs, CancellationToken token)
    {
        if (tabs is not { Length: <= MaxTabs }) return null;
        var rows = new BrowserTabChoice[tabs.Length];
        var coordinates = new HashSet<(int Window, int Tab)>();
        for (int i = 0; i < tabs.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (tabs[i] is not { Window: >= 1 and <= 128, Tab: >= 1 and <= 4096, Url: { } location } tab ||
                !coordinates.Add((tab.Window, tab.Tab)) || !BrowserSessionUrl.TryProject(location, out var projected) ||
                !string.Equals(location, projected, StringComparison.Ordinal))
                return null; // Never repair, redact again, or return a partial record.
            rows[i] = new(tab.Window, tab.Tab, tab.Pinned, projected);
        }
        return rows;
    }

    internal static bool SameChoice(BrowserTabChoice a, BrowserTabChoice b) =>
        a.Window == b.Window && a.Tab == b.Tab && a.Pinned == b.Pinned &&
        string.Equals(a.ExactUrlForReview(), b.ExactUrlForReview(), StringComparison.Ordinal);
}
