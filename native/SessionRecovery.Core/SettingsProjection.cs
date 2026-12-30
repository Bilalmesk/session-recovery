using System.Globalization;
using System.Text.Json;

namespace SessionRecovery.Core;

internal sealed class SettingsProjection
{
    // Get-SRDefaultConfig and the Studio's recognized language/theme keys.
    // This is a projection, not the rewrite's eventual catalogue of UI themes.
    private static readonly string[] Languages = ["en", "ar", "fr", "es", "de", "pt", "ru", "zh", "tr"];
    private static readonly (string Key, bool Dark)[] Themes =
    [
        ("Aurora", true), ("Daylight", false), ("Midnight", true), ("Forest", true),
        ("Ember", true), ("Neon", true), ("Sakura", false), ("Paper", false),
        ("Synthwave", true), ("Voltage", true), ("Frostbite", true), ("Magma", true),
        ("Aqua", true), ("Solar", false)
    ];

    private readonly Dictionary<string, JsonElement> fields = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> fallbacks = [];

    internal static SettingsSummary Defaults(SettingsReadStatus status) =>
        new SettingsProjection().Project(status);

    internal static SettingsSummary Build(JsonElement root)
    {
        var projection = new SettingsProjection();
        foreach (var field in root.EnumerateObject())
        {
            // Legacy PSObject property access is case insensitive. Reject
            // ambiguous input rather than preferring one privacy/schedule flag.
            if (!projection.fields.TryAdd(field.Name, field.Value))
                return Defaults(SettingsReadStatus.Invalid);
        }
        return projection.Project(SettingsReadStatus.Loaded);
    }

    private SettingsSummary Project(SettingsReadStatus status)
    {
        var appearance = new SettingsAppearance(Choice("theme", "Aurora", ThemeKey),
            Choice("language", "en", text => Languages.FirstOrDefault(x => EqualsIgnoreCase(x, text))),
            Flag("showNotifications", true));

        var schedule = new SettingsSchedule(Number("snapshotIntervalMinutes", 3, 1),
            Choice("promptOnLogon", RecoveryPrompt.CrashOnly), Flag("startWithWindows", true),
            Flag("desktopShortcut", true), Number("pauseWhenIdleMinutes", 15), Flag("pauseOnFullscreen", true),
            Flag("pauseOnLowBattery", true), Number("lowBatteryPercent", 20, 0, 100),
            Number("minFreeDiskSpaceMB", 200), Flag("captureHotkey", true),
            Flag("eventSnapshots", true), Flag("hibernateGuard", true));

        var retention = new SettingsRetention(Number("keepSnapshots", 48, 1),
            Number("keepSnapshotDays", 0), Flag("tieredRetention", true), Number("keepHourlyDays", 7),
            Number("keepDailyDays", 30), Number("keepHibernateCheckpoints", 3, 1, 50),
            StringCount("pinnedSnapshots"), MapCount("snapshotNotes", IsNote));

        var capture = new SettingsCapture(Flag("captureBrowserTabs", true),
            Flag("captureApproximateTabs", true), Flag("captureMediaPlayers", true),
            Number("tabHistoryLookbackHours", 24, 1), NonEmptyText("autoExportFolder"),
            Flag("captureThumbnails", false), Flag("redactUrls", true),
            Choice("redactUrlMode", UrlRedactionMode.Full), Flag("compressSnapshots", false),
            Flag("encryptSnapshots", false), Flag("captureDevWorkspaces", true));

        var restore = new SettingsRestore(Number("maxRestoreAgeHours", 72, 1),
            Flag("restoreBrowsers", true), Flag("restoreWindowPositions", true),
            Choice("defaultTabMode", BrowserRestoreMode.Smart), Flag("deduplicateTabs", true),
            Flag("savePreRestoreSnapshot", true), Flag("restoreVirtualDesktops", true),
            StringCount("launchOrder"), MapCount("appLaunchDelays", x => TryInteger(x.Value, out _)),
            MapCount("launchWaits", x => IsNonEmptyText(x.Value)), WorkspaceCount());

        var exclusions = new SettingsExclusions(StringCount("excludeApps"), StringCount("excludeFolders"),
            StringCount("excludeUrls"));

        // The legacy config has no schema marker. Surface an explicit version
        // but never infer its semantics or re-save it as the current format.
        bool hasSchemaMarker = fields.Remove("schemaVersion", out var schemaMarker);
        int? declared = hasSchemaMarker && schemaMarker.ValueKind == JsonValueKind.Number &&
            schemaMarker.TryGetInt32(out int version) && version > 0 ? version : null;
        if (status == SettingsReadStatus.Loaded && (fallbacks.Count > 0 || hasSchemaMarker))
            status = SettingsReadStatus.LoadedWithWarnings;

        return new SettingsSummary(status, appearance, schedule, retention, capture, restore, exclusions,
            Array.AsReadOnly(fallbacks.ToArray()), fields.Count, hasSchemaMarker, declared);
    }

    private JsonElement Take(string key) =>
        fields.Remove(key, out var item) && item.ValueKind != JsonValueKind.Null ? item : default;

    private T Fallback<T>(string key, T fallback)
    {
        fallbacks.Add(key); // Fixed, canonical field names only.
        return fallback;
    }

    private bool Flag(string key, bool fallback) => Take(key).ValueKind switch
    {
        JsonValueKind.Undefined => fallback,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => Fallback(key, fallback)
    };

    private int Number(string key, int fallback, int min = 0, int max = int.MaxValue)
    {
        var item = Take(key);
        if (item.ValueKind == JsonValueKind.Undefined) return fallback;
        return TryInteger(item, out int value) && value >= min && value <= max ? value : Fallback(key, fallback);
    }

    private string Choice(string key, string fallback, Func<string, string?> normalize)
    {
        var item = Take(key);
        if (item.ValueKind == JsonValueKind.Undefined) return fallback;
        return item.ValueKind == JsonValueKind.String && normalize(item.GetString()!.Trim()) is string value
            ? value : Fallback(key, fallback);
    }

    private T Choice<T>(string key, T fallback) where T : struct, Enum
    {
        var item = Take(key);
        if (item.ValueKind == JsonValueKind.Undefined) return fallback;
        if (item.ValueKind == JsonValueKind.String)
        {
            var value = item.GetString()!.Trim();
            foreach (T option in Enum.GetValues<T>())
                if (EqualsIgnoreCase(value, option.ToString())) return option;
        }
        return Fallback(key, fallback);
    }

    private bool NonEmptyText(string key)
    {
        var item = Take(key);
        return item.ValueKind switch
        {
            JsonValueKind.Undefined => false,
            JsonValueKind.String => IsNonEmptyText(item),
            _ => Fallback(key, false)
        };
    }

    private int StringCount(string key)
    {
        var item = Take(key);
        if (item.ValueKind == JsonValueKind.Undefined) return 0;
        // Legacy PowerShell @($Config.<name>) also accepts a singleton value.
        if (item.ValueKind == JsonValueKind.String) return IsNonEmptyText(item) ? 1 : 0;
        if (item.ValueKind != JsonValueKind.Array) return Fallback(key, 0);
        int count = 0;
        bool malformed = false;
        foreach (var element in item.EnumerateArray())
        {
            if (IsNonEmptyText(element)) count++;
            else if (element.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) malformed = true;
        }
        return malformed ? Fallback(key, count) : count;
    }

    private int MapCount(string key, Func<JsonProperty, bool> accepts)
    {
        var item = Take(key);
        if (item.ValueKind == JsonValueKind.Undefined) return 0;
        if (item.ValueKind != JsonValueKind.Object) return Fallback(key, 0);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        bool malformed = false;
        foreach (var entry in item.EnumerateObject())
        {
            if (!names.Add(entry.Name)) return Fallback(key, 0);
            if (accepts(entry) && !string.IsNullOrWhiteSpace(entry.Name)) count++;
            else malformed = true;
        }
        return malformed ? Fallback(key, count) : count;
    }

    // The legacy key is reserved in config. Real workspaces are separate files.
    private int WorkspaceCount()
    {
        var item = Take("workspaces");
        return item.ValueKind switch
        {
            JsonValueKind.Undefined => 0,
            JsonValueKind.Array => item.GetArrayLength(),
            _ => Fallback("workspaces", 0)
        };
    }

    private static bool IsNote(JsonProperty note) =>
        note.Name.Length <= 260 && note.Name is not ("." or "..") && !note.Name.Any(c => c is '/' or '\\' or ':' || char.IsControl(c)) &&
        note.Value.ValueKind == JsonValueKind.String &&
        note.Value.GetString()!.Any(c => !char.IsControl(c) && !char.IsWhiteSpace(c));

    private static string? ThemeKey(string text)
    {
        if (EqualsIgnoreCase(text, "dark")) return "Aurora";
        if (EqualsIgnoreCase(text, "light")) return "Daylight";
        foreach (var (key, dark) in Themes)
            if (EqualsIgnoreCase(text, key) || EqualsIgnoreCase(text, $"{key} ({(dark ? "dark" : "light")})")) return key;
        return null;
    }

    private static bool TryInteger(JsonElement element, out int value)
    {
        if (element.ValueKind == JsonValueKind.Number) return element.TryGetInt32(out value);
        return int.TryParse(element.ValueKind == JsonValueKind.String ? element.GetString() : null,
            NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool IsNonEmptyText(JsonElement element) =>
        element.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(element.GetString());

    private static bool EqualsIgnoreCase(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
