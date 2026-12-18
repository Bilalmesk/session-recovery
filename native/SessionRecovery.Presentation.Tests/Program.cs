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
Check(all[0].ReadableContents == (2, 2, 2) && all[^1].ReadableContents is null,
    "selected snapshot exposes real structured counts, not fake zero for damaged capture");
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
var grouped = await timeline.StudioFilterAsync("", StudioFilter.All, default);
Check(timeline.ReadableCount == 2 && timeline.AttentionCount == 2 &&
    timeline.MostRecentReadable == all[0], "Studio overview reports readable and attention separately");
Check(grouped[0].StartsDay && !grouped[1].StartsDay && grouped[2].StartsDay && grouped[3].StartsDay,
    "Studio headings follow visible UTC days without creating extra selectable rows");
var reviewFilterResults = await timeline.StudioFilterAsync("", StudioFilter.NeedsAttention, default);
Check(reviewFilterResults.Count == 2 && reviewFilterResults[0].Row == all[1] &&
    reviewFilterResults[0].StartsDay && reviewFilterResults[1].Row == all[3],
    "attention filter includes warning and damaged captures with visible day headings");
Check((await timeline.StudioFilterAsync("notebook", StudioFilter.Readable, default)).Count == 0 &&
    (await timeline.StudioFilterAsync("notebook", StudioFilter.NeedsAttention, default)).Single().Row == all[1],
    "query and status filters intersect without changing snapshot identity");
var stressLarge = await Timeline.LoadSamplesAsync(en, true, stressSize: 10000);
var large = await stressLarge.StudioFilterAsync("", StudioFilter.All, default);
var largeSelected = await stressLarge.StudioFilterAsync("Timetable", StudioFilter.Readable, default);
Check(large.Count == 10000 && largeSelected.Count == 2500 && largeSelected[0].Row == large[0].Row &&
    large.Count(row => row.StartsDay) == 3 && largeSelected.Count(row => row.StartsDay) == 1,
    "10k ordered presentation entries stay flat, with correct filtering, headings and identities");
using var cancellation = new CancellationTokenSource();
cancellation.Cancel();
try
{
    await stress.StudioFilterAsync("Atlas", StudioFilter.All, cancellation.Token);
    throw new InvalidOperationException("cancelled request returned results");
}
catch (OperationCanceledException) { Console.WriteLine("PASS cancelled search"); }
Check(before == Fingerprints(), "fixture names and bytes unchanged");

var workflow = new ReviewWorkflow(en);
var preview = await workflow.InspectAsync(all[0], browsers: true, positions: true, default);
Check(preview.Available && preview.Items.Count == 7 && preview.Items[0].Label == "Studio" &&
    preview.Items.Any(item => item.Kind == "Remote session" && item.Label == "RDP"),
    "selected snapshot projects all categories; unsaved-work hint gets priority");
Check(preview.Trust.Contains("unconfirmed") && preview.Options.Contains("Captured displays: 1") &&
    preview.Items.Any(item => item.Details.Contains("Saved window position")),
    "trust warning, display count and window positioning use real projection");
var reviewed = await workflow.InspectAsync(all[0], browsers: false, positions: false, default);
Check(reviewed.Available && reviewed.Items.Count == 6 && reviewed.Items.All(item =>
    item.Kind != "Browser" && !item.Details.Contains("Saved window position")),
    "review choices remove browsers and placement without changing capture");
string spoken = string.Join(" ", preview.Items.Select(item => item.AccessibleName));
Check(!spoken.Contains("example.invalid") && !spoken.Contains("--synthetic-private-argument"),
    "review accessibility names contain no URL, host or process arguments");
var choosing = await workflow.InspectAsync(all[0], true, true, default, AppReviewScope.NewPreview);
Check(choosing.Items.Count(r => r.Choice.Visible) == 2 &&
    choosing.Items.All(r => r.Choice.Skip == false) &&
    choosing.Items[0].Choice.AutomationId == "SkipReviewApp1" &&
    choosing.Items[0].Choice.AccessibleName.Contains("Studio"),
    "only apps have skip controls; source index survives unsaved-first display order");
choosing.Items[0].Choice.Skip = true;
var omitStudio = AppReviewScope.Review(choosing.Items);
choosing.Items[0].Choice.Skip = false;
var withoutStudio = await workflow.InspectAsync(all[0], false, false, default, omitStudio);
Check(withoutStudio.Items.Count == 5 && withoutStudio.Items[0].Label == "Calendar" &&
    withoutStudio.Items.All(r => !r.Choice.Visible && r.Label != "Studio" && r.Kind != "Browser") &&
    withoutStudio.Options.Contains("Apps skipped: 1") && withoutStudio.Trust == preview.Trust,
    "captured exclusions are immutable and combine with browser and position choices");
var back = await workflow.InspectAsync(all[0], true, true, default, omitStudio.BackToPreview());
Check(back.Items[0].Choice.Skip == true && back.Items.Skip(1).All(r => r.Choice.Skip == false),
    "Back restores only the app that was skipped");
back.Items[0].Choice.Skip = false;
Check((await workflow.InspectAsync(all[0], true, true, default, AppReviewScope.Review(back.Items))).Items.Count == 7 &&
    (await workflow.InspectAsync(all[0], true, true, default, AppReviewScope.NewPreview)).Items.All(r => r.Choice.Skip == false),
    "re-include works and a fresh preview does not inherit skip state");
var unavailable = await workflow.InspectAsync(all[^1], true, true, default);
Check(!unavailable.Available && unavailable.Items.Count == 0 &&
    unavailable.Message.Contains("not available"), "damaged capture has no reviewable items");
Check(workflow.PauseMessage(SamplePause.Active).Contains("can still be reviewed") &&
    workflow.PauseMessage(SamplePause.Expired).Contains("expired") &&
    workflow.PauseMessage(SamplePause.Invalid).Contains("Could not verify") &&
    workflow.PauseMessage(SamplePause.None) == "", "pause states are independent of access to saved snapshots");
var arWorkflow = new ReviewWorkflow(CultureInfo.GetCultureInfo("ar-MA"));
var arReview = await arWorkflow.InspectAsync(localized[0], false, false, default);
Check(arReview.Trust.Contains("غير مؤكَّدين") && arReview.Items[0].Kind == "تطبيق" &&
    arReview.Options.Contains("مستبعدة"), "Arabic trust, options and target labels");
try
{
    await workflow.InspectAsync(all[0], true, true, cancellation.Token);
    throw new InvalidOperationException("cancelled review returned results");
}
catch (OperationCanceledException) { Console.WriteLine("PASS cancelled review"); }

using (var fixture = new ScratchCopies())
{
    string source = Path.Combine(AppContext.BaseDirectory, "Samples", "session-20261213-161500.json");
    string copy = Path.Combine(fixture.DirectoryPath, Path.GetFileName(source));
    File.Copy(source, copy);
    var readingCopies = new ReviewWorkflow(fixture.DirectoryPath, en);
    Check((await readingCopies.InspectAsync(all[0], true, true, default)).Available,
        "identical bytes remain reviewable after copying a synthetic snapshot");
    File.AppendAllText(copy, '\n'.ToString());
    var changed = await readingCopies.InspectAsync(all[0], true, true, default, omitStudio);
    Check(changed.Status == SessionRecovery.Core.PreviewStatus.SourceChanged && changed.Items.Count == 0,
        "source replacement cannot reuse review metadata from the older selection");
    File.Delete(copy);
    var missing = await readingCopies.InspectAsync(all[0], true, true, default);
    Check(missing.Status == SessionRecovery.Core.PreviewStatus.SourceUnavailable && missing.Items.Count == 0,
        "missing snapshot cannot produce review items");
}
Check(before == Fingerprints(), "review left original sample bytes unchanged");
await SelectedFileContracts.RunAsync(Check);

sealed class ScratchCopies : IDisposable
{
    internal string DirectoryPath { get; } = Directory.CreateTempSubdirectory("sr-review-contract-").FullName;
    public void Dispose() => Directory.Delete(DirectoryPath, recursive: true);
}
