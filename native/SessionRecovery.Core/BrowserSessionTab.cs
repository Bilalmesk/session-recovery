namespace SessionRecovery.Core;

internal enum BrowserSessionReadStatus { Parsed, Unsupported, Invalid, LimitExceeded }

// Deliberately not a record: the default diagnostic string must not contain URLs.
internal sealed class BrowserSessionTab(int windowOrdinal, int tabOrdinal, bool pinned, string url)
{
    public int WindowOrdinal { get; } = windowOrdinal;
    public int TabOrdinal { get; } = tabOrdinal;
    public bool Pinned { get; } = pinned;
    public string Url { get; } = url;
}

internal sealed record BrowserSessionReadResult(BrowserSessionReadStatus Status, IReadOnlyList<BrowserSessionTab> Tabs);

internal static class BrowserSessionUrl
{
    internal const int MaxUrlLength = 4096;

    public static bool TryProject(string? input, out string url)
    {
        url = "";
        if (input is null || input.Length == 0 || input.Length > MaxUrlLength) return false;
        var source = input.AsSpan();
        var cut = source.IndexOfAny('?', '#');
        if (cut >= 0) source = source[..cut];
        var pathUrl = source.ToString();
        var schemeEnd = pathUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? 8
            : pathUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? 7 : 0;
        if (schemeEnd == 0 || source.Length <= schemeEnd) return false;

        foreach (var c in source)
            if (char.IsWhiteSpace(c) || char.IsControl(c) || c is '\\' or '"' or '<' or '>') return false;
        var authority = source[schemeEnd..];
        var slash = authority.IndexOf('/');
        if (slash >= 0) authority = authority[..slash];
        if (authority.IsEmpty || authority.IndexOfAny('@', '%') >= 0)
            return false;

        if (!Uri.TryCreate(pathUrl, UriKind.Absolute, out var candidate)
            || candidate.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)
            || !string.IsNullOrEmpty(candidate.UserInfo))
            return false;
        var clean = candidate.GetLeftPart(UriPartial.Path);
        if (clean.Length > MaxUrlLength) return false;
        url = clean;
        return true;
    }
}
