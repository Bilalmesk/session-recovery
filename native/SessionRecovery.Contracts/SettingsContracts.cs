using System.Text;
using System.Text.Json;
using SessionRecovery.Core;

internal static class SettingsContracts
{
    internal static async Task RunAsync(string fixtures, Action<bool, string> check)
    {
        var home = Path.Combine(fixtures, "settings");
        var path = Path.Combine(home, "config.json");
        var reader = new LegacySettingsReader();
        var absentHome = await reader.ReadAsync(home);
        check(absentHome.Status == SettingsReadStatus.Missing && !Directory.Exists(home), "settings: no home creation");
        Directory.CreateDirectory(home);
        // Ignore both interrupted-write artifacts without adopting them.
        File.WriteAllText(path + ".tmp", """{"language":"ar"}""");
        File.WriteAllText(path + ".bak", """{"language":"fr"}""");
        var defaults = await reader.ReadAsync(home);
        check(defaults.Status == SettingsReadStatus.Missing && defaults.FallbackFields.Count == 0 &&
            defaults.UnknownFieldCount == 0 && !File.Exists(path), "settings: missing primary ignores temporary and backup files");
        check(defaults.Appearance == new SettingsAppearance("Aurora", "en", true), "settings: appearance defaults");
        check(defaults.Schedule == new SettingsSchedule(3, RecoveryPrompt.CrashOnly, true, true, 15,
            true, true, 20, 200, true, true, true), "settings: scheduling defaults");
        check(defaults.Retention == new SettingsRetention(48, 0, true, 7, 30, 3, 0, 0),
            "settings: retention defaults");
        check(defaults.Capture == new SettingsCapture(true, true, true, 24, false, false,
            true, UrlRedactionMode.Full, false, false, true), "settings: capture and privacy defaults");
        check(defaults.Restore == new SettingsRestore(72, true, true, BrowserRestoreMode.Smart,
            true, true, true, 0, 0, 0, 0), "settings: restore defaults");
        check(defaults.Exclusions == new SettingsExclusions(0, 0, 0), "settings: exclusion defaults");

        Task<SettingsSummary> Read(byte[] bytes)
        {
            File.WriteAllBytes(path, bytes);
            return reader.ReadAsync(home);
        }
        Task<SettingsSummary> Json(string json) => Read(Encoding.UTF8.GetBytes(json));

        var empty = await Json("{}");
        check(empty.Status == SettingsReadStatus.Loaded && empty.Schedule == defaults.Schedule &&
            empty.Capture == defaults.Capture, "settings: absent keys use legacy defaults");

        // Every known setting overridden, abbreviated collections use existing
        // PowerShell shapes, secrets/paths are placeholders never in the report.
        const string saved = """
            {
              "snapshotIntervalMinutes":10,"keepSnapshots":100,"keepSnapshotDays":31,
              "tieredRetention":false,"keepHourlyDays":0,"keepDailyDays":39,
              "promptOnLogon":"never","maxRestoreAgeHours":120,"restoreBrowsers":false,
              "restoreWindowPositions":false,"defaultTabMode":"Captured","deduplicateTabs":false,
              "captureBrowserTabs":false,"captureApproximateTabs":false,"captureMediaPlayers":false,
              "tabHistoryLookbackHours":1,"showNotifications":false,"STARTwithWindows":false,
              "desktopShortcut":false,"theme":" light ","language":"AR",
              "pauseWhenIdleMinutes":0,"pauseOnFullscreen":false,"pauseOnLowBattery":false,
              "lowBatteryPercent":99,"minFreeDiskSpaceMB":0,"captureHotkey":false,
              "autoExportFolder":"Z:\\Données\\PRIVATE-SAMPLE","captureThumbnails":true,
              "redactUrls":false,"redactUrlMode":"safe","compressSnapshots":true,
              "encryptSnapshots":true,"eventSnapshots":false,"hibernateGuard":false,
              "keepHibernateCheckpoints":50,"savePreRestoreSnapshot":false,
              "captureDevWorkspaces":false,"restoreVirtualDesktops":false,
              "launchOrder":"PRIVATE-SAMPLE.exe","appLaunchDelays":{"PRIVATE-SAMPLE":4},
              "launchWaits":{"Editor":"PRIVATE-SAMPLE after 2"},"workspaces":[{}],
              "excludeApps":["PRIVATE-SAMPLE.exe","Draft*"],
              "excludeFolders":["Z:\\مسودات\\PRIVATE-SAMPLE"],
              "excludeUrls":"https://example.invalid/?token=PRIVATE-SAMPLE",
              "pinnedSnapshots":"session-example.json.gz",
              "snapshotNotes":{"session-example.json.gz":"PRIVATE-SAMPLE"},
              "futureField":{"raw":["PRIVATE-SAMPLE",null,{"nest":5}]}
            }
            """;
        var bytes = Encoding.UTF8.Preamble.ToArray().Concat(Encoding.UTF8.GetBytes(saved)).ToArray();
        File.WriteAllBytes(path, bytes);
        var mtime = new DateTime(2026, 12, 9, 2, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, mtime);
        var modified = File.GetLastWriteTimeUtc(path);
        var filesBefore = Directory.GetFiles(home).Order().ToArray();
        var config = await reader.ReadAsync(home);
        check(config.Status == SettingsReadStatus.Loaded && config.FallbackFields.Count == 0 &&
            config.UnknownFieldCount == 1 && !config.HasSchemaMarker, "settings: 48 known legacy keys plus opaque nested extra");
        check(config.Appearance == new SettingsAppearance("Daylight", "ar", false) &&
            config.Appearance.IsRightToLeft, "settings: theme alias, Arabic and case-insensitive keys");
        check(config.Schedule == new SettingsSchedule(10, RecoveryPrompt.Never, false, false, 0,
            false, false, 99, 0, false, false, false), "settings: schedule preferences and explicit disabling");
        check(config.Retention == new SettingsRetention(100, 31, false, 0, 39, 50, 1, 1),
            "settings: retention and pin/note summary");
        check(config.Capture == new SettingsCapture(false, false, false, 1, true, true,
            false, UrlRedactionMode.Safe, true, true, false), "settings: privacy and capture overrides");
        check(config.Restore == new SettingsRestore(120, false, false, BrowserRestoreMode.Captured, false,
            false, false, 1, 1, 1, 1), "settings: restore modes and legacy maps");
        check(config.Exclusions == new SettingsExclusions(2, 1, 1), "settings: string and array exclusion forms");
        check(!JsonSerializer.Serialize(config).Contains("PRIVATE-SAMPLE") &&
            !config.ToString().Contains("PRIVATE-SAMPLE"), "settings: no private text in serialized summary or diagnostics");
        check(bytes.SequenceEqual(File.ReadAllBytes(path)) && File.GetLastWriteTimeUtc(path) == modified &&
            filesBefore.SequenceEqual(Directory.GetFiles(home).Order()), "settings: all original bytes, mtime and entries remain");

        foreach (var encoding in new Encoding[] { Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            var utf16 = await Read([..encoding.GetPreamble(), ..encoding.GetBytes("""{"language":"fr","theme":"Sakura (light)"}""")]);
            check(utf16.Status == SettingsReadStatus.Loaded && utf16.Appearance.Theme == "Sakura" &&
                utf16.Appearance.Language == "fr", "settings: BOM-tagged UTF-16 Windows edits");
        }
        foreach (var language in new[] { "en", "ar", "fr", "es", "de", "pt", "ru", "zh", "tr" })
            check((await Json($$"""{"language":"{{language}}"}""")).Appearance.Language == language,
                "settings: known legacy language key");
        foreach (var theme in new[] { "Aurora", "Daylight", "Midnight", "Forest", "Ember", "Neon", "Sakura",
                                        "Paper", "Synthwave", "Voltage", "Frostbite", "Magma", "Aqua", "Solar" })
            check((await Json($$"""{"theme":"{{theme}}"}""")).Appearance.Theme == theme,
                "settings: known legacy theme key");

        var partial = await Json("""
            {
              "lang":null,"language":"zz","theme":"Unknown Theme","promptOnLogon":null,
              "snapshotIntervalMinutes":" 9 ","keepSnapshots":0,"captureThumbnails":"true",
              "lowBatteryPercent":101,"keepHibernateCheckpoints":100,"maxRestoreAgeHours":-1,
              "redactUrls":"false","redactUrlMode":"oops","encryptSnapshots":true,
              "defaultTabMode":"1","excludeApps":["real",null,"",false],
              "excludeUrls":null,"excludeFolders":"  ","autoExportFolder":{},
              "snapshotNotes":{"../secret":"draft","session-example.json.gz":"\u001a  ","session-02.json":"note"}
            }
            """);
        check(partial.Status == SettingsReadStatus.LoadedWithWarnings && partial.UnknownFieldCount == 1 &&
            partial.FallbackFields.ToHashSet(StringComparer.Ordinal).SetEquals(new[]
            {
                "language", "theme", "keepSnapshots", "captureThumbnails", "lowBatteryPercent",
                "keepHibernateCheckpoints", "maxRestoreAgeHours", "redactUrls", "redactUrlMode",
                "defaultTabMode", "excludeApps", "autoExportFolder", "snapshotNotes"
            }), "settings: invalid known fields flagged, null and unknown do not override defaults");
        check(partial.Appearance == defaults.Appearance && partial.Schedule.CaptureIntervalMinutes == 9 &&
            partial.Schedule.LogonPrompt == RecoveryPrompt.CrashOnly && partial.Retention.KeepSnapshots == 48,
            "settings: per-field fallbacks and invariant integer string");
        check(partial.Capture is { RedactUrls:true, RedactionMode:UrlRedactionMode.Full, Encryption:true, Thumbnails:false }
            && partial.Exclusions == new SettingsExclusions(1, 0, 0) && partial.Retention.NoteCount == 1,
            "settings: malformed privacy knobs never unredact, keep legitimate setting and count");
        check(partial.Restore.TabMode == BrowserRestoreMode.Smart && partial.Restore.MaxAgeHours == 72,
            "settings: enum-number string and out-of-range age not applied");

        var future = await Json("""{"schemaVersion":7,"unknown":{"code":"opaque"},"language":"de","startWithWindows":false}""");
        check(future.Status == SettingsReadStatus.LoadedWithWarnings && future.UnknownFieldCount == 1 &&
            future.HasSchemaMarker && future.DeclaredSchemaVersion == 7 && future.Appearance.Language == "de" &&
            !future.Schedule.StartWithWindowsPreference && future.FallbackFields.Count == 0,
            "settings: version marker observed but not interpreted as supported schema");
        var futureInvalid = await Json("""{"schemaVersion":{"secret":"keep"},"language":null}""");
        check(futureInvalid.Status == SettingsReadStatus.LoadedWithWarnings && futureInvalid.HasSchemaMarker &&
            futureInvalid.DeclaredSchemaVersion is null && futureInvalid.Appearance.Language == "en",
            "settings: opaque schema marker untouched");

        foreach (var invalid in new[] { "", "{ truncated", "[]", "null", "123",
                """{"theme":"Dark","theme":"Light"}""", """{"redactUrls":true,"REDACTURLS":false}""",
                """{"language":"\uD800"}""", """{"extra":{"nested":true,"nested":false}}""" })
        {
            var failed = await Json(invalid);
            check(failed.Status == SettingsReadStatus.Invalid && failed.Capture == defaults.Capture &&
                failed.Schedule == defaults.Schedule, "settings: invalid root or ambiguity uses display defaults");
        }
        check((await Read([0x7B,0x22,0xff,0x22,0x7D])).Status == SettingsReadStatus.Invalid,
            "settings: malformed UTF-8 refused");
        check((await Read([0xff,0xfe,0x7B])).Status == SettingsReadStatus.Invalid, "settings: malformed UTF-16 refused");
        check((await Read(new byte[1024 * 1024 + 1])).Status == SettingsReadStatus.SizeLimit,
            "settings: bounded file read");
        if (OperatingSystem.IsWindows())
        {
            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            check((await reader.ReadAsync(home)).Status == SettingsReadStatus.Unreadable,
                "settings: file in use fails without trying the backup");
        }
        var other = Directory.CreateDirectory(Path.Combine(fixtures, "non-file-settings"));
        Directory.CreateDirectory(Path.Combine(other.FullName, "config.json"));
        check((await reader.ReadAsync(other.FullName)).Status == SettingsReadStatus.Unreadable,
            "settings: config path is a directory");
        if (!OperatingSystem.IsWindows())
        {
            var linked = Directory.CreateDirectory(Path.Combine(fixtures, "linked-settings"));
            File.CreateSymbolicLink(Path.Combine(linked.FullName, "config.json"), path);
            check((await reader.ReadAsync(linked.FullName)).Status == SettingsReadStatus.Unreadable,
                "settings: refuse linked config");
            string alias = Path.Combine(fixtures, "home-alias");
            Directory.CreateSymbolicLink(alias, home);
            check((await reader.ReadAsync(alias + Path.DirectorySeparatorChar)).Status == SettingsReadStatus.Unreadable,
                "settings: refuse linked home even with trailing separator");
        }

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            await reader.ReadAsync(home, cancelled.Token);
            throw new Exception("Expected settings read cancellation.");
        }
        catch (OperationCanceledException) { check(true, "settings: cancel without exposing partial result"); }
    }
}
