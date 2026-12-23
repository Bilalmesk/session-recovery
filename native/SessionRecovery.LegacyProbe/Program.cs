using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using SessionRecovery.Core;

// Proof-only entry point. Never accept arbitrary profile paths.
static void Check(bool ok, int stage)
{
    if (!ok) throw new InvalidOperationException($"W03 Failure {stage}");
}

static string Inventory(string root)
{
    var entries = new List<string>();
    void Add(string path)
    {
        var item = new FileInfo(path);
        var attributes = File.GetAttributes(path);
        Check(!attributes.HasFlag(FileAttributes.ReparsePoint), 81);
        var relative = Path.GetRelativePath(root, path);
        if (attributes.HasFlag(FileAttributes.Directory))
        {
            entries.Add(JsonSerializer.Serialize(new object[] { "D", relative, Directory.GetLastWriteTimeUtc(path).Ticks }));
            foreach (var child in Directory.EnumerateFileSystemEntries(path).Order(StringComparer.Ordinal)) Add(child);
        }
        else
        {
            using var stream = File.OpenRead(path);
            entries.Add(JsonSerializer.Serialize(new object[] { "F", relative, item.Length, item.LastWriteTimeUtc.Ticks,
                Convert.ToHexString(SHA256.HashData(stream)) }));
        }
    }
    Add(root);
    return string.Join("\n", entries);
}

try
{
    Check(OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
        Environment.GetEnvironmentVariable("SR_DISPOSABLE_DESKTOP") == "1" &&
        Regex.IsMatch(Environment.UserName, "^srLab[0-9a-f]{8}$") && args.Length == 0, 1);
    var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    var home = LegacyImport.DiscoverHome();
    Check(home == Path.Combine(local, "SessionRecovery"), 2);
    var expected = JsonSerializer.Deserialize<Expected[]>(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "..", "results", "expected.json")),
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    Check(expected.Length == 3 && expected.Select(x => x.At).Distinct().Count() == 3, 3);
    var oldBefore = Inventory(home!);
    var store = LocalCaptureStore.OpenProfile(CaptureDataProfile.Preview);
    Check(store.List().Count == 0, 4);
    var result = await LegacyImport.ImportAsync(store, LegacyImport.SnapshotsUnder(home!));
    var rows = store.List();
    Check(result.Files == 3 && result.Imported == 3 && result.AlreadyPresent == 0 && rows.Count == 3, 5);
    foreach (var check in expected)
    {
        var row = rows.SingleOrDefault(r => r.CapturedAt == check.At && r.Imported);
        Check(row is { SourceSha256: not null }, 6);
        var saved = store.Read(row!.Id, row.SourceSha256);
        Check(saved is not null && saved.Targets.Any(t => t.Kind == LocalCaptureTargetKind.Application &&
            string.Equals(t.Path, check.Fixture, StringComparison.OrdinalIgnoreCase)), 7);
    }
    Check(Inventory(home!) == oldBefore, 8);
    Console.WriteLine("W03 RealLegacyImported 3");
    Console.WriteLine("W03 OriginalTimesAndOwnedTargets 3");
    Console.WriteLine("W03 LegacyManifestFirst 1");
    var profile = Path.Combine(local, "Bilalmesk", "Session Recovery Preview Data");
    var profileBefore = Inventory(profile);
    var ids = rows.Select(r => r.Id).Order().ToArray();
    var repeat = await LegacyImport.ImportAsync(store, LegacyImport.SnapshotsUnder(home!));
    Check(repeat.Imported == 0 && repeat.AlreadyPresent == 3 && store.List().Select(r => r.Id).Order().SequenceEqual(ids), 9);
    Check(Inventory(profile) == profileBefore && Inventory(home!) == oldBefore, 10);
    Console.WriteLine("W03 RepeatNoNewIds 1");
    Console.WriteLine("W03 BothManifestsUnchanged 1");
    return 0;
}
catch (Exception ex)
{
    // Only fixed failure marker/type, never paths or snapshot content.
    Console.WriteLine(Regex.IsMatch(ex.Message, @"^W03 Failure [0-9]+$")
        ? ex.Message : "W03 Unexpected " + ex.GetType().Name);
    return 1;
}
internal sealed record Expected(DateTimeOffset At, string Fixture);
