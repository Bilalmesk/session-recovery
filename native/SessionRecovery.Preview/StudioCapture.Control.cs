#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;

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
                if (!_visiblePage || _phase != Phase.History)
                {
                    return Refuse(L("Capture now could not run from the command line: the capture page is not open.",
                        "تعذّر تنفيذ الالتقاط من سطر الأوامر: صفحة الالتقاط غير مفتوحة."));
                }
                CaptureClicked(this, null!);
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
            default:
                _ = name;
                return Refuse(L($"The command line does not run \"{command}\" yet. Nothing changed.",
                    $"سطر الأوامر لا ينفّذ \"{command}\" بعد. لم يتغير شيء."));
        }
    }
}
#endif
