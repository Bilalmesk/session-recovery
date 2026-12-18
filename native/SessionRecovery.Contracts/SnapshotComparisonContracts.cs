using System.Text.Json;
using SessionRecovery.Core;

internal static class SnapshotComparisonContracts
{
    internal static async Task RunAsync(string scratch, Action<bool, string> check)
    {
        var folder = Path.Combine(scratch, "compare-synthetic");
        Directory.CreateDirectory(folder);
        var now = new DateTimeOffset(2026, 5, 3, 18, 0, 0, TimeSpan.Zero);
        Guid installation = Guid.Parse("8fde076e-1124-411a-bd87-cf29d11a18d1");
        Guid otherInstallation = Guid.Parse("4b32903a-33f7-47e6-834c-2e45ef513578");
        string rootApp = @"C:\FixtureSecret\First\writer.exe", replacementApp = @"D:\FixtureNew\writer.exe";
        string stableApp = @"C:\Tools\terminal.exe", baseTab = "https://fixture.invalid/view/Case?synthetic=private";
        string lowerTab = "https://fixture.invalid/view/case?synthetic=private";
        string stableTab = "about:blank";
        string oldFolder = @"C:\FixturePrivate\same", newFolder = @"D:\Synthetic\same";
        string devOld = @"C:\SourcePrivate\same", devNew = @"D:\OtherSource\same";
        void Save(string id, int minute, string[] apps, string[] folders, string[] tabs, string[]? dev,
            Guid? owner = null, bool imported = false, bool malformedFolder = false, bool ambiguousApp = false, bool splitProfiles = false, string? capturedStamp = null)
        {
            var snapshot = new Dictionary<string, object?>
            {
                ["capturedAt"] = capturedStamp ?? now.AddMinutes(minute).ToString("O"), ["schemaVersion"] = 1, ["stateHash"] = "synthetic-legacy",
                ["provenance"] = new { installationId = owner ?? installation }, ["imported"] = imported,
                ["apps"] = apps.Select(exe => ambiguousApp
                    ? new Dictionary<string, object?> { ["exe"] = exe, ["EXE"] = replacementApp }
                    : new Dictionary<string, object?> { ["exe"] = exe, ["displayName"] = "Writer",
                        ["args"] = new[] { "NOT-A-COMPARISON-INPUT" } }).ToArray(),
                ["explorer"] = malformedFolder ? new object?[] { oldFolder, null } : folders,
                ["browsers"] = new[] { new { profiles = (splitProfiles ? new[] { tabs.Take(1), tabs.AsEnumerable() } : [tabs])
                    .Select(values => new { displayName = "NOT-A-PROFILE-IDENTITY",
                        tabs = values.Select(url => new { url }).ToArray() }).ToArray() } },
            };
            if (dev is not null) snapshot["devWorkspaces"] = new[] { new { folders = dev } };
            File.WriteAllText(Path.Combine(folder, "session-" + id + ".json"), JsonSerializer.Serialize(snapshot));
        }
        Save("reference", -30, [rootApp, stableApp, rootApp], [oldFolder, oldFolder], [baseTab, stableTab, baseTab], [devOld, devOld]);
        Save("current", -20, [stableApp, replacementApp, replacementApp], [newFolder], [stableTab, lowerTab], [devNew]);
        Save("unchanged", -10, [stableApp, rootApp], [oldFolder], [stableTab, baseTab], [devOld], splitProfiles: true);
        Save("partial", -9, [replacementApp], [], [], null, malformedFolder: true, ambiguousApp: true);
        Save("imported", -8, [], [], [], [], imported: true);
        Save("foreign", -7, [], [], [], [], owner: otherInstallation);
        Save("old-empty", -6, [], [], [], []);
        Save("new-empty", -5, [], [], [], []);
        Save("replacement", -4, [], [], [], []);
        Save("bounded", -3, Enumerable.Repeat(stableApp, 10_001).ToArray(), [], [], []);
        Save("invalid-identities", -2, ["writer.exe"], [new string('x', 8_193)], ["not-an-absolute-link"], []);
        Save("without-offset", -12, [], [], [], [], capturedStamp: "2026-05-03T17:48:00");
        Save("utc-marker", -3, [], [], [], [], capturedStamp: "2026-05-03T17:57:00Z");
        Save("same-instant-offset", -3, [], [], [], [], capturedStamp: "2026-05-03T20:57:00+03:00");
        Save("ordered-negative-offset", -2, [], [], [], [], capturedStamp: "2026-05-03T13:58:00-04:00");
        Save("unknown-offset", -1, [], [], [], [], capturedStamp: "2026-05-03T17:59:00-00:00");
        string[] malformedPaths = [
            @"C:\Folder\file.exe:stream", @"C:\Folder\quo""te", @"C:\Folder\pipe|x",
            @"C:\Folder\less<greater>", @"C:\Folder\wild*card", @"C:\Folder\quest?mark",
            @"C:\Folder\bad.\file.exe", @"C:\Folder\bad \file.exe", @"C:\Folder\last. ",
            @"C:\Folder\..\file", @"C:\Folder\.\file", @"C:\Folder\\file",
            @"\\?\C:\Fake\file", @"\\.\C:\Fake\file", @"\\server", @"\\server\\share",
            @"\\bad server\share\file", @"\\server.\share\file", @"\\server\share \file", @"\\-bad\share\file", @"\\server\sh[are\file", @"\\server\PIPE\fixture", @"\\server\mailslot\fixture", @"\\server\IPC$\fixture",
            @"C:\Folder\NUL.txt", @"C:\Folder\cOn .log", @"C:\Folder\AUX\item",
            @"C:\Folder\PRN.txt", @"C:\Folder\COM¹.exe", @"C:\Folder\lpt9.log",
            @"C:\Folder\LPT³\item", @"C:\Folder\CONOUT$.txt", @"C:\Folder\" + new string('x', 256)
        ];
        for (int i = 0; i < malformedPaths.Length; i++)
        {
            string lexical = malformedPaths[i];
            Save($"malformed-{i}-before", -7, [lexical], [lexical], [], [lexical]);
            Save($"malformed-{i}-after", -6, [lexical], [lexical], [], [lexical]);
        }
        string maximumPathComponent = @"C:\Folder\" + new string('x', 255);
        Save("native-path-before", -7, [@"C:\A folder\COM10.exe", @"\\office-server\share$\app.exe"],
            [@"\\office-server\share$\Folder Name", @"C:\", maximumPathComponent], [], []);
        Save("native-path-after", -6, [@"c:\A folder\COM10.exe", @"\\office-server\share$\app.exe"],
            [@"\\office-server\share$\Folder Name", @"C:\", maximumPathComponent], [], []);
        Save("directory-app-before", -7, [@"C:\"], [], [], []);
        Save("directory-app-after", -6, [@"C:\"], [], [], []);
        Save("implicit-tab-before", -7, [], [], [@"C:\NoRealFile\source"], []);
        Save("implicit-tab-after", -6, [], [], [@"C:\NoRealFile\source"], []);
        Save("unescaped-tab-before", -7, [], [], ["https://fixture.invalid/bare space"], []);
        Save("unescaped-tab-after", -6, [], [], ["https://fixture.invalid/bare space"], []);
        Save("valid-local-tab-before", -7, [], [], ["file:///C:/NoRealFile/source"], []);
        Save("valid-local-tab-after", -6, [], [], ["https://fixture.invalid/encoded%20space"], []);
        var reader = new SnapshotReader();
        var catalog = await reader.LoadAsync(folder, installation, now);
        SnapshotSummary Row(string id) => catalog.Rows.Single(row => row.FileName == "session-" + id + ".json");
        Task<RestorePreview> Load(string id, bool optIn = true) => optIn
            ? reader.ReadComparablePreviewAsync(folder, Row(id), installationId: installation, now: now)
            : reader.ReadPreviewAsync(folder, Row(id), default, installationId: installation, now: now);

        var reference = await Load("reference");
        var current = await Load("current");
        var empty = new CapturedSnapshotChanges(null, null, null, null);
        var zero = new CapturedItemChanges(0, 0);
        var changed = new CapturedItemChanges(1, 1);
        var diff = SnapshotComparison.Compare(reference, current);
        check(diff == new CapturedSnapshotChanges(changed, changed, changed, changed),
            "captured differences use full private identities, not names, leaves, or case-folded tab URLs");
        check(SnapshotComparison.Compare(reference, await Load("unchanged")) ==
            new CapturedSnapshotChanges(zero, zero, zero, zero),
            "reordering and duplicate identities do not fabricate captured changes");
        check(SnapshotComparison.Compare(current, reference) == empty &&
            SnapshotComparison.Compare(reference, reference) == empty,
            "compare requires strictly older reference");
        check(SnapshotComparison.Compare(await Load("old-empty"), await Load("new-empty")) ==
            new CapturedSnapshotChanges(zero, zero, zero, zero),
            "explicit empty collections compare as zero differences");
        var noOffset = await Load("without-offset");
        check(noOffset.Status == PreviewStatus.Available &&
            JsonSerializer.Serialize(noOffset) == JsonSerializer.Serialize(await Load("without-offset", optIn: false)) &&
            SnapshotComparison.Compare(noOffset, await Load("new-empty")) == empty &&
            SnapshotComparison.Compare(await Load("new-empty"), await Load("unknown-offset")) == empty,
            "ambiguous capture time is compare-unavailable without changing ordinary preview");
        var utcMarker = await Load("utc-marker");
        var equalOffset = await Load("same-instant-offset");
        var orderedOffset = await Load("ordered-negative-offset");
        var allZero = new CapturedSnapshotChanges(zero, zero, zero, zero);
        check(SnapshotComparison.Compare(await Load("new-empty"), utcMarker) == allZero &&
            SnapshotComparison.Compare(await Load("new-empty"), equalOffset) == allZero &&
            SnapshotComparison.Compare(utcMarker, equalOffset) == empty &&
            SnapshotComparison.Compare(equalOffset, utcMarker) == empty &&
            SnapshotComparison.Compare(equalOffset, orderedOffset) == allZero,
            "explicit offset variants compare by instant and an equal instant is never older");
        for (int i = 0; i < malformedPaths.Length; i++)
        {
            var before = await Load($"malformed-{i}-before");
            var after = await Load($"malformed-{i}-after");
            check(SnapshotComparison.Compare(before, after) == new CapturedSnapshotChanges(null, null, zero, null),
                $"equal malformed path fixture {i} does not turn unavailability into false zero");
        }
        check(SnapshotComparison.Compare(await Load("native-path-before"), await Load("native-path-after")) ==
            new CapturedSnapshotChanges(changed, zero, zero, zero),
            "valid qualified paths compare by literal case, including conventional UNC and drive root folders");
        check(SnapshotComparison.Compare(await Load("directory-app-before"), await Load("directory-app-after")) ==
            new CapturedSnapshotChanges(null, zero, zero, zero),
            "a drive root is not an executable identity");
        check(SnapshotComparison.Compare(await Load("implicit-tab-before"), await Load("implicit-tab-after")) ==
            new CapturedSnapshotChanges(zero, zero, null, zero) &&
            SnapshotComparison.Compare(await Load("unescaped-tab-before"), await Load("unescaped-tab-after")) ==
            new CapturedSnapshotChanges(zero, zero, null, zero),
            "implicit file paths and bare-space URL text cannot turn malformed tabs into false zero");
        check(SnapshotComparison.Compare(await Load("valid-local-tab-before"), await Load("valid-local-tab-after")) ==
            new CapturedSnapshotChanges(zero, zero, changed, zero),
            "explicit file URLs and encoded web URLs compare as stored without opening either");
        check(SnapshotComparison.Compare(await Load("reference", optIn: false), current) == empty &&
            SnapshotComparison.Compare(reference, await Load("imported")) == empty &&
            SnapshotComparison.Compare(reference, await Load("foreign")) == empty,
            "missing comparison projection, imported matching stamp, and foreign provenance stay unavailable");
        var foreign = (await reader.LoadAsync(folder, otherInstallation, now)).Rows.Single(x => x.FileName == "session-foreign.json");
        var foreignPreview = await reader.ReadComparablePreviewAsync(folder, foreign, installationId: otherInstallation, now: now);
        check(!foreignPreview.RequiresConfirmation && SnapshotComparison.Compare(reference, foreignPreview) == empty,
            "otherwise eligible projections do not compare across installation namespaces");
        check(SnapshotComparison.Compare(reference, await Load("partial")) ==
            new CapturedSnapshotChanges(null, null, new CapturedItemChanges(0, 2), null),
            "ambiguous application, malformed folder and missing workspace remain unavailable while valid tabs compare");
        check(SnapshotComparison.Compare(reference, await Load("bounded")).Applications is null,
            "oversized identity categories are unavailable rather than partial or false zero");

        check(SnapshotComparison.Compare(reference, await Load("invalid-identities")) ==
            new CapturedSnapshotChanges(null, null, null, new CapturedItemChanges(0, 1)),
            "relative executable, overlong folder and malformed URL are unavailable without erasing a valid workspace delta");

        var plain = Row("reference");
        check(plain.TryGetComparableCaptureInstant(out var exactUtc) && exactUtc.Offset == TimeSpan.Zero &&
            exactUtc == plain.CapturedAt &&
            !JsonSerializer.Serialize(plain).Contains("comparisonInstant", StringComparison.OrdinalIgnoreCase),
            "catalog provides explicit comparison UTC by query without adding any serialized preview fields");

        // Separate directories permit the fixture to represent case-equivalent
        // basenames even on a Windows case-insensitive filesystem.
        string aliasFolder = Path.Combine(scratch, "comparison-case-alias");
        Directory.CreateDirectory(aliasFolder);
        var aliasJson = System.Text.Json.Nodes.JsonNode.Parse(
            File.ReadAllText(Path.Combine(folder, plain.FileName)))!;
        aliasJson["capturedAt"] = now.AddDays(-2).ToString("O");
        File.WriteAllText(Path.Combine(aliasFolder, "session-REFERENCE.json"), aliasJson.ToJsonString());
        var alias = (await reader.LoadAsync(aliasFolder, installation, now)).Rows.Single();
        var fillers = Enumerable.Range(0, 520).Select(i =>
        {
            var at = now.AddMinutes(-31).AddSeconds(-i);
            return new SnapshotSummary($"session-fixture-{i}.json", i.ToString("x64"), SnapshotStatus.Verified, [],
                at, requiresConfirmation: false, comparisonInstantUtc: at);
        }).ToArray();
        var crowded = new SnapshotCatalog(new[] { plain, alias }.Concat(fillers), prepareComparison: true);
        var menu = crowded.GetComparisonCandidates(out bool truncated);
        check(crowded.Rows.Count == 522 && ReferenceEquals(crowded.Rows[^1], alias) && truncated && menu.Count == 256 &&
            menu.All(row => !string.Equals(row.FileName, plain.FileName, StringComparison.OrdinalIgnoreCase)),
            "catalog refuses case-equivalent filename aliases even outside the bounded comparison slice");
        var distinct = new SnapshotCatalog(new[] { plain }.Concat(fillers), prepareComparison: true);
        check(ReferenceEquals(distinct.GetComparisonCandidates(out _)[0], plain),
            "catalog retains an exact and unambiguous first comparison choice");
        var path = Path.Combine(folder, Row("replacement").FileName);
        var mtime = File.GetLastWriteTimeUtc(path);
        Save("replacement", -4, [replacementApp], [], [], []);
        File.SetLastWriteTimeUtc(path, mtime);
        var replaced = await Load("replacement");
        check(replaced.Status == PreviewStatus.SourceChanged && SnapshotComparison.Compare(reference, replaced) == empty,
            "same name and mtime cannot compare changed bytes against a stale selection");

        var report = JsonSerializer.Serialize(diff) + diff.ToString();
        check(!report.Contains("Fixture", StringComparison.OrdinalIgnoreCase) &&
            !report.Contains("https:", StringComparison.OrdinalIgnoreCase) &&
            !report.Contains("NOT-A-", StringComparison.Ordinal) &&
            !System.Text.RegularExpressions.Regex.IsMatch(report, "[a-f0-9]{64}"),
            "comparison output and diagnostic string contain only counts or unavailable fields");
        check(JsonSerializer.Serialize(reference) == JsonSerializer.Serialize(await Load("reference", optIn: false)),
            "opt-in comparison identities are absent from the existing preview public serialization");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try { _ = SnapshotComparison.Compare(reference, current, cancelled.Token); check(false, "cancel comparison"); }
        catch (OperationCanceledException) { check(true, "cancelled comparison does not publish results"); }
        try
        {
            _ = await reader.ReadComparablePreviewAsync(folder, Row("reference"), installationId: installation,
                now: now, cancellationToken: cancelled.Token);
            check(false, "cancel projection");
        }
        catch (OperationCanceledException) { check(true, "cancelled exact preview does not publish a comparison projection"); }
        File.Delete(Path.Combine(folder, Row("reference").FileName));
        File.Delete(Path.Combine(folder, Row("current").FileName));
        check(SnapshotComparison.Compare(reference, current) == diff,
            "comparing already-open exact projections needs no source file or browser reads");
    }
}
