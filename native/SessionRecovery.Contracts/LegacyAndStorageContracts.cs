using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SessionRecovery.Core;

internal static class LegacyAndStorageContracts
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

    private static byte[] Session(string capturedAt, int apps = 2, int folders = 1, int tabs = 2) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1,
            capturedAt,
            apps = Enumerable.Range(0, apps).Select(i => new
            {
                name = $"Sample {i}",
                exe = $@"C:\Fixtures\Sample{i}.exe",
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

        var again = await LegacyImport.ImportAsync(store, legacy);
        check(again.Imported == 0 && again.AlreadyPresent == 2 && store.List().Count == 2,
            "importing twice does not copy the same snapshot again");

        foreach (var (path, state) in before)
            check(File.Exists(path) && Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) == state.Hash &&
                File.GetLastWriteTimeUtc(path) == state.Stamp, "the legacy folder is never rewritten");
        check(!report.Summary.Contains("Fixtures", StringComparison.Ordinal) && !report.Summary.Contains(@"C:\", StringComparison.Ordinal),
            "the import report never prints a captured path");
        check(report.Items.All(item => !item.FileName.Contains('\\')), "the import report names files, not folders");
        check(await LegacyImport.ImportAsync(store, Path.Combine(scratch, "absent", "snapshots")) is { Files: 0, Imported: 0 },
            "a missing legacy folder is reported as nothing to import");

        // ---- storage health ------------------------------------------------
        var health = Store(Directory.CreateDirectory(Path.Combine(scratch, "health-store")).FullName);
        var saved = health.Save([
            new LocalCaptureTarget(LocalCaptureTargetKind.Application, @"C:\Fixtures\Health.exe"),
            new LocalCaptureTarget(LocalCaptureTargetKind.Folder, @"C:\Fixtures\Health")
        ], DateTimeOffset.Parse("2026-12-05T09:00:00+00:00"));
        var clean = health.AuditStorage();
        check(clean.Captures == 1 && clean.Unreadable == 0 && clean.StrandedParts == 0 && !clean.NeedsRepair,
            "a healthy profile reports no repair");

        var capturePath = Path.Combine(Directory.CreateDirectory(Path.Combine(scratch, "health-store")).FullName, $"capture-{saved.Id:N}.srse");
        File.WriteAllBytes(capturePath, "not a sealed capture"u8.ToArray());
        var stranded = Path.Combine(Path.GetDirectoryName(capturePath)!, $".capture-{Guid.NewGuid():N}.part");
        File.WriteAllBytes(stranded, new byte[64]);
        var unknown = Path.Combine(Path.GetDirectoryName(capturePath)!, "notes.txt");
        File.WriteAllText(unknown, "keep me");

        var damaged = health.AuditStorage();
        check(damaged.Unreadable == 1 && damaged.StrandedParts == 1 && damaged.UnknownFiles == 1 && damaged.Reclaimable > 0,
            "the audit finds an unreadable capture, an interrupted write and an unknown file");

        var repaired = health.RepairStorage();
        check(repaired.Quarantined == 1 && repaired.Removed == 1 && repaired.BytesReclaimed == damaged.Reclaimable,
            "repair quarantines the unreadable capture and removes only the interrupted write");
        check(!File.Exists(capturePath) && File.Exists(stranded) == false, "the repaired profile no longer holds the damaged items");
        check(Directory.Exists(Path.Combine(Path.GetDirectoryName(capturePath)!, CaptureStorageHealth.QuarantineFolder)) &&
            Directory.EnumerateFiles(Path.Combine(Path.GetDirectoryName(capturePath)!, CaptureStorageHealth.QuarantineFolder)).Any(),
            "the unreadable capture is kept for inspection instead of deleted");
        check(File.Exists(unknown), "repair never touches a file it does not own");
        var after = health.AuditStorage();
        check(after.Unreadable == 0 && after.StrandedParts == 0 && !after.NeedsRepair, "the profile is clean after repair");
        check(!health.RepairStorage().ChangedAnything, "repairing a clean profile changes nothing");
        check(CaptureStorageHealth.TryCaptureId($"capture-{Guid.NewGuid():N}.srse", out _) &&
            !CaptureStorageHealth.TryCaptureId("capture-not-a-guid.srse", out _) &&
            !CaptureStorageHealth.TryCaptureId($"capture-{Guid.NewGuid():N}.srse.bak", out _),
            "the audit recognizes only the exact capture file name");
    }
}
