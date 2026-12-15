using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SessionRecovery.Core;

public enum SettingsReadStatus { Missing, Loaded, LoadedWithWarnings, Invalid, Unreadable, SizeLimit }
public enum RecoveryPrompt { Always, CrashOnly, Never }
public enum BrowserRestoreMode { Smart, Captured, Native, None }
public enum UrlRedactionMode { Full, Safe }

public sealed record SettingsAppearance(string Theme, string Language, bool Notifications)
{
    public bool IsRightToLeft => Language == "ar";
}

public sealed record SettingsSchedule(int CaptureIntervalMinutes, RecoveryPrompt LogonPrompt,
    bool StartWithWindowsPreference, bool DesktopShortcutPreference, int IdlePauseMinutes,
    bool PauseOnFullscreen, bool PauseOnLowBattery, int LowBatteryPercent, int MinFreeDiskSpaceMB,
    bool CaptureHotkey, bool EventCaptures, bool HibernateGuard);

public sealed record SettingsRetention(int KeepSnapshots, int KeepSnapshotDays, bool TieredRetention,
    int KeepHourlyDays, int KeepDailyDays, int KeepHibernateCheckpoints, int PinnedCount, int NoteCount);

public sealed record SettingsCapture(bool BrowserTabs, bool ApproximateTabs, bool MediaPlayers,
    int TabHistoryLookbackHours, bool AutoExportFolderConfigured, bool Thumbnails, bool RedactUrls,
    UrlRedactionMode RedactionMode, bool Compression, bool Encryption, bool DeveloperWorkspaces);

public sealed record SettingsRestore(int MaxAgeHours, bool Browsers, bool WindowPositions,
    BrowserRestoreMode TabMode, bool DeduplicateTabs, bool SavePreRestoreSnapshot, bool VirtualDesktops,
    int LaunchOrderCount, int AppLaunchDelayCount, int LaunchWaitCount, int WorkspaceCount);

public sealed record SettingsExclusions(int AppCount, int FolderCount, int UrlCount);

/// <summary>A display-only summary, never an authorization to schedule, delete, capture or restore.</summary>
public sealed record SettingsSummary(SettingsReadStatus Status, SettingsAppearance Appearance,
    SettingsSchedule Schedule, SettingsRetention Retention, SettingsCapture Capture, SettingsRestore Restore,
    SettingsExclusions Exclusions, IReadOnlyList<string> FallbackFields, int UnknownFieldCount,
    bool HasSchemaMarker, int? DeclaredSchemaVersion);

/// <summary>Reads only config.json under an explicitly selected, trusted home. No user-home discovery or writes.</summary>
public sealed class LegacySettingsReader
{
    internal const int MaxBytes = 1024 * 1024;
    private static readonly Encoding LittleEndian = new UnicodeEncoding(false, true, true);
    private static readonly Encoding BigEndian = new UnicodeEncoding(true, true, true);

    public Task<SettingsSummary> ReadAsync(string trustedHome, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(trustedHome);
        return Task.Run(() => Read(trustedHome, cancellationToken), cancellationToken);
    }

    private static SettingsSummary Read(string trustedHome, CancellationToken token)
    {
        byte[]? stored = null;
        byte[]? transcoded = null;
        try
        {
            token.ThrowIfCancellationRequested();
            var home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(trustedHome));
            var homeAttributes = File.GetAttributes(home);
            if ((homeAttributes & FileAttributes.ReparsePoint) != 0 ||
                (homeAttributes & FileAttributes.Directory) == 0)
                return SettingsProjection.Defaults(SettingsReadStatus.Unreadable);

            var path = Path.Combine(home, "config.json");
            var fileAttributes = File.GetAttributes(path);
            if ((fileAttributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
                return SettingsProjection.Defaults(SettingsReadStatus.Unreadable);

            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                       FileShare.Read | FileShare.Delete, bufferSize: 1, FileOptions.SequentialScan))
            {
                long size = file.Length;
                if (size > MaxBytes) return SettingsProjection.Defaults(SettingsReadStatus.SizeLimit);
                stored = new byte[checked((int)size)];
                file.ReadExactly(stored);
                if (file.ReadByte() != -1) return SettingsProjection.Defaults(SettingsReadStatus.Unreadable);
            }

            token.ThrowIfCancellationRequested();
            ReadOnlyMemory<byte> json = stored;
            if (json.Span.StartsWith(Encoding.UTF8.Preamble))
                json = json[3..];
            else if (json.Span.StartsWith(LittleEndian.Preamble) || json.Span.StartsWith(BigEndian.Preamble))
            {
                var encoding = json.Span[0] == 0xFF ? LittleEndian : BigEndian;
                json = transcoded = Encoding.Convert(encoding, Encoding.UTF8, stored, 2, stored.Length - 2);
                if (json.Length > MaxBytes) return SettingsProjection.Defaults(SettingsReadStatus.SizeLimit);
            }

            if (!System.Text.Unicode.Utf8.IsValid(json.Span))
                return SettingsProjection.Defaults(SettingsReadStatus.Invalid);
            using var parsed = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowDuplicateProperties = false,
                MaxDepth = 48
            });
            if (parsed.RootElement.ValueKind != JsonValueKind.Object)
                return SettingsProjection.Defaults(SettingsReadStatus.Invalid);

            var summary = SettingsProjection.Build(parsed.RootElement);
            token.ThrowIfCancellationRequested();
            return summary;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return SettingsProjection.Defaults(SettingsReadStatus.Missing);
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            return SettingsProjection.Defaults(SettingsReadStatus.Invalid);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return SettingsProjection.Defaults(SettingsReadStatus.Unreadable);
        }
        finally
        {
            if (transcoded is not null) CryptographicOperations.ZeroMemory(transcoded);
            if (stored is not null) CryptographicOperations.ZeroMemory(stored);
        }
    }
}
