using SessionRecovery.Core;

/// <summary>The counts the Insights panel shows are pure, so they are proved here.</summary>
internal static class InsightsContracts
{
    internal static void Run(Action<bool, string> check)
    {
        LocalCaptureTarget App(string path, string? tabs = null) =>
            new(LocalCaptureTargetKind.Application, path)
            { Context = tabs is null ? null : new AppContextData(null, false, 2, tabs, 0) };

        var counts = Insights.Count([
            ([App(@"C:\Apps\Editor.exe", "0\thttps://news.example/a\n1\thttps://news.example/b"),
              new LocalCaptureTarget(LocalCaptureTargetKind.Folder, @"C:\Work")], 100L),
            ([App(@"C:\Apps\EDITOR.EXE"), App(@"C:\Apps\Editor.exe")], 50L)
        ], [
            new DesktopAnnotation(false, "", "first note"),
            new DesktopAnnotation(true, "", ""),
            new DesktopAnnotation(false, "workspace", "second note")
        ]);

        check(counts.Apps == 1, "the same application in two captures counts once, whatever the case");
        check(counts.Sites == 1, "the same site from two tabs counts once");
        check(counts.Notes == 2, "only annotations that carry a note are counted");
        check(counts.Bytes == 150, "the stored bytes are summed");

        check(Insights.Count([], []).Equals(new InsightsCounts(0, 0, 0, 0)), "nothing stored counts as zero");
        check(Insights.Count([([App(@"C:\Browser\chrome.exe", "0\tnot a url")], 10L)], []).Sites == 0,
            "a tab entry that is not a URL adds no site");
        check(Insights.Count([([App(@"C:\Browser\chrome.exe", "0\thttps://BÜCHER.example/x")], 1L)], []).Sites == 1,
            "an international host counts as one site");
    }
}
