using System.Globalization;
using SessionRecovery.Core;

namespace SessionRecovery.Control;

// The commands that must answer when the app is not running. They open the same capture profile the
// Studio opens - the one the shipped build selects, "Session Recovery Studio 5.3 Data" - so they
// read the data the app writes rather than a copy of it. A command that answers from the wrong
// folder is worse than one that refuses, so the profile is named in status output.
internal static class LocalReports
{
    internal static int Run(string command, Action<string> write, bool apply)
    {
        LocalCaptureStore store;
        try
        {
            store = LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or PlatformNotSupportedException or ArgumentException)
        {
            write($"The capture profile could not be opened: {exception.Message}");
            return 1;
        }

        try
        {
            return command switch
            {
                "status" => Status(store, write),
                "storage-health" => StorageHealth(store, write),
                "confidence" => Confidence(store, write),
                "verify" => Verify(store, write),
                "storage-cleanup" => StorageCleanup(store, write, apply),
                _ => NotBuilt(command, write)
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidOperationException or NotSupportedException)
        {
            write($"{command} could not read the capture profile: {exception.Message}");
            return 1;
        }
    }

    private static int Status(LocalCaptureStore store, Action<string> write)
    {
        var overview = store.Overview(default);
        var rows = store.List(default);
        var protection = DesktopPreferenceStore.ForCurrentUser().Read().Protection;
        write("Session Recovery status");
        write($"  Snapshots:       {rows.Count} ({Megabytes(overview.Bytes)})");
        write("  Latest snapshot: " + Latest(rows));
        write($"  Background:      {(protection.Enabled ? "on, every " + protection.MaxAgeHours + "h guard" : "off")}");
        write($"  Data folder:     {store.Root}");
        return 0;
    }

    private static int StorageHealth(LocalCaptureStore store, Action<string> write)
    {
        var overview = store.Overview(default);
        var rows = store.List(default);
        write("Session Recovery storage health");
        write($"  Snapshots:        {rows.Count} ({Megabytes(overview.Bytes)})");
        write($"  Unreadable:       {overview.Unreadable}");
        write($"  Partial files:    {overview.Partials}");
        write($"  Data folder:      {store.Root}");
        foreach (var row in rows.Where(row => row.Status != LocalCaptureStatus.Ready))
            write($"    {row.Status}: capture {row.Id:N} captured {(row.CapturedAt is { } at ? at.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "unknown")}");
        return 0;
    }

    private static int Confidence(LocalCaptureStore store, Action<string> write)
    {
        var overview = store.Overview(default);
        string grade = overview.Score switch
        {
            >= 90 => "Excellent", >= 75 => "Good", >= 55 => "Fair", >= 30 => "Poor", _ => "Critical"
        };
        write("Session Recovery confidence");
        write($"  Score: {overview.Score}");
        write($"  Grade: {grade}");
        foreach (string finding in overview.Findings) write($"  finding: {finding}");
        return 0;
    }

    private static int Verify(LocalCaptureStore store, Action<string> write)
    {
        var report = SnapshotVerification.Evaluate(store, default);
        write("Session Recovery snapshot verification");
        write($"  Snapshots: {report.Total}");
        write($"  {report.Verified} verified, {report.Warnings} warning(s), {report.Corrupt} corrupt");
        foreach (var item in report.Items.Where(item => item.Status != SnapshotVerificationStatus.Verified))
            write($"  {item.Status}: {item.Id:N} - {item.Reason}");
        // A script that checks its own data wants to branch on this, so corrupt captures are a
        // non-zero exit rather than a line of text it would have to parse.
        return report.Corrupt > 0 ? 1 : 0;
    }

    private static int StorageCleanup(LocalCaptureStore store, Action<string> write, bool apply)
    {
        var plan = store.QuarantineReport(default, apply);
        if (!apply)
        {
            write("Session Recovery storage cleanup (report only, nothing was touched)");
            write($"  Would quarantine: {plan.Files} file(s)");
            write($"  Would free:       {Kilobytes(plan.Bytes)}");
            write("  Run again with -Apply to do it.");
            return 0;
        }
        write("Session Recovery storage cleanup");
        write($"  Quarantined:      {plan.Files} file(s)");
        write($"  Freed:            {Kilobytes(plan.Bytes)}");
        return 0;
    }

    private static int NotBuilt(string command, Action<string> write)
    {
        write($"{command} is not built yet. This build answers status, storage-health and confidence locally, and the eight commands that reach the running app.");
        return 1;
    }

    private static string Latest(IReadOnlyList<LocalCaptureSummary> rows)
    {
        // A capture with no timestamp never wins, and a profile where none of them has one says so
        // instead of claiming there is no capture at all - those are different facts and only one
        // of them is worth a person's next five minutes.
        var stamps = rows.Select(row => row.CapturedAt).OfType<DateTimeOffset>().ToArray();
        if (stamps.Length == 0)
            return rows.Count == 0 ? "none yet" : $"none of the {rows.Count} capture(s) has a timestamp";
        var minutes = (int)Math.Max(0, (DateTimeOffset.Now - stamps.Max()).TotalMinutes);
        return $"{minutes} minute(s) ago";
    }

    private static string Kilobytes(long bytes) =>
        (bytes / 1024.0).ToString("N1", CultureInfo.InvariantCulture) + " KB";

    private static string Megabytes(long bytes) =>
        (bytes / (1024.0 * 1024.0)).ToString("N1", CultureInfo.InvariantCulture) + " MB";
}
