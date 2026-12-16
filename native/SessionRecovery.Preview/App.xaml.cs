using Microsoft.UI.Xaml;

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
        // Deliberately ignore external paths and any legacy command-line switches.
        SyntheticStartupDiagnostics.Mark("making timeline window");
        _window = new TimelineWindow();
        SyntheticStartupDiagnostics.Mark("activating timeline window");
        _window.Activate();
        SyntheticStartupDiagnostics.Mark("timeline window activated");
    }
}
