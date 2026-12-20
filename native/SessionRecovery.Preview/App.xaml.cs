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

#if SESSION_RECOVERY_DESKTOP_TEST
    private Microsoft.Windows.AppLifecycle.AppInstance? _instance;
    private async void RunProtection()
    {
        try { await ProtectionHost.RunAsync(); }
        catch(Exception ex) when(ex is not OutOfMemoryException) { }
        finally { Exit(); }
    }

    private async void RunConnector(string origin)
    {
        try { await Task.Run(()=>LiveTabs.RunAsync(origin)); }
        finally { Exit(); }
    }

    private bool ClaimStudio()
    {
        try
        {
            _instance=Microsoft.Windows.AppLifecycle.AppInstance.FindOrRegisterForKey("Bilalmesk.SessionRecovery.Studio53");
            if (!_instance.IsCurrent)
            {
                RedirectStudio(_instance);
                return false;
            }
            var queue=Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            _instance.Activated+=(_,_)=>queue.TryEnqueue(()=>
            {
                if (_window is not { } window) return;
                window.AppWindow.Show();
                if(window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter &&
                    presenter.State==Microsoft.UI.Windowing.OverlappedPresenterState.Minimized) presenter.Restore();
                window.Activate();
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The per-profile writer locks still protect data if activation is unavailable.
        }
        return true;
    }

    private async void RedirectStudio(Microsoft.Windows.AppLifecycle.AppInstance target)
    {
        try
        {
            var activation=Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs();
            await target.RedirectActivationToAsync(activation);
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { }
        finally { Exit(); }
    }
#endif

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
#if SESSION_RECOVERY_DESKTOP_TEST
        var invocation=Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (ProtectionHost.IsWorker)
        {
            if (invocation.Length==0) RunProtection(); else Exit();
            return;
        }
        if(LiveTabs.IsConnector(invocation))
        {
            RunConnector(invocation[0]);
            return;
        }
#endif
        bool signIn=false;
#if SESSION_RECOVERY_DESKTOP_TEST
        if(invocation is ["--sign-in"])
        {
            try { signIn=DesktopTray.AtSignIn(); }
            catch(Exception ex) when(ex is not OutOfMemoryException) { Exit(); return; }
        }
#endif
        // Do not reinterpret a stale task, a file, or a synthetic fixture as
        // an explicit request to open the separate desktop test.
        if (DesktopTestBuild.Active && !signIn && !DesktopTestEntry.AcceptsArguments(Environment.GetCommandLineArgs().Length - 1))
        {
            Exit();
            return;
        }
#if SESSION_RECOVERY_DESKTOP_TEST
        if (DesktopTestBuild.Active && !ClaimStudio()) return;
        if(RecoveryStartup.Begin(signIn)) { Exit(); return; }
#endif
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
