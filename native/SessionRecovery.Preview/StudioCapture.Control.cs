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

    // Runs on the UI thread, where a click runs. Every refusal is a sentence in the status line:
    // the wire answers "accepted" as soon as the command is queued - that is the old contract and
    // it means accepted-for-dispatch, not done - so the only place a person can learn that the
    // command did not run is here, and silence there would be a lie a script believes.
    private bool ActOnControlCommand(string command, string name)
    {
        switch (command)
        {
            case "snapshot":
                if (!_visiblePage || _phase != Phase.History)
                {
                    Status.Text = L("Capture now could not run from the command line: the capture page is not open.",
                        "تعذّر تنفيذ الالتقاط من سطر الأوامر: صفحة الالتقاط غير مفتوحة.");
                    return false;
                }
                CaptureClicked(this, null!);
                return true;
            case "pause":
            case "resume":
                if (_preferences is not { } prefs || !prefs.Protection.Enabled)
                {
                    Status.Text = L("Automatic protection is off, so there is nothing to pause or resume.",
                        "الحماية التلقائية متوقفة، فلا شيء لإيقافه أو استئنافه.");
                    return false;
                }
                if ((command == "pause") == prefs.Protection.Paused(DateTimeOffset.UtcNow)) return true;
                TogglePause();
                return true;
            default:
                Status.Text = L($"The command line does not run \"{command}\" yet. Nothing changed.",
                    $"سطر الأوامر لا ينفّذ \"{command}\" بعد. لم يتغير شيء.");
                _ = name;
                return false;
        }
    }
}
#endif
