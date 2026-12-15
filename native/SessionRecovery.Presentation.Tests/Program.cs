using System.Globalization;
using System.Security.Cryptography;
using SessionRecovery.Presentation;

static void Check(bool condition, string check)
{
    if (!condition) throw new InvalidOperationException(check);
    Console.WriteLine($"PASS {check}");
}

static string Fingerprints()
{
    string samples = Path.Combine(AppContext.BaseDirectory, "Samples");
    return string.Join(";", Directory.EnumerateFiles(samples).Order().Select(file =>
        Path.GetFileName(file) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))));
}

var before = Fingerprints();
var en = CultureInfo.GetCultureInfo("en-US");
var timeline = await Timeline.LoadSamplesAsync(en, false);
var all = await timeline.FilterAsync("   ", default);
Check(all.Count == 4 && timeline.Count == 4, "bundled sample files are present");
Check(all[0].Date.Contains("16:15 UTC") && all[0].Summary.Contains("Apps: 2") &&
    all[0].Summary.Contains("Tabs: 2") && all[0].Status == "Readable", "capture order and readable counts");
Check(all[0].Detail.Contains("Origin unconfirmed") && all[1].Status == "Check details",
    "unknown origin never implies trust; warning remains visible");
Check(all[^1].Status == "Damaged" && !all[^1].Summary.Contains("Apps: 0"),
    "unreadable is not an empty desktop");
Check((await timeline.FilterAsync("TIMETABLE", default)).Single() == all[0], "search hidden terms, keep row identity");
Check((await timeline.FilterAsync(" 2026-12-13 ", default)).Count == 2, "ISO date search");
Check((await timeline.FilterAsync("ملاحظات", default)).Single() == all[1], "Arabic folder search");
Check((await timeline.FilterAsync("Zebra", default)).Count == 0, "empty search result");
Check(!string.Join(" ", all.Select(x => x.AccessibleName + x.Detail)).Contains("example.invalid"),
    "accessibility labels contain no raw URLs");
var ar = await Timeline.LoadSamplesAsync(CultureInfo.GetCultureInfo("ar-MA"), false);
var localized = await ar.FilterAsync("2026-12-13", default);
Check(localized.Count == 2 && localized[0].Summary.Contains("التطبيقات") && localized[1].Detail.Contains("التنبيهات"),
    "Arabic labels, counts and ISO date search");
var stress = await Timeline.LoadSamplesAsync(en, true);
var rows = await stress.FilterAsync("", default);
Check(rows.Count == 2000 && rows.Distinct().Count() == 2000 &&
    (await stress.FilterAsync("Notebook", default)).Count == 500, "distinct rows for virtualized stress view");
using var cancellation = new CancellationTokenSource();
cancellation.Cancel();
try
{
    await stress.FilterAsync("Atlas", cancellation.Token);
    throw new InvalidOperationException("cancelled request returned results");
}
catch (OperationCanceledException) { Console.WriteLine("PASS cancelled search"); }
Check(before == Fingerprints(), "fixture names and bytes unchanged");
