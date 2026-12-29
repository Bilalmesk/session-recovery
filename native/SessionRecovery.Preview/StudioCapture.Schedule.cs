#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

public sealed partial class StudioCapture
{
    private CheckBox? _scheduleChoice;
    private ComboBox? _period;
    private StackPanel? _scheduleControls;
    private StackPanel? _scheduleStatus;
    private TextBlock? _scheduleText;
    private Button? _pause;
    private AutomaticCheckpointCoordinator? _host;
    private int _minutes;

    private void ConfigureSchedule(StackPanel actions)
    {
        _scheduleChoice = new CheckBox { Content = L("Repeat selected items while open", "تكرار العناصر المحددة أثناء فتح التطبيق") };
        AutomationProperties.SetAutomationId(_scheduleChoice, "ScheduleConsent");
        _period = new ComboBox {
            ItemsSource = new[] { L("3 minutes", "٣ دقائق"), L("1 minute", "دقيقة"), L("5 minutes", "٥ دقائق"), L("15 minutes", "١٥ دقيقة") },
            SelectedIndex = 0 };
        AutomationProperties.SetName(_period, L("Interval", "الفاصل الزمني"));
        AutomationProperties.SetAutomationId(_period, "SchedulePeriod");
        _scheduleControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
        _scheduleControls.Children.Add(_scheduleChoice);
        _scheduleControls.Children.Add(_period);
        _scheduleStatus = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
        _scheduleText = ReportText("");
        _scheduleText.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(_scheduleText, "ScheduleStatus");
        _pause = new Button { Content = L("Pause", "إيقاف مؤقت") };
        AutomationProperties.SetAutomationId(_pause, "SchedulePause");
        _pause.Click += (_, _) =>
        {
            if (_host is not { } host) return;
            bool resume = host.GetStatus().Mode == CheckpointMode.Paused;
            host.SetPause(resume ? default : new CapturePause(PauseState.Active, DateTimeOffset.UtcNow));
            ShowScheduleControls();
        };
        var stop = new Button { Content = L("Stop", "إيقاف") };
        AutomationProperties.SetAutomationId(stop, "ScheduleStop");
        stop.Click += (_, _) => StopSchedule();
        _scheduleStatus.Children.Add(_scheduleText);
        _scheduleStatus.Children.Add(_pause);
        _scheduleStatus.Children.Add(stop);
        actions.Children.Add(_scheduleControls);
        actions.Children.Add(_scheduleStatus);
    }

    private void ResetScheduleChoice()
    {
        if (_scheduleChoice is not null) _scheduleChoice.IsChecked = false;
    }

    private void ShowScheduleControls()
    {
        if (_scheduleControls is null || _scheduleStatus is null || _pause is null || _scheduleText is null) return;
        _scheduleControls.Visibility = _host is null && _visiblePage && _phase == Phase.Review
            ? Visibility.Visible : Visibility.Collapsed;
        _scheduleStatus.Visibility = _host is not null && _visiblePage && _phase == Phase.History
            ? Visibility.Visible : Visibility.Collapsed;
        if (_host is null) return;
        var status = _host.GetStatus();
        bool paused = status.Mode == CheckpointMode.Paused;
        _pause.Content = paused ? L("Resume", "استئناف") : L("Pause", "إيقاف مؤقت");
        _pause.IsEnabled = status.Mode != CheckpointMode.Reconcile;
        _scheduleText.Text = paused ? L("Periodic saves paused", "الحفظ الدوري متوقف مؤقتًا") :
            status.Mode == CheckpointMode.Reconcile ? L("Check history before restarting [A01]", "راجع السجل أولاً [A01]") :
            status.LastResult switch
            {
                CheckpointResult.Blocked => L("Last check blocked [A02]", "تعذر الفحص [A02]"),
                CheckpointResult.CapacityReached => L("History full [A03]", "السجل ممتلئ [A03]"),
                CheckpointResult.Unchanged => L("No selected items open", "لا توجد عناصر محددة مفتوحة"),
                CheckpointResult.Saved => L($"Saved · every {_minutes} min", $"تم الحفظ · كل {_minutes} د"),
                _ => L($"Selected items · every {_minutes} min", $"العناصر المحددة · كل {_minutes} د")
            };
    }

    private void StopSchedule()
    {
        _host?.Stop();
        _host = null;
        ResetScheduleChoice();
        ShowScheduleControls();
    }

    private void BeginScheduleIfRequested(LocalCaptureService service, LocalCaptureDraft draft, int[] selected)
    {
        if (_scheduleChoice?.IsChecked != true || _period is null || _host is not null || _windowToken.IsCancellationRequested) return;
        ResetScheduleChoice();
        _minutes = _period.SelectedIndex switch { 1 => 1, 2 => 5, 3 => 15, _ => 3 };
        _host = service.StartReviewedSchedule(draft, selected, _minutes);
        ShowScheduleControls();
        _ = FollowScheduleAsync(_host, _windowToken);
    }

    private async Task FollowScheduleAsync(AutomaticCheckpointCoordinator host, CancellationToken token)
    {
        // The document watch is the signal for the moments between ticks: a document that
        // becomes dirty, or the set of open documents changing. The periodic timer stays and
        // is not replaced, because a hook cannot see an app whose thread never pumps a
        // message, and a recovery tool whose only trigger is an event stream fails silently
        // when the stream stops. Neither covers the other's gaps alone.
        DocumentWatch? watch = null;
        try
        {
            if (OperatingSystem.IsWindows()) watch = DocumentWatch.Attach(host.Observe);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A desktop that refuses the hook still gets periodic saves.
        }
        try
        {
            await FollowTicksAsync(host, token);
        }
        finally { watch?.Dispose(); }
    }

    private async Task FollowTicksAsync(AutomaticCheckpointCoordinator host, CancellationToken token)
    {
        try
        {
            while (await host.WaitUntilDueAsync(token))
            {
                var status = await Task.Run(() => host.WakeAsync(token), token);
                if (_host != host || token.IsCancellationRequested) break;
                if (status.LastResult == CheckpointResult.Saved && MayReviewDesktopReport &&
                    _desktopSupportDialog is null && !_editing && _request is null)
                {
                    var selected=RowKey(History.SelectedItem as CaptureHistoryRow);
                    await RefreshHistoryAsync();
                    if(selected!=null && MayReviewDesktopReport &&
                        History.Items.OfType<CaptureHistoryRow>().FirstOrDefault(row=>RowKey(row)==selected) is { } prior)
                        History.SelectedItem=prior;
                }
                ShowScheduleControls();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_host == host && _visiblePage && !token.IsCancellationRequested)
            {
                StopSchedule();
                Status.Text = L("Periodic saves stopped [A04]", "توقف الحفظ الدوري [A04]");
            }
        }
        finally { host.Stop(); }
    }
}
#endif
