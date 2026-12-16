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
        byte[] after = await File.ReadAllBytesAsync(path);
        check(File.GetLastWriteTimeUtc(path) == timestamp && original.SequenceEqual(after) &&
            Directory.GetFiles(fixture.DirectoryPath).Length == 2 &&
            File.ReadAllText(sibling) == "Neighbor must not enter the review.",
            "selected snapshot and neighbor unchanged; no profile or additional files created");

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
