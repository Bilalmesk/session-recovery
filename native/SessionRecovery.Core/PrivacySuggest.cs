namespace SessionRecovery.Core;

/// <summary>
/// Which captured items look sensitive, from their names and tab hosts only. It never reads page
/// content, and it only ever suggests: nothing here writes an exclusion.
/// </summary>
public static class PrivacySuggest
{
    private static readonly string[] Terms =
    [
        "password", "vault", "authenticator", "keepass", "bitwarden", "bank", "paypal", "wallet", "mail",
        "outlook", "proton", "whatsapp", "telegram", "signal", "discord", "slack", "health", "medical",
        "facebook", "instagram"
    ];

    public static string[] Suggest(IEnumerable<LocalCaptureTarget> targets, int limit = 60)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in targets)
        {
            if (target is null || target.Kind != LocalCaptureTargetKind.Application) continue;
            var app = BrowserProfiles.Leaf(target.Path);
            if (Terms.Any(term => app.Contains(term, StringComparison.OrdinalIgnoreCase))) names.Add(app);
            if (target.Context is not { Browser: > 0 } details) continue;
            foreach (var line in details.Lines)
            {
                if (line.Split('\t') is not [_, var url] || !Uri.TryCreate(url, UriKind.Absolute, out var parsed)) continue;
                if (Terms.Any(term => parsed.IdnHost.Contains(term, StringComparison.OrdinalIgnoreCase)))
                    names.Add(parsed.IdnHost);
            }
        }
        return names.Take(limit).ToArray();
    }
}
