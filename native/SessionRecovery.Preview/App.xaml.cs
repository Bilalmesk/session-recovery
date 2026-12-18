using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        PreviewMetrics.Log.Started();
        SyntheticStartupDiagnostics.Mark("application XAML starting");
        UnhandledException += (_, failure) =>
        {
            if (failure.Exception is { } error) SyntheticStartupDiagnostics.Record(error);
            else SyntheticStartupDiagnostics.Mark("WinUI reported an unhandled failure without a managed exception");
        };
        InitializeComponent();
        SyntheticStartupDiagnostics.Mark("application XAML ready");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Do not reinterpret a stale task, a file, or a synthetic fixture as
        // an explicit request to open the separate desktop test.
        if (DesktopTestBuild.Active && !DesktopTestEntry.AcceptsArguments(Environment.GetCommandLineArgs().Length - 1))
        {
            Exit();
            return;
        }
        // The preview keeps its existing synthetic behaviors.
        SyntheticStartupDiagnostics.Mark("making timeline window");
        _window = new TimelineWindow();
        var iconPath = Path.Combine(AppContext.BaseDirectory, "SessionRecovery.ico");
        if (File.Exists(iconPath))
        {
            try { _window.AppWindow.SetIcon(iconPath); }
            catch (Exception ex) when (ex is COMException or ArgumentException or IOException)
            {
                // A missing or unreadable optional copy should not prevent startup.
                // The executable has the same icon embedded for the shell.
            }
        }
        SyntheticStartupDiagnostics.Mark("activating timeline window");
        _window.Activate();
        SyntheticStartupDiagnostics.Mark("timeline window activated");
    }
}
