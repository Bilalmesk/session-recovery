using SessionRecovery.Core;

/// <summary>
/// The privacy scan looks at names and tab hosts only, and only suggests. What it suggests is pure,
/// so it is proved here; the discovery it runs on is proved by the installed run.
/// </summary>
internal static class PrivacySuggestContracts
{
    internal static void Run(Action<bool, string> check)
    {
        LocalCaptureTarget App(string path, string? tabs = null) =>
            new(LocalCaptureTargetKind.Application, path)
            { Context = tabs is null ? null : new AppContextData(null, false, 2, tabs, 0) };

        var suggested = PrivacySuggest.Suggest([
            App(@"C:\Program Files\KeePass\KeePass.exe"),
            App(@"C:\Program Files\Boring\Editor.exe"),
            App(@"C:\Program Files\Bank\Banking.exe"),
            new LocalCaptureTarget(LocalCaptureTargetKind.Folder, @"C:\Users\Me\Bank statements"),
            App(@"C:\Program Files\Browser\chrome.exe", "0\thttps://online.bank.example/login\n1\thttps://news.example/"),
            App(@"C:\Program Files\Browser\msedge.exe", "0\thttps://mail.example/inbox")
        ]);
        check(suggested.Contains("keepass.exe") && suggested.Contains("banking.exe"),
            "an application whose name looks sensitive is suggested by its executable name");
        check(!suggested.Any(name => name.Contains("editor", StringComparison.OrdinalIgnoreCase)),
            "an ordinary application is not suggested");
        check(suggested.Contains("online.bank.example") && suggested.Contains("mail.example"),
            "a tab host that looks sensitive is suggested by host");
        check(!suggested.Contains("news.example") && suggested.All(name => !name.Contains("Bank statements", StringComparison.OrdinalIgnoreCase)),
            "an ordinary site and a folder name are never suggested");
        check(suggested.Distinct(StringComparer.OrdinalIgnoreCase).Count() == suggested.Length,
            "a suggestion appears once even when several items point at it");

        var capped = PrivacySuggest.Suggest(Enumerable.Range(0, 80)
            .Select(i => App($@"C:\Apps\vault{i}\vault{i}.exe")), limit: 5);
        check(capped.Length == 5, "the suggestion list is bounded");
        check(PrivacySuggest.Suggest([]).Length == 0, "nothing captured means nothing suggested");
        check(PrivacySuggest.Suggest([App(@"C:\Browser\chrome.exe", "0\tnot a url")]).Length == 0,
            "a tab entry that is not a URL is skipped instead of guessed at");
    }
}
