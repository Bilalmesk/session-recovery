using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SessionRecovery.Core;
using SessionRecovery.Presentation;
using RestoreProgress = SessionRecovery.Presentation.RestoreStage;

namespace SessionRecovery.Preview;

public sealed record LocalRestoreRow(int Index, string Label, string Path)
{
    public string? Problem {get;init;}
    public string Caption=>Problem==null?Label:Problem+"\n"+Label;
    public override string ToString() => Caption;
}

public sealed partial class StudioCaptureRestore : UserControl
{
    private CultureInfo _culture = CultureInfo.GetCultureInfo("en-US");
    private readonly LocalRestoreConsent _consent = new();
    private CancellationToken _lifetime;
    private CancellationTokenSource? _operation;
    private ApprovedRestorePlan? _plan;
    private Guid _snapshot;
    private CaptureDataProfile? _profile;
    private string? _fingerprint;
    private int? _revision;
    private int _viewCycle;
    private bool _entered;
    private bool _reading;
    private bool _stopRequested;
    private bool _mayOpen;
    private bool _omitted;
    private LocalRestoreRow[] _choiceRows=[];
    private StartupRecoveryCandidate? _startupEntry;

    internal RestoreProgress LastRestoreStage { get; private set; }

    internal event EventHandler? ReturnToHistory;

    public StudioCaptureRestore() => InitializeComponent();

    internal async Task<bool> EnterAsync(CultureInfo culture, CaptureDataProfile profile, Guid id, string digest, CancellationToken lifetime,
        StartupRecoveryCandidate? startup=null)
    {
        Leave();
        LastRestoreStage = RestoreProgress.Reading;
        _entered = true;
        _culture = culture;
        _lifetime = lifetime;
        _snapshot = id;
        _profile = profile;
        _fingerprint = digest;
        _reading = true;
        Present();
        FocusWhenVisible(weakStage: LocalRestoreStage.Choosing, RestoreBack);
        RestoreStatus.Text = L("Reading this protected capture…", "جارٍ قراءة هذه اللقطة المحمية…");
        AutomationProperties.SetName(RestoreChoices, L("Choose apps and folders to open", "اختر التطبيقات والمجلدات لفتحها"));
        AutomationProperties.SetName(RestoreExactItems, L("Reviewed apps and folders", "التطبيقات والمجلدات التي تمت مراجعتها"));
        using var work = StartOperation();
        try
        {
            var saved = await Task.Run(() => LocalCaptureStore.OpenProfile(profile).Read(id, digest), work.Token);
            if (!Current(work)) return false;
            _reading = false;
            if (saved is null || startup is not null && !startup.Matches(saved))
            {
                LastRestoreStage = RestoreProgress.ReadFailed;
                RestoreStatus.Text = saved is null
                    ? L("This capture no longer exists. Nothing was opened.", "لم تعد هذه اللقطة موجودة. لم يُفتح أي عنصر.")
                    : L("This capture changed. Nothing was opened.", "تغيّرت هذه اللقطة. لم يُفتح أي عنصر.");
                Present();
                return false;
            }
            var rows = saved.Targets.Select((item, index) => new LocalRestoreRow(index, (DesktopTestBuild.Active ? $"{index+1} · " : "") + (saved.Imported ? L("Imported · verify source · ","مستورد · تحقق من المصدر · ") : "") + Kind(item.Kind) + (DesktopTestBuild.Active && item.Kind==LocalCaptureTargetKind.Application ? " · "+System.IO.Path.GetFileName(item.Path) : "") + ContextLabel(item.Context), item.Path))
                .Where(item => ShowAsPath(item.Path)).ToArray();
            _omitted = rows.Length != saved.Targets.Count;
            LastRestoreStage = RestoreProgress.Choosing;
            Comparison.Text = string.Join(" · ", saved.EnvironmentInfo?.CompareHere() ?? []);
            IncludePattern.Text = ExcludePattern.Text = "";
            IncludePattern.PlaceholderText = L("Include · *.exe;Work*", "تضمين · *.exe;Work*");
            ExcludePattern.PlaceholderText = L("Except · *private*", "استثناء · *private*");
            AutomationProperties.SetName(IncludePattern, IncludePattern.PlaceholderText);
            AutomationProperties.SetName(ExcludePattern, ExcludePattern.PlaceholderText);
            ApplyPatterns.Content = L("Select matches","تحديد المطابقات");
            _choiceRows=rows;
            RestoreChoices.ItemsSource = rows;
            Present();
            RestoreStatus.Text = ChoosingStatus();
            if (rows.Length > 0) FocusWhenVisible(weakStage: LocalRestoreStage.Choosing, RestoreChoices);
            if (!Current(work)) return false;
            _startupEntry=startup;
            return true;
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { return false; }
        catch (Exception error) when (IsLocalError(error))
        {
            if (!Current(work)) return false;
            _reading = false;
            Present();
            LastRestoreStage = RestoreProgress.ReadFailed;
            RestoreStatus.Text = L("This capture could not be read. Nothing was opened.", "تعذّرت قراءة هذه اللقطة. لم يُفتح أي عنصر.");
            return false;
        }
        finally { Complete(work); }
    }

    // Minted only after the exact read reaches the choosing surface, never
    // from an error window or a closed/retired view.
    internal bool IsExactStartupEntry(StartupRecoveryCandidate candidate,CancellationToken token) =>
        ReferenceEquals(_startupEntry,candidate) && _entered && _lifetime==token && !token.IsCancellationRequested &&
        _snapshot==candidate.Id && string.Equals(_fingerprint,candidate.Digest,StringComparison.Ordinal);

    internal void Leave()
    {
        _entered = false;
        _startupEntry=null;
        _viewCycle++;
        _consent.Clear();
        var operation = _operation;
        _operation = null;
        operation?.Cancel();
        _snapshot = Guid.Empty;
        _profile = null;
        _fingerprint = null;
        _revision = null;
        _plan = null;
        _reading = false;
        _stopRequested = false;
        _mayOpen = false;
        _omitted = false;
        RestoreConsentCheck.IsChecked = false;
        Comparison.Text = "";
        _choiceRows=[];
        RestoreChoices.ItemsSource = null;
        RestoreExactItems.ItemsSource = null;
        RestoreStatus.Text = "";
    }

    internal bool HandleEscape()
    {
        if (!_entered) return false;
        Back();
        return true;
    }

    private async void RestoreNextClicked(object sender, RoutedEventArgs args)
    {
        if (!_entered || _reading || _lifetime.IsCancellationRequested) return;
        if (_consent.Stage == LocalRestoreStage.Choosing) await ReviewAsync();
    }

    private async void RestoreOpenClicked(object sender, RoutedEventArgs args)
    {
        if (_entered && !_lifetime.IsCancellationRequested && RestoreConsentCheck.IsChecked == true)
            await OpenAsync();
    }

    private void ConsentChanged(object sender, RoutedEventArgs args)
    {
        if (!_entered) return;
        RestoreOpen.IsEnabled = _consent.Stage == LocalRestoreStage.Confirming && _mayOpen &&
            RestoreConsentCheck.IsChecked == true;
    }

    private async Task ReviewAsync()
    {
        if (_fingerprint is not { } digest || _profile is not { } profile) return;
        int[] selected = RestoreChoices.SelectedItems.OfType<LocalRestoreRow>().Select(item => item.Index).Order().ToArray();
        if (_consent.RequestReview(selected) is not { } revision) return;
        Guid id = _snapshot;
        _revision = revision;
        _plan = null;
        _mayOpen = false;
        Present();
        FocusWhenVisible(weakStage: LocalRestoreStage.Reviewing, RestoreBack);
        RestoreStatus.Text = L("Verifying the selected files and folders…", "جارٍ التحقق من التطبيقات والمجلدات المحددة…");
        using var work = StartOperation();
        try
        {
            var reviewed = await Task.Run(() =>
            {
                var result = ApprovedRestore.OpenProfile(profile).Review(id, digest, selected, work.Token);
                if(DesktopTestBuild.Active && result.Plan is { } prepared)
                    result=result with {Plan=prepared.ForFreshReview(work.Token)};
                return (Review: result, Prior: result.Plan?.ReadPriorOutcomes());
            }, work.Token);
            if (!Current(work)) return;
            if (reviewed.Review.Plan is not { } plan || reviewed.Prior is not { } prior ||
                !_consent.Present(revision, plan.ReviewId, plan.Targets.Select(item => item.Index)))
            {
                LastRestoreStage = RestoreProgress.ReviewBlocked;
                if(DesktopTestBuild.Active && reviewed.Review.Issues.Count!=0)
                    ExplainBlockedItems(selected,reviewed.Review.Issues);
                else ReturnToChoices(ReviewFailure(reviewed.Review.Status));
                return;
            }
            RestoreConsentCheck.IsChecked = false;
            _plan = plan;
            _mayOpen = LocalRestoreConsent.MayOpen(plan.Targets, prior);
            LastRestoreStage = _mayOpen ? RestoreProgress.Reviewed : RestoreProgress.ReviewBlocked;
            ShowExactItems(plan, prior);
            Present();
            RestoreStatus.Text = _mayOpen
                ? L("Review every item below. Open only trusted files, projects and pages. Listed window positions may be restored.",
                    "راجع كل العناصر. افتح الملفات والمشاريع والصفحات الموثوقة فقط. قد تتم استعادة مواضع النوافذ.")
                : L("An item was already requested or its previous outcome is unclear. Check it yourself or change the selection.",
                    "طُلب فتح عنصر من قبل أو أن نتيجته السابقة غير واضحة. تحقّق منه بنفسك أو غيّر الاختيار.");
            if(_mayOpen && plan.HasPreviousRequests)
                RestoreStatus.Text=L("Previously restored items are marked below. Confirm only if you want to restore them again. Another window may open.","راجع العناصر السابقة قبل استعادتها مجدداً.");
            // A second Enter after clicking Review acts on Back, never Open.
            FocusWhenVisible(weakStage: LocalRestoreStage.Confirming, RestoreBack);
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception error) when (IsLocalError(error))
        {
            if (!Current(work)) return;
            LastRestoreStage = RestoreProgress.ReviewBlocked;
            ReturnToChoices(ReviewFailure(RestoreReviewStatus.TargetUnavailable));
        }
        finally { Complete(work); }
    }

    private async Task OpenAsync()
    {
        if (!_mayOpen || _plan is not { } plan || _revision is not { } revision ||
            !_consent.BeginOpen(revision, plan.ReviewId, RestoreConsentCheck.IsChecked == true)) return;
        _mayOpen = false;
        _stopRequested = false;
        var ticket = plan.Approve(plan.ReviewId);
        Present();
        LastRestoreStage = RestoreProgress.Requesting;
        RestoreStatus.Text = L("Asking Windows to open the reviewed items…", "جارٍ طلب فتح العناصر التي تمت مراجعتها من ويندوز…");
        FocusWhenVisible(weakStage: LocalRestoreStage.Opening, RestoreBack);
        using var work = StartOperation();
        try
        {
            // Don't cancel task scheduling itself: even a pre-dispatch cancel
            // returns a truthful result and lets us reconcile the receipt.
            bool observe = _profile == CaptureDataProfile.DesktopTest;
            var completed = await Task.Run(async () =>
            {
                var evidence = observe
                    ? await LocalCaptureStore.ExecuteDesktopRestoreAsync(plan, ticket, work.Token).ConfigureAwait(false)
                    : new WindowObservation(plan.Execute(ticket, work.Token), 0, null);
                if (evidence is null)
                    return (Result: new ApprovedRestoreResult(ApprovedRestoreStatus.NotApproved, 0),
                        Prior: plan.ReadPriorOutcomes(), Applications: 0, Observed: (int?)null);
                return (evidence.Result, Prior: plan.ReadPriorOutcomes(), evidence.Applications, evidence.Observed);
            });
            if (!Current(work, acceptCancelled: true) || !_consent.Finish(revision)) return;
            ShowExactItems(plan, completed.Prior, showUnrequested: true);
            Present();
            LastRestoreStage = completed.Result.Status switch
            {
                ApprovedRestoreStatus.RequestsRecorded => RestoreProgress.Recorded,
                ApprovedRestoreStatus.Cancelled => RestoreProgress.Cancelled,
                ApprovedRestoreStatus.UnknownOutcome => RestoreProgress.Unknown,
                ApprovedRestoreStatus.PriorRequest => RestoreProgress.PreviouslyRequested,
                ApprovedRestoreStatus.CaptureChanged or ApprovedRestoreStatus.TargetChanged => RestoreProgress.Changed,
                _ => RestoreProgress.Failed
            };
            RestoreStatus.Text = completed.Result.Status == ApprovedRestoreStatus.NotApproved
                ? L("Could not verify the undo checkpoint. Nothing was opened [U02].", "تعذر التحقق من نقطة التراجع. لم يفتح شيء [U02].")
                : OpenResult(completed.Result);
            if (completed.Result.AlreadyOpen > 0)
                RestoreStatus.Text += L($" Already open: {completed.Result.AlreadyOpen}.", $" مفتوح بالفعل: {completed.Result.AlreadyOpen}.");
            if (completed.Observed is int count)
            {
                int total = completed.Applications;
                LastRestoreStage = count == total ? RestoreProgress.AllAppWindows :
                    count == 0 ? RestoreProgress.NoAppWindows : RestoreProgress.SomeAppWindows;
                RestoreStatus.Text = L(
                    $"Windows acknowledged {completed.Result.AcknowledgedRequests} requests. App windows observed: {count}/{total}. Files and folders unverified.",
                    $"أكّد ويندوز استلام {completed.Result.AcknowledgedRequests} من الطلبات. نوافذ التطبيقات المرصودة: {count}/{total}. لم يتم التحقق من الملفات والمجلدات.");
            }
            if (completed.Result.LayoutStatus>0)
                RestoreStatus.Text+=completed.Result.LayoutStatus==1 ? L(" Layout verified [L01]"," تم التحقق من التخطيط [L01]") :
                    completed.Result.LayoutStatus==10 ? L(" Layout fitted to display [L10]"," تم ضبط التخطيط [L10]") :
                    L(FormattableString.Invariant($" Layout unverified [L{completed.Result.LayoutStatus:D2}]"),
                        FormattableString.Invariant($" لم يتم التحقق من التخطيط [L{completed.Result.LayoutStatus:D2}]"));
            RestoreStatus.Text+=completed.Result.DesktopStatus switch
            {
                DesktopPlacementStatus.Verified => L(" Virtual desktop verified."," تم التحقق من سطح المكتب الافتراضي."),
                DesktopPlacementStatus.Unavailable => L(" Virtual desktop unavailable."," سطح المكتب الافتراضي غير متاح."),
                DesktopPlacementStatus.Unverified => L(" Virtual desktop unverified."," لم يتم التحقق من سطح المكتب الافتراضي."),
                _ => ""
            };
            FocusWhenVisible(weakStage: LocalRestoreStage.Finished, RestoreBack);
        }
        catch (Exception error) when (IsLocalError(error) || error is OperationCanceledException)
        {
            if (!Current(work, acceptCancelled: true) || !_consent.Finish(revision)) return;
            Present();
            LastRestoreStage = RestoreProgress.Unknown;
            RestoreStatus.Text = L("The result could not be verified. Check Windows before trying again.",
                "تعذّر التحقّق من النتيجة. تحقّق من ويندوز قبل المحاولة مجددًا.");
            FocusWhenVisible(weakStage: LocalRestoreStage.Finished, RestoreBack);
        }
        finally { Complete(work); }
    }

    private void RestoreBackClicked(object sender, RoutedEventArgs args) => Back();

    private void Back()
    {
        if (!_entered) return;
        switch (_consent.Stage)
        {
            case LocalRestoreStage.Opening:
                if (_stopRequested) return;
                _stopRequested = true;
                _operation?.Cancel();
                Present();
                RestoreStatus.Text = L("Stopping remaining requests. An item already sent to Windows may still open.",
                    "جارٍ إيقاف الطلبات المتبقية. قد يُفتح عنصر أُرسل إلى ويندوز بالفعل.");
                break;
            case LocalRestoreStage.Reviewing:
            case LocalRestoreStage.Confirming:
                ReturnToChoices(L("Review cancelled. Nothing was opened.", "أُلغيت المراجعة. لم يُفتح أي عنصر."));
                break;
            default:
                Leave();
                ReturnToHistory?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private void ReturnToChoices(string status)
    {
        var operation = _operation;
        _operation = null;
        _consent.Clear();
        operation?.Cancel();
        _revision = null;
        _plan = null;
        _mayOpen = false;
        RestoreConsentCheck.IsChecked = false;
        RestoreExactItems.ItemsSource = null;
        Present();
        RestoreStatus.Text = status;
        FocusWhenVisible(weakStage: LocalRestoreStage.Choosing, RestoreChoices);
    }

    private void RestoreSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_entered || _reading || _consent.Stage != LocalRestoreStage.Choosing) return;
        Present();
        RestoreStatus.Text = ChoosingStatus();
    }

    private static string ContextLabel(AppContextData? details) => details?.Review is { Length: > 0 } text ? "\n" + text : "";

    private void ShowExactItems(ApprovedRestorePlan plan, IReadOnlyDictionary<int, PriorRestoreOutcome> prior,
        bool showUnrequested = false) =>
        RestoreExactItems.ItemsSource = plan.LaunchSequence.Select(item => new LocalRestoreRow(item.Index,
            (DesktopTestBuild.Active ? $"{item.Index+1} · " : "") + Kind(item.Kind == ApprovedRestoreKind.Application ? LocalCaptureTargetKind.Application : LocalCaptureTargetKind.Folder) +
            (plan.Repeated(item.Index)?" · "+L("Restore again","استعادة مجدداً"):"") +
            ((prior.TryGetValue(item.Index, out var evidence) ? evidence : PriorRestoreOutcome.Unknown) switch
            {
                PriorRestoreOutcome.RequestAcknowledged => " · " + L("Request acknowledged", "تم تأكيد استلام الطلب"),
                PriorRestoreOutcome.Unknown => " · " + L("Outcome unclear", "النتيجة غير واضحة"),
                _ when showUnrequested => " · " + L("Not requested", "لم يُطلب الفتح"),
                _ => ""
            }) + (plan.DelaySeconds(item)>0 ? $" · Wait {plan.DelaySeconds(item)} s" : "") + ContextLabel(item.Context), item.Path)).ToArray();

    private void ApplyPatternsClicked(object sender, RoutedEventArgs args)
    {
        if (!_entered || _reading || _consent.Stage != LocalRestoreStage.Choosing || !DesktopTestBuild.Active) return;
        var found = RestoreChoices.Items.OfType<LocalRestoreRow>().Where(row =>
            RestoreSelection.Matches(row.Path, IncludePattern.Text, ExcludePattern.Text)).ToArray();
        RestoreChoices.SelectedItems.Clear();
        foreach (var item in found) RestoreChoices.SelectedItems.Add(item);
        RestoreStatus.Text = ChoosingStatus();
    }

    private void Present()
    {
        var stage = _consent.Stage;
        RestoreHeading.Text = stage switch
        {
            LocalRestoreStage.Choosing => L("Restore a session · 1 of 2 · Choose items", "استعادة الجلسة · اختر العناصر"),
            LocalRestoreStage.Reviewing => L("Checking your selection", "التحقق من اختيارك"),
            LocalRestoreStage.Confirming => L("Restore a session · 2 of 2 · Confirm items", "استعادة الجلسة · أكّد العناصر"),
            LocalRestoreStage.Opening => L("Requesting Windows to open items", "طلب فتح العناصر من ويندوز"),
            _ => L("Restore request results", "نتائج طلب الاستعادة")
        };
        PatternBar.Visibility = DesktopTestBuild.Active && !_reading && stage == LocalRestoreStage.Choosing
            ? Visibility.Visible : Visibility.Collapsed;
        Comparison.Visibility = PatternBar.Visibility == Visibility.Visible && Comparison.Text.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
        RestoreChoices.Visibility = stage is LocalRestoreStage.Choosing or LocalRestoreStage.Reviewing
            ? Visibility.Visible : Visibility.Collapsed;
        RestoreChoices.IsEnabled = stage == LocalRestoreStage.Choosing && !_reading;
        RestoreExactItems.Visibility = RestoreChoices.Visibility == Visibility.Collapsed ? Visibility.Visible : Visibility.Collapsed;
        RestoreWorking.Visibility = _reading || stage is LocalRestoreStage.Reviewing or LocalRestoreStage.Opening
            ? Visibility.Visible : Visibility.Collapsed;
        RestoreNext.Visibility = stage == LocalRestoreStage.Choosing ? Visibility.Visible : Visibility.Collapsed;
        RestoreNext.IsEnabled = stage == LocalRestoreStage.Choosing && !_reading &&
            RestoreChoices.SelectedItems.Count is > 0 and <= LocalRestoreConsent.MaxItems;
        SetButton(RestoreNext, L("Review selected items to restore", "مراجعة العناصر لاستعادتها"));
        RestoreConsentCheck.Visibility = stage == LocalRestoreStage.Confirming && _mayOpen
            ? Visibility.Visible : Visibility.Collapsed;
        string attest = _plan?.HasPreviousRequests==true?L("I checked the locations and want to restore the marked items again","أؤكد استعادة العناصر المحددة مجدداً"):L("I checked these exact locations", "راجعت هذه المواقع بالضبط");
        RestoreConsentCheck.Content = new TextBlock { Text = attest, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(RestoreConsentCheck, attest);
        RestoreOpen.Visibility = stage == LocalRestoreStage.Confirming ? Visibility.Visible : Visibility.Collapsed;
        RestoreOpen.IsEnabled = stage == LocalRestoreStage.Confirming && _mayOpen && RestoreConsentCheck.IsChecked == true;
        SetButton(RestoreOpen, L("Restore selected items", "استعادة العناصر المحددة"));
        RestoreBack.IsEnabled = stage != LocalRestoreStage.Opening || !_stopRequested;
        SetButton(RestoreBack, stage switch
        {
            LocalRestoreStage.Opening => L("Stop remaining requests", "إيقاف الطلبات المتبقية"),
            LocalRestoreStage.Confirming or LocalRestoreStage.Reviewing => L("Back to selection", "العودة إلى الاختيار"),
            LocalRestoreStage.Finished => L("Done", "تم"),
            _ => L("Back to capture history", "العودة إلى سجل اللقطات")
        });
    }

    private string ChoosingStatus()
    {
        int selected = RestoreChoices.SelectedItems.Count;
        var text = selected switch
        {
            0 => L("Nothing is selected. Choose only the apps and folders you want to open.",
                "لم يُحدد أي عنصر. اختر فقط التطبيقات والمجلدات التي تريد فتحها."),
            > LocalRestoreConsent.MaxItems => L("Choose up to 32 items at a time.", "اختر ما يصل إلى 32 عنصرًا في المرة الواحدة."),
            _ => L($"Selected: {selected.ToString(_culture)}. Review before opening.",
                $"العناصر المحددة: {selected.ToString(_culture)}. راجعها قبل الفتح.")
        };
        return _omitted ? text + " " + L("Some locations cannot be reviewed safely.",
            "لا يمكن مراجعة بعض المواقع بأمان.") : text;
    }

    private string ReviewFailure(RestoreReviewStatus status) => status switch
    {
        RestoreReviewStatus.CaptureUnavailable => L("This capture is missing or changed. Nothing was opened.",
            "هذه اللقطة مفقودة أو تغيّرت. لم يُفتح أي عنصر."),
        RestoreReviewStatus.Unsupported => L("This Windows session does not support opening capture items.",
            "لا تدعم جلسة ويندوز هذه فتح عناصر اللقطة."),
        _ => L("Some selected items could not be verified. They may have moved or may not support restore. Nothing was opened.",
            "تعذّر التحقق من بعض العناصر المحددة. ربما نُقلت أو لا تدعم الاستعادة. لم يُفتح أي عنصر.")
    };

    private string OpenResult(ApprovedRestoreResult result)
    {
        string count = result.AcknowledgedRequests.ToString(_culture);
        string known = L($"Windows acknowledged {count} requests.", $"أكّد ويندوز استلام {count} من الطلبات.");
        return result.Status switch
        {
            ApprovedRestoreStatus.RequestsRecorded => known + " " +
                L("This does not verify that apps or documents were restored.", "لا يؤكّد ذلك استعادة التطبيقات أو المستندات."),
            ApprovedRestoreStatus.Cancelled => known + " " +
                L("Remaining requests were stopped.", "أُوقفت الطلبات المتبقية."),
            ApprovedRestoreStatus.UnknownOutcome => known + " " +
                L("Another request may have reached Windows. Check it yourself; it will not be retried.",
                    "ربما وصل طلب آخر إلى ويندوز. تحقّق منه بنفسك؛ لن يُعاد إرساله."),
            ApprovedRestoreStatus.PriorRequest => L("An item was already requested or its previous outcome is unclear. No new request was sent.",
                "طُلب فتح عنصر من قبل أو أن نتيجته السابقة غير واضحة. لم يُرسل طلب جديد."),
            ApprovedRestoreStatus.CaptureChanged or ApprovedRestoreStatus.TargetChanged => known + " " +
                L("Stopped because the capture or a target changed.", "توقفت العملية لأن اللقطة أو أحد الأهداف تغيّر."),
            _ => known + " " + L("Could not finish safely. Check the results before trying anything again.",
                "تعذّر الإكمال بأمان. تحقّق من النتائج قبل المحاولة مجددًا.")
        };
    }

    private CancellationTokenSource StartOperation()
    {
        _operation?.Cancel();
        return _operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
    }
    private bool Current(CancellationTokenSource operation, bool acceptCancelled = false) =>
        _entered && !_lifetime.IsCancellationRequested && ReferenceEquals(_operation, operation)
        && (acceptCancelled || !operation.IsCancellationRequested);
    private void Complete(CancellationTokenSource operation)
    { if (ReferenceEquals(_operation, operation)) _operation = null; }

    private void FocusWhenVisible(LocalRestoreStage weakStage, Control target)
    {
        int? revision = _revision;
        int cycle = _viewCycle;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_entered && _viewCycle == cycle && !_lifetime.IsCancellationRequested &&
                _consent.Stage == weakStage && _revision == revision &&
                target.IsEnabled && target.Visibility == Visibility.Visible)
                target.Focus(FocusState.Programmatic);
        });
    }

    private static bool ShowAsPath(string path) =>
        !path.EnumerateRunes().Any(r => Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);
    private static bool IsLocalError(Exception e) => e is InvalidDataException or TimeoutException or IOException or UnauthorizedAccessException or ArgumentException
        or InvalidOperationException or CryptographicException or PlatformNotSupportedException;
    private string L(string english, string arabic) => NativeLanguage.Label(_culture,english,arabic);
    private string Kind(LocalCaptureTargetKind kind) =>
        kind == LocalCaptureTargetKind.Application ? L("App", "تطبيق") : L("Folder", "مجلد");
    private static void SetButton(Button button, string text)
    {
        button.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        AutomationProperties.SetName(button, text);
    }
}
