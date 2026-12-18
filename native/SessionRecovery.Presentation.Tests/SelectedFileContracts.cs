using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SessionRecovery.Core;
using SessionRecovery.Presentation;

internal static class SelectedFileContracts
{
    internal static async Task RunAsync(Action<bool,string> check)
    {
        using var fixture = new ScratchCopies();
        string path = Path.Combine(fixture.DirectoryPath, "single-selected.json");
        string sibling = Path.Combine(fixture.DirectoryPath, "neighbor.json");
        byte[] original = Encoding.UTF8.GetBytes("""
            {"schemaVersion":1,"capturedAt":"2025-10-07T08:15:00+01:00","stateHash":"fixture",
            "apps":[{"name":"Test Editor","exe":"C:\\private-fixture\\editor.exe","documents":["private-note.txt"],
            "args":["private-argument"],"restore":{"x":12,"y":21,"width":801,"height":600}},
            {"name":"Secret\u202Elabeled","exe":"C:\\private-fixture\\hidden.exe"}],
            "explorer":["C:\\private-fixture\\Fictional folder"],
            "browsers":[{"name":"Fixture Browser","profiles":[{"path":"C:\\private-profile",
            "tabs":[{"url":"https://example.invalid/private-tab"}]}]}],"remote":[{"kind":"rdp","host":"private-host"}],
            "stats":{"apps":2,"folders":1,"browsers":1,"tabs":1},"provenance":{"installationId":"a8d35be4-7fd1-48f6-a0fe-558439b096d4"}}
            """);
        await File.WriteAllBytesAsync(path, original);
        await File.WriteAllTextAsync(sibling, "Neighbor must not enter the review.");
        var timestamp = File.GetLastWriteTimeUtc(path);
        var selected = await SnapshotReader.ReadSelectedFileAsync(path);
        check(selected.Status == SelectedSnapshotStatus.Ready && selected.Items.Count == 5 &&
            selected.CapturedAt?.UtcDateTime.Hour == 7, "selected file projects real items and UTC capture time");
        check(selected.Items[0].HasSavedPosition && selected.Items[1].Label == "",
            "location metadata retained as a boolean and bidi labels dropped");
        string serialized = JsonSerializer.Serialize(selected);
        foreach (string knownSecret in new[] { "private-fixture", "private-profile", "private-note", "private-argument",
            "private-tab", "private-host", "a8d35be4-", "single-selected", "neighbor" })
            check(!serialized.Contains(knownSecret), "ephemeral file view prunes " + knownSecret);
        var workflow = new ReviewWorkflow(CultureInfo.GetCultureInfo("en-US"));
        var use = workflow.InspectSelected(selected, true, true, default);
        check(use.Available && use.Items.Count == 5 && use.Trust.Contains("Source unconfirmed") &&
            use.Items[0].Details.Contains("Saved window position"), "selected file review explains trust and retained positions");
        var ar = new ReviewWorkflow(CultureInfo.GetCultureInfo("ar-MA"));
        var scoped = ar.InspectSelected(selected, false, false, default);
        check(scoped.Available && scoped.Items.Count == 4 && scoped.Items.All(x => x.Kind != "متصفح") &&
            !string.Join(" ", scoped.Items.Select(x => x.AccessibleName)).Contains("موضع نافذة محفوظ") &&
            scoped.Trust.Contains("لم تُضف"), "Arabic trust copy and per-option scope on opened file");
        var choices = ar.InspectSelected(selected, true, true, default, AppReviewScope.NewPreview);
        check(choices.Items[1].Choice.AccessibleName.Contains("تطبيق 2") &&
            !choices.Items[1].Choice.AccessibleName.Contains("Secret") &&
            choices.Items[1].Choice.Caption.Contains("تخط"), "Arabic skip label uses only sanitized app text");
        choices.Items[1].Choice.Skip = true;
        var filtered = ar.InspectSelected(selected, true, true, default, AppReviewScope.Review(choices.Items));
        check(filtered.Items.Count == 4 && filtered.Items[0].Label == "Test Editor" &&
            filtered.Options.Contains("التطبيقات المتخطاة: 1") && filtered.Trust == scoped.Trust,
            "an opened file honors per-app exclusions without changing trust");
        byte[] after = await File.ReadAllBytesAsync(path);
        check(File.GetLastWriteTimeUtc(path) == timestamp && original.SequenceEqual(after) &&
            Directory.GetFiles(fixture.DirectoryPath).Length == 2 &&
            File.ReadAllText(sibling) == "Neighbor must not enter the review.",
            "selected snapshot and neighbor unchanged; no profile or additional files created");

        await File.WriteAllTextAsync(path, """
            {"schemaVersion":1,"capturedAt":"2025-10-07T08:15:00Z","stateHash":"fixture",
            "apps":[{"name":"Editor","exe":"a.exe","documents":["first.txt"]},{"name":"Editor","exe":"b.exe"}]}
            """);
        var duplicates = await SnapshotReader.ReadSelectedFileAsync(path);
        var duplicateChoices = workflow.InspectSelected(duplicates, true, true, default, AppReviewScope.NewPreview);
        duplicateChoices.Items[0].Choice.Skip = true;
        var one = workflow.InspectSelected(duplicates, true, true, default, AppReviewScope.Review(duplicateChoices.Items));
        check(one.Items.Count == 1 && one.Items[0].Details.Contains("Documents: 0"),
            "equal display names stay independent by source index");
        duplicateChoices.Items[1].Choice.Skip = true;
        var none = workflow.InspectSelected(duplicates, true, true, default, AppReviewScope.Review(duplicateChoices.Items));
        check(none.Available && none.Items.Count == 0 && none.Message.Contains("No items") &&
            none.Options.Contains("Apps skipped: 2"), "skipping every item gives an honest empty review");
        byte[] busySource = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1, capturedAt = "2025-10-07T08:15:00Z", stateHash = "fixture",
            apps = Enumerable.Range(0, 20).Select(i => new { name = $"Editor {i}", exe = $"app{i}.exe" }),
            browsers = new[] { new { name = "Browser", profiles = new[] { new
            {
                tabs = Enumerable.Range(0, 50).Select(i => new { url = $"https://example.invalid/{i}" })
            } } } }
        });
        await File.WriteAllBytesAsync(path, busySource);
        var busy = await SnapshotReader.ReadSelectedFileAsync(path);
        var busyChoices = workflow.InspectSelected(busy, true, true, default, AppReviewScope.NewPreview);
        foreach (var app in busyChoices.Items.Where(r => r.Choice.Visible && r.Choice.Index % 2 == 0))
            app.Choice.Skip = true;
        var subset = workflow.InspectSelected(busy, true, true, default, AppReviewScope.Review(busyChoices.Items));
        byte[] busyAfter = await File.ReadAllBytesAsync(path);
        check(subset.Items.Count == 11 && subset.Items[0].Label == "Editor 1" &&
            subset.Items[^1].Details.Contains("Tabs: 50") && subset.Options.Contains("Apps skipped: 10") &&
            busySource.SequenceEqual(busyAfter),
            "twenty apps and fifty tabs: skip ten apps, keep browser and original bytes");
        await File.WriteAllTextAsync(path, "{ corrupt");
        check((await SnapshotReader.ReadSelectedFileAsync(path)).Status == SelectedSnapshotStatus.Damaged &&
            workflow.InspectSelected(selected, false, false, default).Items.Count == 4,
            "surface reads selected bytes once; reopening sees damage, existing projection stays consistent");
        await File.WriteAllBytesAsync(path, "SRDP1x"u8.ToArray());
        check((await SnapshotReader.ReadSelectedFileAsync(path)).Status == SelectedSnapshotStatus.Locked,
            "locked source produces actionable, non-launchable status");
        if (OperatingSystem.IsWindows())
        {
            byte[] encrypted = ProtectedData.Protect(original, "SessionRecovery.Snapshot.v1"u8.ToArray(),
                DataProtectionScope.CurrentUser);
            await File.WriteAllBytesAsync(path, [.."SRDP1"u8, ..encrypted]);
            check((await SnapshotReader.ReadSelectedFileAsync(path)).Status == SelectedSnapshotStatus.Ready,
                "Windows: one explicitly chosen DPAPI snapshot decodes only under the current account");
        }
        await File.WriteAllTextAsync(path, """{"capturedAt":"2025-10-07T08:15:00Z","schemaVersion":99}""");
        check((await SnapshotReader.ReadSelectedFileAsync(path)).Status == SelectedSnapshotStatus.Unsupported,
            "future snapshot schema refused");
        await File.WriteAllTextAsync(path, """{"capturedAt":"2025-10-07T08:15:00Z","schemaVersion":1}""");
        var warnings = await SnapshotReader.ReadSelectedFileAsync(path);
        check(warnings.Status == SelectedSnapshotStatus.Warnings && warnings.WarningCount > 0 &&
            workflow.InspectSelected(warnings, true, true, default).Message.Contains("verification warnings"),
            "warnings stay visible and do not invent content");

        string gzip = Path.Combine(fixture.DirectoryPath, "selected.json.gz");
        using (var compressed = new GZipStream(File.Create(gzip), CompressionLevel.Fastest))
            compressed.Write(original);
        check((await SnapshotReader.ReadSelectedFileAsync(gzip)).Items.Count == 5,
            "gzip snapshot supported by content, not extension alone");

        // v4.0.1 Save-SRSnapshot uses .json (not .json.gz) when DPAPI wraps
        // gzip. Exercise the actual picker reader beside a synthetic legacy
        // home, not just the catalog reader or an in-memory unprotect mock.
        using (var legacy = new ScratchCopies())
        {
            string home = legacy.DirectoryPath;
            string snapshots = Directory.CreateDirectory(Path.Combine(home, "snapshots")).FullName;
            File.WriteAllText(Path.Combine(home, "installation.id"), "a8d35be4-7fd1-48f6-a0fe-558439b096d4");
            File.WriteAllText(Path.Combine(home, "config.json"),
                """{"compressSnapshots":true,"encryptSnapshots":true,"unknown":{"preserve":true}}""");
            string compressed = Path.Combine(snapshots, "session-20251007-081500-000.json.gz");
            File.Copy(gzip, compressed);
            string wrapped = Path.Combine(snapshots, "session-20251007-081500-001.json");
            byte[] payload = OperatingSystem.IsWindows()
                ? ProtectedData.Protect(File.ReadAllBytes(compressed), "SessionRecovery.Snapshot.v1"u8.ToArray(),
                    DataProtectionScope.CurrentUser)
                : [1, 2, 3]; // A locked fixture, never an emulation of a successful DPAPI read.
            File.WriteAllBytes(wrapped, [.."SRDP1"u8, ..payload]);
            Dictionary<string, (DateTime, string)> SnapshotFiles() =>
                Directory.EnumerateFiles(home, "*", SearchOption.AllDirectories)
                    .ToDictionary(file => file, file => (File.GetLastWriteTimeUtc(file),
                        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))));
            var before = SnapshotFiles();
            var protectedCopy = await SnapshotReader.ReadSelectedFileAsync(wrapped);
            if (OperatingSystem.IsWindows())
                check(protectedCopy.Status == SelectedSnapshotStatus.Ready &&
                    protectedCopy.Items.SequenceEqual(selected.Items) &&
                    workflow.InspectSelected(protectedCopy, true, true, default).Trust.Contains("Source unconfirmed"),
                    "Windows: gzip under SRDP1 in a .json file opens read-only, matching adjacent ID never adopts it");
            else
                check(protectedCopy.Status == SelectedSnapshotStatus.Locked && !protectedCopy.CanReview,
                    "without DPAPI, a locked .json capture has no plaintext fallback");
            check((await SnapshotReader.ReadSelectedFileAsync(compressed)).Items.SequenceEqual(selected.Items),
                "a valid neighboring v1 capture is independently reviewable after opening a protected file");
            var current = SnapshotFiles();
            check(current.Count == before.Count && before.All(p => current.TryGetValue(p.Key, out var value) &&
                value == p.Value), "legacy ID, config and both captures retain their bytes and timestamps");
        }

        string oversized = Path.Combine(fixture.DirectoryPath, "oversized.json");
        using (var output = File.Create(oversized)) output.SetLength(16 * 1024 * 1024 + 1);
        check((await SnapshotReader.ReadSelectedFileAsync(oversized)).Status == SelectedSnapshotStatus.TooLarge,
            "selected snapshot has an independent byte budget");
        var itemBudget = """{"schemaVersion":1,"capturedAt":"2025-10-07T08:15:00Z","apps":[""" +
            string.Join(",", Enumerable.Repeat("{}", 10_001)) + "]}";
        await File.WriteAllTextAsync(path, itemBudget);
        check((await SnapshotReader.ReadSelectedFileAsync(path)).Status == SelectedSnapshotStatus.TooLarge,
            "too many targets cannot produce an unbounded list or silent partial review");

        check((await SnapshotReader.ReadSelectedFileAsync("relative.json")).Status == SelectedSnapshotStatus.NotLocal &&
            (await SnapshotReader.ReadSelectedFileAsync(@"\\unapproved.invalid\x.json")).Status == SelectedSnapshotStatus.NotLocal,
            "relative and UNC paths rejected before filesystem access");
        check((await SnapshotReader.ReadSelectedFileAsync(Path.Combine(fixture.DirectoryPath, "bundle.srkit"))).Status
            == SelectedSnapshotStatus.UnsupportedType &&
            (await SnapshotReader.ReadSelectedFileAsync(Path.Combine(fixture.DirectoryPath, "missing.json"))).Status
            == SelectedSnapshotStatus.Unavailable,
            "kit is not a one-file snapshot; missing source gets a different status");
        if (!OperatingSystem.IsWindows())
        {
            string link = Path.Combine(fixture.DirectoryPath, "linked.json");
            File.CreateSymbolicLink(link, gzip);
            check((await SnapshotReader.ReadSelectedFileAsync(link)).Status == SelectedSnapshotStatus.LinkedOrOffline,
                "symbolic link is rejected before decoding its target");
            string parent = Path.Combine(fixture.DirectoryPath, "linked-parent");
            Directory.CreateSymbolicLink(parent, fixture.DirectoryPath);
            check((await SnapshotReader.ReadSelectedFileAsync(Path.Combine(parent, "selected.json.gz"))).Status
                == SelectedSnapshotStatus.LinkedOrOffline, "linked directory ancestor is refused");
            Directory.Delete(parent);
        }
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            await SnapshotReader.ReadSelectedFileAsync(path, cancelled.Token);
            throw new InvalidOperationException("Cancelled selected-file request returned a projection.");
        }
        catch (OperationCanceledException) { check(true, "cancelled selected-file review"); }
    }
}
