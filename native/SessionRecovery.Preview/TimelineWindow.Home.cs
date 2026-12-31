using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace SessionRecovery.Preview;

public sealed partial class TimelineWindow
{
    private StudioHome? _home;
    private bool _insideHome;
    private bool _reviewFromHome;
    private bool _settingDestination;
    private bool _navigationReady;
    private bool _catalogFailed;
    private bool _studioSearchFocusPending;
    private int _homeFocusRoute;

    private void ConfigureWorkspace(bool openStudio)
    {
        if (DesktopTestBuild.Active)
        {
            BrandLabel.Text = Local("Session Recovery Studio", "Session Recovery");
            HomeHost.Visibility = Visibility.Collapsed;
            StudioHost.Visibility = Visibility.Collapsed;
            HomeDestination.Visibility = Visibility.Collapsed;
            StudioDestination.Visibility = Visibility.Collapsed;
            ConfigureCapture();
#if SESSION_RECOVERY_DESKTOP_TEST
            ConfigureDesktopNavigation();
#endif
            SelectDestination(CaptureDestination);
            return;
        }
        BrandLabel.Text = Local("Session Recovery", "استعادة الجلسة");
        HomeDestination.Content = Local("Overview", "نظرة عامة");
        StudioDestination.Content = Local("Snapshots", "اللقطات");
        string studioName = Local("Recovery Studio", "استوديو الاستعادة");
        AutomationProperties.SetName(StudioDestination, studioName);
        ToolTipService.SetToolTip(StudioDestination, studioName);
        // Give Aurora first paint its distinct appearance. Window-specific
        // theme changes are not persisted; system and light remain available.
        Surface.RequestedTheme = ElementTheme.Dark;
        AnnounceTheme();
        ConfigureFileCommand();
        ConfigureCapture();
        _navigationReady = true;
        if (openStudio) SelectDestination(StudioDestination);
        else ShowHome(focus: false);
    }

    private void AnnounceTheme()
    {
        string name = Surface.RequestedTheme switch
        {
            ElementTheme.Dark => Local("Appearance: Aurora dark", "المظهر: أورورا داكن"),
            ElementTheme.Light => Local("Appearance: Light", "المظهر: فاتح"),
            _ => Local("Appearance: Follow Windows", "المظهر: اتبع ويندوز")
        };
        AutomationProperties.SetName(ThemeButton, name);
        ToolTipService.SetToolTip(ThemeButton, name);
        // The label stays the same word; the theme it will switch to is in the name and tooltip.
        if (ThemeButtonLabel is not null) ThemeButtonLabel.Text = Local("Appearance", "المظهر");
    }

    private void CycleThemeClicked(object sender, RoutedEventArgs args)
    {
        Surface.RequestedTheme = Surface.RequestedTheme switch
        {
            ElementTheme.Dark => ElementTheme.Light,
            ElementTheme.Light => ElementTheme.Default,
            _ => ElementTheme.Dark
        };
        AnnounceTheme();
    }

    private void SelectDestination(NavigationViewItem item)
    {
        if (ReferenceEquals(Destinations.SelectedItem, item)) return;
        _settingDestination = true;
        try { Destinations.SelectedItem = item; }
        finally { _settingDestination = false; }
    }

    private async void DestinationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (DesktopTestBuild.Active || !_navigationReady || _settingDestination || HoldCaptureNavigation(args.SelectedItem as NavigationViewItem)) return;
        if (ReferenceEquals(args.SelectedItem, HomeDestination) && !_insideHome) ShowHome(focus: true);
        else if (ReferenceEquals(args.SelectedItem, StudioDestination) && (_insideHome || _insideCapture))
            await OpenStudioAsync(focusSearch: true);
        else if (ReferenceEquals(args.SelectedItem, CaptureDestination))
            await OpenCaptureAsync();
    }

    private void ResetReview()
    {
        _reviewRequest?.Cancel();
        _stage = ReviewStage.Timeline;
        _reviewFromHome = false;
        _reviewRow = null;
        ForgetOpenedSnapshot();
        if (ReviewItems.ItemsSource is not null) ReviewItems.ItemsSource = null;
        ReviewPane.Visibility = Visibility.Collapsed;
        TimelinePane.Visibility = Visibility.Visible;
    }

    private void ShowHome(bool focus, bool recent = false, bool file = false)
    {
        if (_lifetime.IsCancellationRequested) return;
        _openFileRequest?.Cancel();
        LeaveCapture();
        int focusRoute = ++_homeFocusRoute;
        ResetReview();
        _insideHome = true;
        _studioSearchFocusPending = false;
        _pending?.Cancel();
        SelectDestination(HomeDestination);
        StudioHost.Visibility = Visibility.Collapsed;
        if (_home is null)
        {
            var home = new StudioHome(_culture);
            home.StudioRequested += async () => await OpenStudioAsync(focusSearch: true);
            home.FileRequested += async () => await ChooseFileAsync(true);
            home.OwnLayoutRequested += async () => await ShowOwnedLayoutAsync();
            home.SetOwnedLayoutAvailable(!_benchmark && _docsImageDirectory is null);
            home.LatestRequested += async () => await OpenLatestFromHomeAsync();
            home.RetryRequested += async () => await LoadAsync();
            _home = home;
            HomeHost.Content = home;
        }
        _home.Present(_timeline, _catalogFailed);
        RefreshFileCommand();
        _home.SetFileMessage("");
        HomeHost.Visibility = Visibility.Visible;
        if (focus) DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, async () =>
        {
            if (!_lifetime.IsCancellationRequested && _insideHome && _homeFocusRoute == focusRoute && _home is { } current)
                await current.FocusEntryAsync(recent, file);
        });
    }

    private void ShowStudioHost()
    {
        LeaveCapture();
        _homeFocusRoute++;
        _insideHome = false;
        SelectDestination(StudioDestination);
        HomeHost.Visibility = Visibility.Collapsed;
        StudioHost.Visibility = Visibility.Visible;
    }

    private async Task OpenStudioAsync(bool focusSearch)
    {
        if (_lifetime.IsCancellationRequested) return;
        _openFileRequest?.Cancel();
        ResetReview();
        SetFileMessage(false, "");
        ShowStudioHost();
        if (_timeline is not null &&
            (!string.Equals(_boundSearch, Search.Text, StringComparison.Ordinal) || _boundFilter != Filter))
            await ApplyAsync(false);
        else RefreshPreviewAvailability();
        if (focusSearch)
        {
            _studioSearchFocusPending = true;
            ApplyStudioSearchFocus();
        }
        if (_docsImageDirectory is not null)
        {
            var token = _lifetime.Token;
            try
            {
                await ProbeRenderingAsync(TimelineCount, token);
                await CaptureStudioTimelineForDocsAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
    }

    private void ApplyStudioSearchFocus()
    {
        if (!_studioSearchFocusPending || _insideHome || _stage != ReviewStage.Timeline || !Search.IsEnabled) return;
        _studioSearchFocusPending = false;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_lifetime.IsCancellationRequested && !_insideHome && _stage == ReviewStage.Timeline && Search.IsEnabled)
                Search.Focus(FocusState.Programmatic);
        });
    }

    private async Task OpenLatestFromHomeAsync()
    {
        if (!_insideHome || _lifetime.IsCancellationRequested || _timeline?.MostRecentReadable is not { } row) return;
        // “Inspect latest” is an explicit jump to one known sample, not a
        // replacement of the user's retained Studio query or list selection.
        _studioSearchFocusPending = false;
        ShowStudioHost();
        _reviewFromHome = true;
        _reviewRow = row;
        IncludeBrowsers.IsChecked = true;
        IncludePositions.IsChecked = true;
        await ShowInspectionAsync(ReviewStage.Preview);
    }
}
