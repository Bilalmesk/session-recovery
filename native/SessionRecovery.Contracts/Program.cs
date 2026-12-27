using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SessionRecovery.Core;

// No arguments, home discovery, real captures, or dependence on a user's clock.
// An exception makes the executable fail in CI; no test framework is needed.
if (args is ["--windows-vlc-projection"])
{
    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("Windows VLC projection requires Windows; no projection assertions ran.");
        Environment.ExitCode = 64;
        return;
    }
    var scratch = Directory.CreateTempSubdirectory("sr-vlc-contract-");
    try
    {
        int passed = 0;
        CaptureDataProfileContracts.RunWindowsVlcProjection(scratch.FullName, (ok, label) =>
        {
            if (!ok) throw new InvalidOperationException($"FAILED VLC projection: {label}");
            Console.WriteLine($"PASS VLC projection: {label}");
            passed++;
        });
        if (passed != 2) throw new InvalidOperationException($"Expected two Windows VLC projection assertions; ran {passed}.");
        Console.WriteLine($"Windows VLC projection assertions passed: {passed}");
    }
    finally { scratch.Delete(recursive: true); }
    return;
}
if (args is ["--windows-arm-own-logon-capability"])
{
    Environment.ExitCode=OperatingSystem.IsWindows()?WindowsArmLogonCapability.Run():WindowsArmLogonCapability.ScopeRefused();
    return;
}
if (args is ["--desktop-startup-seed"])
{
    if(!OperatingSystem.IsWindows()) { Environment.ExitCode=1; return; }
    try { StartupOfferSeed.Run(); }
    catch(Exception) { Console.WriteLine("W02 StartupSeed 0"); Environment.ExitCode=1; }
    return;
}
if (ApprovedRestoreContracts.TryRunFixture(args)) return;
if (WindowsRestoreLab.Handles(args))
{
    if (!WindowsRestoreLab.IsHostedBoundary)
    {
        Console.Error.WriteLine(WindowsRestoreLab.Refusal);
        Environment.ExitCode = 64;
        return;
    }
    await WindowsRestoreLab.RunAsync(args);
    return;
}
if (args is ["--observe-envelope-publication"])
{
    await EnvelopeContracts.ObserveUncoordinatedMovesAsync();
    return;
}
if (args.Length != 0) throw new ArgumentException("This harness accepts no paths or session data.");
var now = DateTimeOffset.Parse("2026-12-15T15:00:00+00:00");
var logon = now.AddMinutes(-5);
var own = Guid.Parse("b874eb34-1c99-4c68-9247-a7698891559b");
var reader = new SnapshotReader();
int checks = 0;
void Check(bool value, string label)
{
    if (!value) throw new Exception($"FAILED: {label}");
    checks++;
}

byte[] Sample(DateTimeOffset at, int tabCount = 1) => JsonSerializer.SerializeToUtf8Bytes(new
{
    schemaVersion = 1,
    provenance = new { format = 1, installationId = own },
    capturedAt = at.ToString("O"),
    apps = new[] { new { name = "Editor", exe = @"C:\Example\Draft.exe",
        args = new[] { "do-not-index" }, documents = new[] { "file.txt" } } },
    explorer = new[] { @"C:\Dossier" },
    browsers = new[] { new { name = "FictionalBrowser", profiles = new[] {
        new { displayName = "Local Profile", tabs = Enumerable.Range(0, tabCount)
            .Select(i => new { title = $"مسودة {i}", url = $"https://example.invalid/page/{i}" }) } } } },
    stats = new { apps = 1, folders = 1, browsers = 1, tabs = tabCount },
    stateHash = "abc",
    extraFutureField = new { nested = true }
});

static byte[] Gzip(byte[] bytes)
{
    using var packed = new MemoryStream();
    using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, true)) gzip.Write(bytes);
    return packed.ToArray();
}

var temp = Directory.CreateTempSubdirectory("sr-contracts-");
try
{
    var root = temp.FullName;
    string Write(string name, byte[] data)
    {
        string path = Path.Combine(root, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    var empty = await reader.LoadAsync(root, own, now);
    Check(empty.Rows.Count == 0 && empty.LatestBeforeLogon(logon, now) is null, "empty store");
    var plain = Sample(now.AddHours(-1));
    var gzip = Gzip([..Encoding.UTF8.Preamble, ..plain]);
    var path = Write("session-01.json", plain);
    var copy = Write("session-02.json.gz", Gzip(Sample(now.AddHours(-3))));
    File.SetLastWriteTimeUtc(copy, now.UtcDateTime.AddHours(2));
    Write("session-damage.json", "{ broken"u8.ToArray());
    Write("session-locked.json", "SRDP1\0\u0001\u0002"u8.ToArray());
    Write("session-current.json", Sample(now));
    Write("session-last.json", Sample(now.AddMinutes(-15).ToOffset(TimeSpan.FromHours(3))));
    Write("session-bounded.json", Sample(logon.AddSeconds(-2)));
    Write("session-invalid.json", "null"u8.ToArray());
    Write("unrelated.json", plain);
    Write("session-03.tmp", plain);
    var before = Directory.GetFiles(root).ToDictionary(p => p, p =>
        (File.GetLastWriteTimeUtc(p), Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))));
    var catalog = await reader.LoadAsync(root, own, now);
    Check(catalog.Rows.Count == 8, "only legacy snapshot filenames");
    Check(catalog.Rows.Count(x => x.Status == SnapshotStatus.Locked) == 1, "wrong-account encrypted entry");
    Check(catalog.Rows.Count(x => x.Status == SnapshotStatus.Corrupt) == 2, "bad JSON and null entry");
    Check(catalog.Rows[0].FileName == "session-current.json", "capturedAt, not mtime");
    Check(!catalog.Rows[^1].IsReadable && catalog.Rows[^1].RequiresConfirmation, "unreadable rows remain visible");
    Check(catalog.LatestBeforeLogon(logon, now)?.FileName == "session-last.json", "offset and strict logon fence");
    Check(catalog.LatestBeforeLogon(logon, now, 0) is null, "age limit");
    Check(before.Count == Directory.GetFiles(root).Length && before.All(x =>
        File.GetLastWriteTimeUtc(x.Key) == x.Value.Item1 &&
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(x.Key))) == x.Value.Item2),
        "no new or rewritten files");

    var item = catalog.Rows.Single(row => row.FileName == "session-01.json");
    Check(item.IsReadable && item.Status == SnapshotStatus.Verified && !item.RequiresConfirmation,
        "structurally valid local provenance");
    Check(item.Counts == new SnapshotCounts(1,1,1,1,1), "derived counts");
    foreach (var word in new[] { " SESSION-01 ", "editor", "DRAFT.EXE", "dossier", "fictionalbrowser",
                                  "local profile", "مسودة", "example.invalid", "" })
        Check(item.Matches(word), "search: " + word);
    Check(!item.Matches("do-not-index") && !JsonSerializer.Serialize(item).Contains("example.invalid"),
        "no argument or serialized search data");
    Check(item.StoredSha256 == Convert.ToHexStringLower(SHA256.HashData(plain)), "hash of original bytes");
    Check(reader.Read(path, null, now, default).RequiresConfirmation, "no implied install ID");
    Check(reader.Read(path, Guid.NewGuid(), now, default).RequiresConfirmation, "foreign ID");
    Check(reader.Read(Path.Combine(root, "missing"), own, now, default).Issues.Contains(SnapshotIssue.MissingFile),
        "missing file");

    SnapshotSummary Inspect(byte[] bytes, SnapshotReader? decoder = null) =>
        (decoder ?? reader).Read(Write("sample", bytes), own, now, default);
    SnapshotSummary Text(string text) => Inspect(Encoding.UTF8.GetBytes(text));
    const string minimal = """
        {"capturedAt":"2026-11-29T12:00:00.0000000+01:00","apps":[],"explorer":[],"browsers":[],"schemaVersion":1,"stateHash":"abc"}
        """;
    var minimalItem = Text(minimal);
    Check(minimalItem.Status == SnapshotStatus.Verified && minimalItem.RequiresConfirmation,
        "verified does not imply trusted");
    var raw = Encoding.UTF8.GetString(plain);
    Check(Text(raw.Insert(1, "\"imported\":true,")).RequiresConfirmation, "imported defeats matching ID");
    Check(Text(raw.Insert(1, "\"imported\":\"false\",")).RequiresConfirmation, "ambiguous import flag");
    Check(Text(raw.Insert(1, "\"CAPTUREDAT\":\"bad\",")).Status == SnapshotStatus.Corrupt, "ambiguous timestamps");
    Check(Text(raw.Insert(1, "\"imported\":true,\"imported\":false,")).Status == SnapshotStatus.Corrupt,
        "duplicate trust flags");
    Check(Text(minimal.Replace("capturedAt", "CAPTUREDAT")).IsReadable, "legacy case-insensitive field");
    Check(Text(minimal.Replace(":1,", ":7,")).Status == SnapshotStatus.Unsupported, "future schema");
    Check(Text("{}").Issues.Contains(SnapshotIssue.MissingCapturedAt), "missing time");
    Check(Text("""{"capturedAt":"not-time"}""").Issues.Contains(SnapshotIssue.InvalidCapturedAt), "invalid time");
    var warnings = Text("""
        {"capturedAt":"2026-12-15T15:06:00Z","apps":[{"documents":"a"}],"browsers":[{"profiles":[{}]}],"stats":{"tabs":12}}
        """);
    Check(warnings.Status == SnapshotStatus.Warning && warnings.Counts == new SnapshotCounts(1,0,1,0,0),
        "recoverable warnings and actual counts");
    foreach (var issue in new[] { SnapshotIssue.MissingSchemaVersion, SnapshotIssue.MissingStateHash,
        SnapshotIssue.MissingExplorer, SnapshotIssue.InvalidDocuments, SnapshotIssue.AppWithoutExe,
        SnapshotIssue.FutureCapturedAt, SnapshotIssue.ProfileWithoutTabs, SnapshotIssue.StatsMismatch })
        Check(warnings.Issues.Contains(issue), "diagnostic: " + issue);
    Check(Inspect([..Encoding.UTF8.Preamble, ..plain]).Status == SnapshotStatus.Verified, "plain UTF-8 BOM");
    Check(Inspect(gzip).Status == SnapshotStatus.Verified, "gzip by magic, UTF-8 BOM");
    Check(Inspect(gzip[..^1]).Status == SnapshotStatus.Corrupt, "truncated gzip trailer");
    Check(Inspect("SRDP1"u8.ToArray()).Status == SnapshotStatus.Corrupt, "empty DPAPI envelope");
    byte[] encrypted = [.."SRDP1"u8, 1,2,3];
    var decoded = gzip.ToArray();
    var fake = new SnapshotReader(bytes =>
    {
        Check(bytes.Span.SequenceEqual(new byte[] {1,2,3}), "DPAPI envelope removed first");
        return decoded;
    }, 4096);
    var protectedRow = Inspect(encrypted, fake);
    Check(protectedRow.Status == SnapshotStatus.Verified &&
        protectedRow.StoredSha256 == Convert.ToHexStringLower(SHA256.HashData(encrypted)),
        "DPAPI then gzip, original hash");
    Check(decoded.All(b => b == 0), "unprotected buffer cleared");
    var limited = new SnapshotReader(_ => throw new CryptographicException(), 128);
    Check(Inspect(plain, limited).Status == SnapshotStatus.Unsupported, "bound stored file");
    Check(Inspect(Gzip(new byte[8192]), limited).Status == SnapshotStatus.Unsupported, "bound expansion");
    Check(Inspect(Sample(now.AddMinutes(5))).Status == SnapshotStatus.Verified, "inclusive clock skew");
    var oldest = Inspect(Sample(now.AddHours(-72)));
    var tooOld = Inspect(Sample(now.AddHours(-72).AddTicks(-1)));
    Check(new SnapshotCatalog([oldest]).LatestBeforeLogon(logon, now) == oldest, "inclusive 72h cutoff");
    Check(new SnapshotCatalog([tooOld]).LatestBeforeLogon(logon, now) is null, "exclude one tick older");
    Check(new SnapshotCatalog([Inspect(Sample(logon.AddSeconds(-2).AddTicks(-1)))])
        .LatestBeforeLogon(logon, now) is not null, "one tick before logon fence");

    if (OperatingSystem.IsWindows())
    {
        var packed = ProtectedData.Protect(gzip.AsSpan(), DataProtectionScope.CurrentUser, "SessionRecovery.Snapshot.v1"u8);
        Check(Inspect([.."SRDP1"u8, ..packed]).Status == SnapshotStatus.Verified, "Windows CurrentUser DPAPI round-trip");
    }
    else Console.WriteLine("SKIP: Windows DPAPI round-trip requires Windows.");
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    try
    {
        await reader.LoadAsync(root, own, now, cancelled.Token);
        throw new Exception("Expected cancellation.");
    }
    catch (OperationCanceledException) { Check(true, "cancel before scan"); }

    var sampleStore = Directory.CreateDirectory(Path.Combine(root, "demo")).FullName;
    for (int i = 0; i < 48; i++)
        Write($"demo/session-{i:D2}.json.gz", Gzip(Sample(now.AddMinutes(-3 * i), 40)));
    var sw = Stopwatch.StartNew();
    var sample = await reader.LoadAsync(sampleStore, own, now);
    sw.Stop();
    Check(sample.Rows.Count == 48 && sample.Rows.Sum(r => r.Counts.Tabs) == 1920, "48 captures with 40 tabs");
    Console.WriteLine($"Synthetic warm-process scan: {sample.Rows.Count} snapshots, 1,920 tabs, {sw.Elapsed.TotalMilliseconds:F2} ms.");
    Check(sample.Rows.Count(r => r.Matches("مسودة 39")) == 48, "Unicode search over all snapshots");
    await PreviewContracts.RunAsync(root, reader, own, now, Check);
    await SettingsContracts.RunAsync(root, Check);
    await EnvelopeContracts.RunAsync(root, Check);
    await DryRestoreContracts.RunAsync(root, own, now, Check);
    RestoreReceiptContracts.Run(Check);
    OwnedWindowContracts.Run(Check);
    SiblingWindowHintContracts.Run(Check);
    await LocalCaptureContracts.RunAsync(root, Check);
    await AutomaticCheckpointContracts.RunAsync(root, Check);
    await SnapshotComparisonContracts.RunAsync(root, Check);
    CaptureFixtureDiagnosticsContracts.Run(Check);
    CaptureDataProfileContracts.Run(root, Check);
    DesktopPreferencesContracts.Run(root, Check);
    CaptureStorageContracts.Run(root, Check);
    StartupRecoveryOfferContracts.Run(root, Check);
    WindowsArmLogonCapability.CheckRouteContracts(Check);
    FirefoxSessionContracts.Run(Check);
    ChromiumSessionContracts.Run(Check);
    BrowserTabReviewContracts.Run(Check);
    BrowserOwnedPublisherContracts.Run(root, Check);
    await ApprovedRestoreContracts.RunAsync(root, Check);
    WindowsRestoreLab.VerifyFixtureCodec(Check);
    Console.WriteLine($"PASS: {checks} assertions.");
}
finally
{
    temp.Delete(recursive: true);
}
