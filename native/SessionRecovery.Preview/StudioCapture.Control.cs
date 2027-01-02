#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

public sealed partial class StudioCapture
{
    private DesktopControlServer? _controlServer;

    // Started when the capture surface is built and stopped when it goes away. The pipe holds one
    // instance, so a second surface would find the pipe busy rather than fight over it.
    private void StartControlServer()
    {
        if (_controlServer is not null || DispatcherQueue is not { } queue) return;
        _controlServer = new DesktopControlServer(queue, ActOnControlCommand);
        _controlServer.Start();
        Unloaded += (_, _) =>
        {
            _controlServer?.Stop();
            _controlServer = null;
        };
    }

    // The old control command took a snapshot with no window involved, and a scheduled task is the
    // caller that depends on that. This is the same capture the review page takes once the person
    // confirms, with everything eligible selected, because a command line has nobody to ask. It
    // does not go through the protection path: that one declines whenever background protection is
    // switched off, and a command someone typed is not a background capture.
    private async Task SnapshotFromCommand()
    {
        try
        {
            var service = LocalCaptureService.OpenProfile(_profile);
            var draft = await service.DiscoverAsync(_windowToken);
            if (draft.Items.Count == 0)
            {
                Status.Text = L("Snapshot from the command line found no eligible apps or folders.",
                    "لم يجد الالتقاط من سطر الأوامر تطبيقات أو مجلدات مؤهلة.");
                return;
            }
            var selected = draft.Items.Select(item => item.Index).ToArray();
            var saved = await service.SaveAsync(draft, selected, _windowToken);
            Status.Text = L($"Snapshot saved from the command line: {saved.Targets.Count} item(s).",
                $"حُفظت اللقطة من سطر الأوامر: {saved.Targets.Count} عنصرًا.");
            await RefreshHistoryAsync(Status.Text);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Status.Text = L($"Snapshot from the command line failed: {exception.Message}",
                $"فشل الالتقاط من سطر الأوامر: {exception.Message}");
        }
    }

    // The sentence goes both to the person looking at the window and back along the pipe, so a
    // script that reads the extra field can tell a dispatch from a refusal.
    private string Refuse(string sentence)
    {
        Status.Text = sentence;
        return sentence;
    }

    // Runs on the UI thread, where a click runs. Every refusal is a sentence in the status line:
    // the wire answers "accepted" as soon as the command is queued - that is the old contract and
    // it means accepted-for-dispatch, not done - so the only place a person can learn that the
    // command did not run is here, and silence there would be a lie a script believes.
    private string? ActOnControlCommand(string command, string name)
    {
        switch (command)
        {
            case "snapshot":
                // The old command took a snapshot in the background, with no window involved, and a
                // scheduled task is the caller that depends on it. Driving the review page instead
                // would have made the command fail whenever the page was not open, which is not what
                // the old product did and not what a script needs.
                _ = SnapshotFromCommand();
                return null;
            case "pause":
            case "resume":
                if (_preferences is not { } prefs || !prefs.Protection.Enabled)
                {
                    return Refuse(L("Automatic protection is off, so there is nothing to pause or resume.",
                        "الحماية التلقائية متوقفة، فلا شيء لإيقافه أو استئنافه."));
                }
                if ((command == "pause") == prefs.Protection.Paused(DateTimeOffset.UtcNow)) return null;
                TogglePause();
                return null;
            case "restore-latest":
            {
                if (!_visiblePage || _phase != Phase.History)
                    return Refuse(L("Restore could not run from the command line: the capture page is not open.",
                        "تعذّرت الاستعادة من سطر الأوامر: صفحة الالتقاط غير مفتوحة."));
                if (_allRows.FirstOrDefault(row => row.CanRestore) is not { } newest)
                    return Refuse(L("There is no readable snapshot to restore.", "لا لقطة مقروءة للاستعادة."));
                History.SelectedItem = newest;
                OpenRestoreClicked(this, null!);
                return null;
            }
            case "undo-restore":
                UndoClicked(this, null!);
                return null;
            case "workspace-save":
            case "workspace-delete":
                return WorkspaceCommand(command, name);
            case "workspace-restore":
            {
                if (string.IsNullOrWhiteSpace(name))
                    return Refuse(L("workspace-restore needs a name.", "يحتاج workspace-restore إلى اسم."));
                var match = _allRows.FirstOrDefault(row =>
                    _preferences?.Items.GetValueOrDefault(RowKey(row) ?? "")?.Workspace == name);
                if (match is null || !match.CanRestore)
                    return Refuse(L($"No workspace is named \"{name}\".", $"لا توجد مساحة عمل باسم \"{name}\"."));
                if (!_visiblePage || _phase != Phase.History)
                    return Refuse(L("Restore could not run from the command line: the capture page is not open.",
                        "تعذّرت الاستعادة من سطر الأوامر: صفحة الالتقاط غير مفتوحة."));
                History.SelectedItem = match;
                OpenRestoreClicked(this, null!);
                return null;
            }
            default:
                _ = name;
                return Refuse(L($"The command line does not run \"{command}\" yet. Nothing changed.",
                    $"سطر الأوامر لا ينفّذ \"{command}\" بعد. لم يتغير شيء."));
        }
    }

    // A named workspace in the port is an annotation on a capture, so saving one is naming the
    // selected capture and deleting one is taking the name away - the same two things the organizer
    // dialog does, with the name coming from the command line instead of a text box.
    private string? WorkspaceCommand(string command, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Refuse(L($"{command} needs a name.", $"{command} يحتاج إلى اسم."));
        if (_preferences is not { } prefs)
            return Refuse(L("Preferences are not loaded yet.", "لم تُحمّل الإعدادات بعد."));
        var row = command == "workspace-save"
            ? (History.SelectedItem as CaptureHistoryRow)?.CanRestore == true
                ? History.SelectedItem as CaptureHistoryRow
                : _allRows.FirstOrDefault(candidate => candidate.CanRestore)
            : _allRows.FirstOrDefault(candidate =>
                prefs.Items.GetValueOrDefault(RowKey(candidate) ?? "")?.Workspace == name);
        if (row is null || !row.CanRestore || RowKey(row) is not { } key)
            return Refuse(command == "workspace-save"
                ? L("There is no readable snapshot to name.", "لا لقطة مقروءة لتسميتها.")
                : L($"No workspace is named \"{name}\".", $"لا توجد مساحة عمل باسم \"{name}\"."));
        try
        {
            using var lease = LocalCaptureStore.OpenProfile(_profile).CreateCheckpointWriteLease().TryAcquire()
                ?? throw new IOException();
            var items = new Dictionary<string, DesktopAnnotation>(prefs.Items);
            var current = items.GetValueOrDefault(key) ?? new DesktopAnnotation(false, "", "");
            items[key] = current with { Workspace = command == "workspace-save" ? name : "" };
            var next = prefs with { Items = items };
            DesktopPreferenceStore.ForCurrentUser().Write(next);
            _preferences = next;
            ApplyHistoryFilter();
            Status.Text = command == "workspace-save"
                ? L($"Saved workspace \"{name}\".", $"حُفظت مساحة العمل \"{name}\".")
                : L($"Removed workspace \"{name}\".", $"أُزيلت مساحة العمل \"{name}\".");
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Refuse(L($"The workspace could not be saved: {exception.Message}",
                $"تعذّر حفظ مساحة العمل: {exception.Message}"));
        }
    }
}
#endif
