using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace SessionRecovery.Preview;

public sealed partial class TimelineWindow
{
    private StudioCapture? _capturePage;
    private bool _insideCapture;
    private bool CaptureAvailable => !_benchmark && _docsImageDirectory is null;

    private void ConfigureCapture()
    {
        CaptureDestination.Content = Local("Capture", "التقاط");
        string name = Local("Capture workspace", "التقاط مساحة العمل");
        AutomationProperties.SetName(CaptureDestination, name);
        ToolTipService.SetToolTip(CaptureDestination, name);
        CaptureDestination.Visibility = CaptureAvailable ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task OpenCaptureAsync()
    {
        if (!CaptureAvailable || _lifetime.IsCancellationRequested || _insideCapture ||
            _ownedLayoutBusy || _openFileRequest is not null) return;
        ResetReview();
        _homeFocusRoute++;
        _insideHome = false;
        _insideCapture = true;
        _studioSearchFocusPending = false;
        _pending?.Cancel();
        HomeHost.Visibility = Visibility.Collapsed;
        StudioHost.Visibility = Visibility.Collapsed;
        SelectDestination(CaptureDestination);
        if (_capturePage is null)
        {
            _capturePage = new StudioCapture(_culture, DesktopTestBuild.Profile);
            CaptureHost.Content = _capturePage;
#if SESSION_RECOVERY_DESKTOP_TEST
        _capturePage.SectionChanged+=key=>{
            if(Destinations.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i=>i.Tag as string==key) is { } tab)
                SelectDestination(tab);
        };
            _capturePage.ConnectProtection(this);
#endif
        }
        CaptureHost.Visibility = Visibility.Visible;
        await _capturePage.EnterAsync(_lifetime.Token);
    }

    private void LeaveCapture()
    {
        if (!_insideCapture) return;
        _insideCapture = false;
        _capturePage?.Leave();
        CaptureHost.Visibility = Visibility.Collapsed;
    }

    private bool HoldCaptureNavigation(NavigationViewItem? requested)
    {
        if (_insideCapture && _capturePage?.IsWriting == true)
        {
            SelectDestination(CaptureDestination);
            return true;
        }
        if (ReferenceEquals(requested, CaptureDestination) &&
            (!CaptureAvailable || _ownedLayoutBusy || _openFileRequest is not null))
        {
            SelectDestination(_insideHome ? HomeDestination : StudioDestination);
            return true;
        }
        return false;
    }
}
