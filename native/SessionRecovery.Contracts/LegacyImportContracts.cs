using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SessionRecovery.Core;

internal static class LegacyImportContracts
{
    private static readonly byte[] Key = SHA256.HashData("contract-test-seam"u8);

    private static byte[] Seal(byte[] clear)
    {
        using var box = new AesGcm(Key, 16);
        var result = new byte[28 + clear.Length];
        RandomNumberGenerator.Fill(result.AsSpan(0, 12));
        box.Encrypt(result.AsSpan(0, 12), clear, result.AsSpan(28), result.AsSpan(12, 16));
        return result;
    }

    private static byte[]? Open(byte[] frame)
    {
        if (frame.Length < 28) return null;
        using var box = new AesGcm(Key, 16);
        var data = new byte[frame.Length - 28];
        try { box.Decrypt(frame.AsSpan(0, 12), frame.AsSpan(28), frame.AsSpan(12, 16), data); return data; }
        catch (CryptographicException) { return null; }
    }

    private static LocalCaptureStore Store(string root) => new(root, Seal, Open, CaptureDataProfile.DesktopTest);

    private static byte[] Session(string capturedAt, int apps = 2, int folders = 1, int tabs = 2, string tag = "Sample") =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1,
            capturedAt,
            apps = Enumerable.Range(0, apps).Select(i => new
            {
                name = $"{tag} {i}",
                exe = $@"C:\Fixtures\{tag}{i}.exe",
                restore = new { x = 10 + i, y = 20 + i, width = 900, height = 600, maximized = i == 1 }
            }).ToArray(),
            explorer = Enumerable.Range(0, folders).Select(i => $@"C:\Fixtures\Folder{i}").ToArray(),
            browsers = new[]
            {
                new { name = "Google Chrome", exe = @"C:\Fixtures\Browser\chrome.exe", profiles = new[] { new { displayName = "Default",
                    tabs = Enumerable.Range(0, tabs).Select(i => new { title = $"Tab {i}", url = $"https://example.invalid/{i}" }).ToArray() } } }
            }
        });

    internal static async Task RunAsync(string scratch, Action<bool, string> check)
    {
        // ---- legacy import -------------------------------------------------
        var legacy = Directory.CreateDirectory(Path.Combine(scratch, "legacy", "snapshots")).FullName;
        var first = Path.Combine(legacy, "session-20261201-090000.json");
        var second = Path.Combine(legacy, "session-20261202-100000.json.gz");
        var broken = Path.Combine(legacy, "session-20261203-110000.json");
        var emptyTargets = Path.Combine(legacy, "session-20261204-120000.json");
        var locked = Path.Combine(legacy, "session-20261205-130000.json");
        File.WriteAllBytes(first, Session("2026-12-01T09:00:00Z"));
        using (var packed = new MemoryStream())
        {
            using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, true))
                gzip.Write(Session("2026-12-02T10:00:00Z", apps: 1, folders: 0, tabs: 1));
            File.WriteAllBytes(second, packed.ToArray());
        }
        File.WriteAllBytes(broken, "{ not json"u8.ToArray());
        File.WriteAllBytes(emptyTargets, JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 1, capturedAt = "2026-12-04T12:00:00Z" }));
        File.WriteAllBytes(locked, [.. "SRDP1"u8, .. new byte[96]]);
        var before = new[] { first, second, broken, emptyTargets, locked }
            .ToDictionary(path => path, path => (Hash: Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))),
                Stamp: File.GetLastWriteTimeUtc(path)));


        var store = Store(Directory.CreateDirectory(Path.Combine(scratch, "legacy-store")).FullName);
        check(store.List().Count == 0, "a new native profile starts empty");
        var report = await LegacyImport.ImportAsync(store, legacy);
        check(report.Files == 5 && report.Imported == 2 && report.Unreadable == 1 && report.Unsupported == 1 && report.NoTargets == 1,
            "legacy import separates imported, unreadable and item-less snapshots");
        check(report.Apps == 5 && report.Folders == 1 && report.Tabs == 3,
            "legacy import counts the apps (browsers included), folders and tabs it copied");
        check(report.AnythingImported, "legacy import reports that it changed the profile");

        var listed = store.List();
        check(listed.Count == 2 && listed.All(row => row.Imported), "imported captures are marked imported");
        check(listed.Any(row => row.CapturedAt == DateTimeOffset.Parse("2026-12-01T09:00:00+00:00")) &&
            listed.Any(row => row.CapturedAt == DateTimeOffset.Parse("2026-12-02T10:00:00+00:00")),
            "an imported capture keeps its original capture instant");
        check(listed.Sum(row => row.Apps) == 5 && listed.Sum(row => row.Folders) == 1 && listed.Sum(row => row.Tabs) == 3,
            "the store holds the imported apps, folders and tabs");

        var app = listed.Single(row => row.CapturedAt == DateTimeOffset.Parse("2026-12-01T09:00:00+00:00"));
        var snapshot = store.Read(app.Id, app.SourceSha256)!;
        var appTarget = snapshot.Targets.Single(t => t.Path.EndsWith("Sample1.exe", StringComparison.Ordinal));
        check(appTarget.Context is { Position.Width: 900, Position.Maximized: true }, "an imported app keeps its window box");
        var browserTarget = snapshot.Targets.Single(t => t.Path.EndsWith("chrome.exe", StringComparison.Ordinal));
        check(browserTarget.Context is { Browser: 2 } browserTabs && browserTabs.Lines.Length == 2,
            "an imported browser keeps its saved tabs");
        check(snapshot.Targets.Any(t => t.Kind == LocalCaptureTargetKind.Folder), "an imported Explorer folder stays a folder");

        // A second import must be a no-op in every sense a person could check: same count,
        // same ids, and not one byte written into the app's own profile.
        var profile = Path.Combine(scratch, "legacy-store");
        string Inventory() => string.Join("\n", Directory.EnumerateFiles(profile, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => Path.GetRelativePath(profile, path) + " " + new FileInfo(path).Length + " " +
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) + " " + File.GetLastWriteTimeUtc(path).Ticks));
        var beforeSecond = Inventory();
        var idsBefore = store.List().Select(row => row.Id).OrderBy(id => id).ToArray();
        var again = await LegacyImport.ImportAsync(store, legacy);
        var idsAfter = store.List().Select(row => row.Id).OrderBy(id => id).ToArray();
        check(again.Imported == 0 && again.AlreadyPresent == 2 && store.List().Count == listed.Count,
            "a second import imports nothing and keeps the snapshot count");
        check(idsAfter.SequenceEqual(idsBefore), "a second import keeps exactly the same capture ids");
        check(Inventory() == beforeSecond, "a second import writes nothing into the app profile");
        check(again.Summary.Contains("0 imported", StringComparison.Ordinal),
            "a second import says in its summary that it imported nothing");

        foreach (var (path, state) in before)
            check(File.Exists(path) && Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) == state.Hash &&
                File.GetLastWriteTimeUtc(path) == state.Stamp, "the legacy folder is never rewritten");
        check(!report.Summary.Contains("Fixtures", StringComparison.Ordinal) && !report.Summary.Contains(@"C:\", StringComparison.Ordinal),
            "the import report never prints a captured path");
        check(report.Items.All(item => !item.FileName.Contains('\\')), "the import report names files, not folders");
        check(await LegacyImport.ImportAsync(store, Path.Combine(scratch, "absent", "snapshots")) is { Files: 0, Imported: 0 },
            "a missing legacy folder is reported as nothing to import");

        // ---- two captures in the same second ---------------------------------
        var same = Directory.CreateDirectory(Path.Combine(scratch, "legacy-same")).FullName;
        File.WriteAllBytes(Path.Combine(same, "session-a.json"), Session("2026-12-06T09:00:00Z", apps: 1, folders: 0, tabs: 1, tag: "Alpha"));
        File.WriteAllBytes(Path.Combine(same, "session-b.json"), Session("2026-12-06T09:00:00Z", apps: 1, folders: 0, tabs: 1, tag: "Beta"));
        var sameStore = Store(Directory.CreateDirectory(Path.Combine(scratch, "same-store")).FullName);
        var sameReport = await LegacyImport.ImportAsync(sameStore, same);
        check(sameReport.Imported == 2 && sameStore.List().Count == 2,
            "two snapshots taken in the same second both survive the import");
        check(sameStore.List().Select(row => sameStore.Read(row.Id)!.Targets[0].Path)
                .OrderBy(path => path, StringComparer.Ordinal)
                .SequenceEqual(new[] { @"C:\Fixtures\Alpha0.exe", @"C:\Fixtures\Beta0.exe" }),
            "the two same-second captures keep their own content");
        var sameAgain = await LegacyImport.ImportAsync(sameStore, same);
        check(sameAgain.Imported == 0 && sameAgain.AlreadyPresent == 2 && sameStore.List().Count == 2,
            "re-importing two same-second captures is still a no-op");

        // ---- an import cannot fill the profile --------------------------------
        var fullStore = new LocalCaptureStore(Directory.CreateDirectory(Path.Combine(scratch, "full-store")).FullName,
            Seal, Open, CaptureDataProfile.Preview);
        var free = fullStore.ImportCapacity;
        check(free > 1, "a new profile has room for an import");
        for (int i = 0; i < free - 1; i++)
            fullStore.Save([new LocalCaptureTarget(LocalCaptureTargetKind.Folder, $@"C:\Fixtures\Kept{i}")],
                DateTimeOffset.Parse("2026-12-07T08:00:00+00:00").AddMinutes(i));
        check(fullStore.ImportCapacity == 1, "the profile is one slot short of the import limit");

        var many = Directory.CreateDirectory(Path.Combine(scratch, "legacy-many")).FullName;
        for (int i = 0; i < 3; i++)
            File.WriteAllBytes(Path.Combine(many, $"session-many-{i}.json"),
                Session($"2026-12-08T09:0{i}:00Z", apps: 1, folders: 0, tabs: 1, tag: $"Many{i}"));
        var fullReport = await LegacyImport.ImportAsync(fullStore, many);
        check(fullReport.Imported == 1 && fullReport.LimitReached == 2,
            "an import stops at the room it is allowed to use and counts what it left out");
        check(fullReport.Summary.Contains("room", StringComparison.Ordinal),
            "the import summary says that it kept room for new captures");
        check(fullStore.ImportCapacity == 0, "the import used its allowance and no more");
        var afterImport = fullStore.Save([new LocalCaptureTarget(LocalCaptureTargetKind.Folder, @"C:\Fixtures\Fresh")],
            DateTimeOffset.Parse("2026-12-09T09:00:00+00:00"));
        check(afterImport.Id != Guid.Empty && fullStore.List().Any(row => row.Id == afterImport.Id),
            "a new capture still succeeds after a large import");

    }
}
