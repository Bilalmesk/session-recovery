using System.Text;
using System.Text.Json;
using SessionRecovery.Core;

internal static class PreviewContracts
{
    internal static async Task RunAsync(string root, SnapshotReader reader, Guid id,
        DateTimeOffset now, Action<bool, string> check)
    {
        string home = Directory.CreateDirectory(Path.Combine(root, "review")).FullName;
        string path = Path.Combine(home, "session-review.json");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1, capturedAt = now.AddHours(-2).ToString("O"), stateHash = "v1",
            provenance = new { installationId = id, format = 1 },
            apps = new object[]
            {
                new { name = "Reader", exe = @"C:\Example\Reader.exe",
                    restore = new { x = 10, y = 10, width = 79, height = 80 } },
                new { name = "Editor", exe = @"D:\Example\Write.exe", unsavedWindows = 2,
                    documents = new[] { "sensitive-document" }, args = new[] { "private-argument" },
                    restore = new { x = -1600, y = 0, width = 800, height = 500, maximized = true },
                    desktopId = Guid.NewGuid() },
                new { name = "Player", exe = @"C:\Example\Film.exe", startMinimized = true,
                    restore = new { x = 42, y = 10, width = 450, height = 500 },
                    media = new { file = "private-file", position = 90 } },
                new { name = "Editor", exe = @"C:\Example\Other.exe", unsavedWindows = 1 }
            },
            explorer = new[] { @"C:\Private-parent\Folder" },
            browsers = new[] { new { name = "Browser", profiles = new object[]
            {
                new { tabs = new[] { new { url = "https://private-tab.invalid/" } } },
                new { tabs = new object[0] }
            } } },
            remote = new object[]
            {
                new { kind = "rdp", target = "private-host" },
                new { kind = "putty", session = "private-session" }
            },
            devWorkspaces = new[] { new { kind = "terminal", tool = "Terminal",
                folders = new[] { "folder-one", "folder-two" } } },
            monitors = new[] { new { x = -1600, y = 0 } }
        });
        File.WriteAllBytes(path, bytes);
        var originalWrite = File.GetLastWriteTimeUtc(path);
        var selected = (await reader.LoadAsync(home, id, now)).Rows.Single();
        var order = new[] { "film.EXE", "player" };
        var request = new PreviewOptions { LaunchOrder = order, ForceRunningApps = true };
        var pending = reader.ReadPreviewAsync(home, selected, request, id, now);
        order[0] = "reader";
        var preview = await pending;
        check(preview.Status == PreviewStatus.Available && !preview.RequiresConfirmation, "review local provenance");
        check(preview.Options.ForceRunningApps && preview.Options.SavePreRestoreSnapshot &&
              preview.Options.DeduplicateTabs && preview.Options.TabMode == TabMode.Smart, "preview flags");
        check(preview.Targets.Count == 9 && preview.MonitorCount == 1, "all target categories and monitors");
        check(preview.Targets.Take(4).Select(x => x.SourceIndex).SequenceEqual(new[] { 2, 1, 3, 0 }),
            "unique launch priorities, then unsaved work, then original order");
        var player = preview.Targets[0];
        var editor = preview.Targets[1];
        check(player.StartMinimized && player.Placement is null && player.HasMedia, "minimized suppresses placement");
        check(editor is { UnsavedWindows: 2, ArgumentCount: 1, DocumentCount: 1, HasVirtualDesktop: true } &&
              editor.Placement == new WindowPlacement(-1600, 0, 800, 500, true), "app placement and metadata");
        check(preview.Targets[3].Placement is null, "small placement ignored");
        check(preview.Targets[4] is { Kind: TargetKind.Folder, Label: "Folder" }, "folder leaf only");
        check(preview.Targets[5] is { Kind: TargetKind.Browser, ProfileCount: 2, TabCount: 1 }, "browser profiles");
        check(preview.Targets[6] is { Kind: TargetKind.Workspace, TabCount: 2, FolderCount: 2 }, "legacy terminal folders");
        check(preview.Targets[7].Label == "RDP" && preview.Targets[8].Label == "PuTTY", "remote kind only");
        var output = JsonSerializer.Serialize(preview);
        check(!output.Contains("private-", StringComparison.OrdinalIgnoreCase) && !output.Contains("sensitive-"),
            "no raw arguments, source paths, tab URLs, documents or remote targets in metadata");
        var reduced = await reader.ReadPreviewAsync(home, selected,
            new PreviewOptions { TabMode = TabMode.None, RestoreVirtualDesktops = false, RestoreWindowPositions = false }, id, now);
        check(reduced.Targets.All(x => x.Kind != TargetKind.Browser && !x.HasVirtualDesktop && x.Placement == null),
            "tab, position and virtual desktop preferences");
        var noBrowser = await reader.ReadPreviewAsync(home, selected, new PreviewOptions { RestoreBrowsers = false }, id, now);
        check(noBrowser.Targets.All(x => x.Kind != TargetKind.Browser), "browser master switch");
        check((await reader.ReadPreviewAsync(home, selected, installationId: Guid.NewGuid(), now: now)).RequiresConfirmation,
            "provenance rechecked on selection");
        var untrusted = (await reader.LoadAsync(home, null, now)).Rows.Single();
        check((await reader.ReadPreviewAsync(home, untrusted, installationId: id, now: now)).RequiresConfirmation,
            "previously untrusted selection cannot become trusted");
        check(File.GetLastWriteTimeUtc(path) == originalWrite && File.ReadAllBytes(path).SequenceEqual(bytes),
            "preview does not rewrite the snapshot");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            await reader.ReadPreviewAsync(home, selected, cancellationToken: cancelled.Token);
            throw new Exception("Expected preview cancellation.");
        }
        catch (OperationCanceledException) { check(true, "preview cancellation"); }

        var imported = Encoding.UTF8.GetString(bytes).Insert(1, "\"imported\":true,");
        File.WriteAllText(path, imported);
        File.SetLastWriteTimeUtc(path, originalWrite);
        var importedRow = (await reader.LoadAsync(home, id, now)).Rows.Single();
        var importedReview = await reader.ReadPreviewAsync(home, importedRow, installationId: id, now: now);
        check(importedReview.RequiresConfirmation && importedReview.Status == PreviewStatus.Available,
            "even a matching imported snapshot needs review");
        var replaced = imported.Replace("Reader", "Writer");
        File.WriteAllText(path, replaced);
        File.SetLastWriteTimeUtc(path, originalWrite);
        var stale = await reader.ReadPreviewAsync(home, importedRow, installationId: id, now: now);
        check(stale.Status == PreviewStatus.SourceChanged && stale.Targets.Count == 0 && stale.RequiresConfirmation,
            "different bytes under same name and length");
        File.Delete(path);
        var missing = await reader.ReadPreviewAsync(home, importedRow);
        check(missing.Status == PreviewStatus.SourceUnavailable && missing.Targets.Count == 0, "missing selection");

        var absent = await reader.ReadPreviewAsync(Path.Combine(home, "absent"), importedRow);
        check(absent.Status == PreviewStatus.SourceUnavailable && absent.Targets.Count == 0, "missing directory");
        byte[] invalidUtf8 = [.."{\"unused\":\""u8, 0xFF, .."\",\"capturedAt\":\"2026-12-15T00:00:00Z\"}"u8];
        File.WriteAllBytes(path, invalidUtf8);
        var invalid = (await reader.LoadAsync(home, id, now)).Rows.Single();
        check(invalid.Status == SnapshotStatus.Corrupt && invalid.Issues.Contains(SnapshotIssue.InvalidJson),
            "reject invalid UTF-8 even in an unindexed field");

        CapturePause Pause(string raw) => CapturePause.Parse(Encoding.UTF8.GetBytes(raw), now);
        check(CapturePause.Parse(null, now).State == PauseState.NotPaused, "no marker");
        check(!Pause("""{"paused":false}""").IsPaused, "disabled marker");
        check(Pause("""{"paused":true}""") is { IsPaused: true, PausedAt: null, ResumeAt: null }, "legacy pause");
        check(Pause("""{"paused":true,"pausedAt":"2026-12-15T15:00:00+01:00","resumeAt":"2026-12-15T16:00:00"}""")
              is { IsPaused: true } timed && timed.PausedAt == now.AddHours(-1) && timed.ResumeAt == now.AddHours(1),
              "timed pause and unspecified UTC input");
        check(Pause("""{"paused":true,"resumeAt":"2026-12-15T15:00:00Z"}""").State == PauseState.Expired,
            "exact expiry, no deletion");
        check(Pause("""{"paused":true,"resumeAt":"invalid"}""") is { IsPaused: true, InvalidTimestamp: true },
            "malformed expiry retains explicit pause");
        check(Pause("{").State == PauseState.Invalid && !Pause("{").IsPaused,
            "torn marker is visible, never interpreted as a permanent pause");
        check(Pause("""{"paused":true,"Paused":false}""").State == PauseState.Invalid,
            "ambiguous pause rejected");
    }
}
