using Microsoft.UI.Xaml;

namespace SessionRecovery.Preview;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        PreviewMetrics.Log.Started();
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Deliberately ignore external paths and any legacy command-line switches.
        _window = new TimelineWindow();
        _window.Activate();
    }
}
