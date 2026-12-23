using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SessionRecovery.Core;

public enum LegacyImportStatus { Imported, AlreadyPresent, Unreadable, Unsupported, NoTargets, LimitReached }

public sealed record LegacyImportItem(string FileName, LegacyImportStatus Status, DateTimeOffset? CapturedAt,
    int Apps, int Folders, int Tabs, Guid? CaptureId);

public sealed record LegacyImportReport(int Files, int Imported, int AlreadyPresent, int Unreadable, int Unsupported,
    int NoTargets, int LimitReached, int Apps, int Folders, int Tabs, int SkippedBrowsers, IReadOnlyList<LegacyImportItem> Items)
{
    public bool AnythingImported => Imported > 0;
    /// <summary>Counts only; the report never carries a snapshot path or a captured target path.</summary>
    public string Summary
    {
        get
        {
            if (Files == 0) return "No Session Recovery 4.x snapshots were found.";
            var text = FormattableString.Invariant(
                $"{Files} snapshot(s) read: {Imported} imported, {AlreadyPresent} already present, {Unreadable + Unsupported} unreadable, {NoTargets} without launchable items.");
            if (LimitReached > 0)
                text += FormattableString.Invariant($" {LimitReached} left out so new captures still have room.");
            return SkippedBrowsers == 0 ? text
                : text + FormattableString.Invariant($" {SkippedBrowsers} browser(s) had no local executable and were left out.");
        }
    }
}

/// <summary>
/// Reads the PowerShell product's snapshot folder and copies what it can verify into this store.
/// The legacy folder is opened read-only and is never renamed, rewritten, deleted or quarantined,
/// so the 4.x app keeps its own history exactly as it was.
/// </summary>
public static class LegacyImport
{
    internal const int MaxFiles = 4096;
    private static readonly JsonDocumentOptions Json = new() { AllowDuplicateProperties = false, MaxDepth = 32 };

    /// <summary>The 4.x home for the current account, offered for review. Nothing is opened here.</summary>
    public static string? DiscoverHome()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(local)) return null;
        var home = Path.Combine(local, "SessionRecovery");
        return Directory.Exists(Path.Combine(home, "snapshots")) ? home : null;
    }

    public static string SnapshotsUnder(string legacyHome)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(legacyHome);
        return Path.Combine(Path.GetFullPath(legacyHome), "snapshots");
    }

    /// <summary>
    /// Imports every readable legacy snapshot into <paramref name="store"/>. A snapshot that cannot be
    /// verified is counted and skipped, never repaired in place. Snapshots already imported (same capture
    /// instant) are not copied twice, so running this again is safe.
    /// </summary>
    public static async Task<LegacyImportReport> ImportAsync(LocalCaptureStore store, string legacySnapshotDirectory,
        IProgress<int>? progress = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(legacySnapshotDirectory);
        var directory = Path.GetFullPath(legacySnapshotDirectory);
        if (!Directory.Exists(directory))
            return new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, []);

        var files = Directory.EnumerateFiles(directory, "session-*.json*", new EnumerationOptions
        {
            MatchCasing = MatchCasing.CaseInsensitive,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System
        }).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).Take(MaxFiles + 1).ToArray();

        // A capture is a duplicate only when both its instant and its content already exist.
        // Two snapshots written in the same second are different captures and both must survive.
        var present = new HashSet<(DateTimeOffset At, string Content)>();
        foreach (var row in store.List(token))
        {
            if (!row.Imported || row.CapturedAt is not { } at) continue;
            try
            {
                if (store.Read(row.Id, row.SourceSha256) is { } existing)
                    present.Add((existing.CapturedAt.ToUniversalTime(), Signature(existing.Targets)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or System.Security.Cryptography.CryptographicException)
            { /* an unreadable record cannot prove a duplicate; a new copy is the safe answer */ }
        }
        int remaining = store.ImportCapacity;

        var items = new List<LegacyImportItem>();
        int imported = 0, already = 0, unreadable = 0, unsupported = 0, empty = 0, limited = 0, apps = 0, folders = 0, tabs = 0, skippedBrowsers = 0;
        var reader = new SnapshotReader();
        int index = 0;
        foreach (var path in files)
        {
            token.ThrowIfCancellationRequested();
            if (index >= MaxFiles) { limited++; continue; }
            progress?.Report(++index);
            var name = Path.GetFileName(path);
            LegacyImportItem Item(LegacyImportStatus status, DateTimeOffset? at = null, int a = 0, int f = 0, int t = 0, Guid? id = null)
                => new(name, status, at, a, f, t, id);

            Parsed parsed;
            try { parsed = Parse(reader, path, token); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                or InvalidOperationException or FormatException or NotSupportedException)
            {
                if (ex is JsonException or FormatException or InvalidOperationException or NotSupportedException) unsupported++;
                else unreadable++;
                items.Add(Item(ex is JsonException or FormatException or InvalidOperationException or NotSupportedException
                    ? LegacyImportStatus.Unsupported : LegacyImportStatus.Unreadable));
                continue;
            }

            if (parsed.CapturedAt is not { } capturedAt)
            { items.Add(Item(LegacyImportStatus.Unsupported)); unsupported++; continue; }
            skippedBrowsers += parsed.SkippedBrowsers;
            if (parsed.Targets.Count == 0)
            { items.Add(Item(LegacyImportStatus.NoTargets, capturedAt)); empty++; continue; }
            var identity = (capturedAt, Signature(parsed.Targets));
            if (present.Contains(identity))
            { items.Add(Item(LegacyImportStatus.AlreadyPresent, capturedAt, parsed.Apps, parsed.Folders, parsed.Tabs)); already++; continue; }
            if (remaining <= 0)
            { items.Add(Item(LegacyImportStatus.LimitReached, capturedAt, parsed.Apps, parsed.Folders, parsed.Tabs)); limited++; continue; }

            LocalCaptureSnapshot? saved;
            try { saved = store.ImportLegacy(parsed.Targets, capturedAt, token); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException
                or ArgumentException or NotSupportedException)
            { items.Add(Item(LegacyImportStatus.Unreadable, capturedAt)); unreadable++; continue; }

            if (saved is null)
            { items.Add(Item(LegacyImportStatus.LimitReached, capturedAt, parsed.Apps, parsed.Folders, parsed.Tabs)); limited++; continue; }

            present.Add(identity);
            remaining--;
            imported++;
            apps += parsed.Apps; folders += parsed.Folders; tabs += parsed.Tabs;
            items.Add(Item(LegacyImportStatus.Imported, capturedAt, parsed.Apps, parsed.Folders, parsed.Tabs, saved.Id));
        }

        return new(files.Length, imported, already, unreadable, unsupported, empty, limited, apps, folders, tabs,
            skippedBrowsers, Array.AsReadOnly(items.ToArray()));
    }

    private sealed record Parsed(DateTimeOffset? CapturedAt, IReadOnlyList<LocalCaptureTarget> Targets,
        int Apps, int Folders, int Tabs, int SkippedBrowsers);

    /// <summary>
    /// What a capture holds, independent of when it was written: kind, path, browser mode, saved
    /// tab lines and window box. Two snapshots with the same instant but different content differ here.
    /// </summary>
    private static string Signature(IReadOnlyList<LocalCaptureTarget> targets) =>
        string.Join("\n", targets.Select(target =>
            $"{target.Kind}|{target.Path.ToUpperInvariant()}|{target.Context?.Browser}|" +
            $"{target.Context?.Position?.X},{target.Context?.Position?.Y},{target.Context?.Position?.Width}," +
            $"{target.Context?.Position?.Height},{target.Context?.Position?.Maximized}|" +
            (target.Context is { } context ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(context.Resources))) : "")));

    /// <summary>
    /// Uses the same reader the Studio already trusts, so a legacy file is decoded exactly like any
    /// other snapshot: SRDP1 envelope, this account's DPAPI, gzip member, UTF-8 JSON. A file that the
    /// reader cannot verify contributes nothing.
    /// </summary>
    private static Parsed Parse(SnapshotReader reader, string path, CancellationToken token)
    {
        Parsed parsed = new(null, [], 0, 0, 0, 0);
        var summary = reader.Read(path, null, DateTimeOffset.Now, token, (_, root) => parsed = Project(root));
        if (!summary.IsReadable)
            throw summary.Status is SnapshotStatus.Unsupported or SnapshotStatus.Corrupt
                ? new JsonException("The legacy snapshot is not a readable session file.")
                : new IOException("The legacy snapshot could not be read for this account.");
        return parsed;
    }

    private static Parsed Project(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("A legacy snapshot must be a JSON object.");

        DateTimeOffset? capturedAt = null;
        if (root.TryGetProperty("capturedAt", out var stamp) && stamp.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(stamp.GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsedStamp) &&
            parsedStamp != default)
            capturedAt = parsedStamp.ToUniversalTime();

        var targets = new List<LocalCaptureTarget>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int apps = 0, folders = 0, tabs = 0, skippedBrowsers = 0;

        foreach (var app in Entries(root, "apps"))
        {
            if (app.ValueKind != JsonValueKind.Object) continue;
            var exe = Text(app, "exe") ?? Text(app, "path");
            if (!LocalCapturePath.IsLocalSyntax(exe, LocalCaptureTargetKind.Application)) continue;
            if (!seen.Add(exe!)) continue;
            targets.Add(new(LocalCaptureTargetKind.Application, exe!) { Context = LegacyAppContext(app) });
            apps++;
        }

        foreach (var browser in Entries(root, "browsers"))
        {
            if (browser.ValueKind != JsonValueKind.Object) continue;
            var exe = Text(browser, "exe") ?? Text(browser, "path");
            if (!LocalCapturePath.IsLocalSyntax(exe, LocalCaptureTargetKind.Application) || !BrowserProfiles.Supported(exe!))
            { skippedBrowsers++; continue; }
            var context = LegacyBrowserContext(browser, ref tabs);
            if (!seen.Add(exe!)) continue;
            targets.Add(new(LocalCaptureTargetKind.Application, exe!) { Context = context });
            apps++;
        }

        foreach (var folder in Entries(root, "explorer"))
        {
            var value = folder.ValueKind == JsonValueKind.String ? folder.GetString()
                : folder.ValueKind == JsonValueKind.Object ? Text(folder, "path") : null;
            if (!LocalCapturePath.IsLocalSyntax(value, LocalCaptureTargetKind.Folder)) continue;
            if (!seen.Add(value!)) continue;
            targets.Add(new(LocalCaptureTargetKind.Folder, value!));
            folders++;
        }

        return new(capturedAt, Array.AsReadOnly(targets.ToArray()), apps, folders, tabs, skippedBrowsers);
    }

    /// <summary>Window placement and unsaved marker, when the legacy entry carries them.</summary>
    private static AppContextData? LegacyAppContext(JsonElement app)
    {
        var box = LegacyBox(app);
        bool unsaved = Bool(app, "unsaved") || Bool(app, "hasUnsavedWork");
        return box is null && !unsaved ? null : new(box, unsaved, 0, "", 0);
    }

    /// <summary>
    /// A legacy browser entry becomes one browser target carrying its saved tabs. A browser the native
    /// product does not know, or one with no local executable, is skipped rather than guessed at.
    /// </summary>
    private static AppContextData LegacyBrowserContext(JsonElement browser, ref int tabs)
    {
        var lines = new List<string>();
        foreach (var profile in Entries(browser, "profiles"))
            foreach (var tab in Entries(profile, "tabs"))
                if (Text(tab, "url") is { Length: > 0 and <= 2000 } url && lines.Count < 150 && !lines.Contains("0\t" + url))
                    lines.Add("0\t" + url);
        tabs += lines.Count;
        // Browser 1 with no saved tab lines asks the browser to restore itself; Browser 2 carries exact URLs.
        return new(LegacyBox(browser), false, lines.Count == 0 ? 1 : 2, string.Join('\n', lines), 0);
    }

    private static WindowBox? LegacyBox(JsonElement element)
    {
        if (!element.TryGetProperty("restore", out var restore) || restore.ValueKind != JsonValueKind.Object) return null;
        if (Number(restore, "width") is not int width || Number(restore, "height") is not int height ||
            Number(restore, "x") is not int x || Number(restore, "y") is not int y) return null;
        return Math.Abs((long)x) <= 200000 && Math.Abs((long)y) <= 200000 && width is >= 48 and <= 32768 && height is >= 32 and <= 32768
            ? new WindowBox(x, y, width, height, Bool(restore, "maximized")) : null;
    }

    private static IEnumerable<JsonElement> Entries(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Take(1024) : [];

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Bool(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static int? Number(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int result)
            ? result : null;
}
