#if SESSION_RECOVERY_DESKTOP_TEST
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SessionRecovery.Core;
using SessionRecovery.Presentation;

namespace SessionRecovery.Preview;

public sealed partial class StudioCapture
{
    private string StartupReviewUnavailable() => L("Could not open the exact previous workspace. Choose a capture manually. [D04]",
        "تعذر فتح مساحة العمل السابقة المحددة. اختر لقطة يدوياً. [D04]");

    private async Task OfferRecoveryAsync(CancellationToken token)
    {
        try
        {
            if(!MayReviewDesktopReport || _editing || _desktopSupportDialog!=null) return;
            var (plan,prepared)=RecoveryStartup.TakeOffer();
            if(RecoveryStartup.MarkerTrackingUnavailable)
            {
                Status.Text=L("Interruption tracking could not be verified. Choose a capture manually. [D04]",
                    "تعذر التحقق من تتبع انقطاع الجلسة. اختر لقطة يدوياً. [D04]");
                return;
            }
            if(RecoveryStartup.SignInTimeUnavailable)
            {
                Status.Text=L("Could not verify sign-in time. Choose a capture manually. [D04]",
                    "تعذر التحقق من وقت تسجيل الدخول. اختر لقطة يدوياً. [D04]");
                return;
            }
            if(plan is null)
            {
                Status.Text=L("No verified previous workspace is available. Choose a capture manually. [D04]",
                    "لا تتوفر مساحة عمل سابقة تم التحقق منها. اختر لقطة يدوياً. [D04]");
                return;
            }
            var store=LocalCaptureStore.OpenProfile(_profile);
            // A sign-in-only offer selects once on the existing background
            // scan. An interruption offer already has the exact preflight ID.
            var candidate=await Task.Run(()=>prepared ?? plan.Select(store.List(token)),token);
            bool available=candidate!=null && await Task.Run(()=>candidate.IsAvailable(store,token),token);
            if(!MayReviewDesktopReport || _editing || _desktopSupportDialog!=null ||
                token.IsCancellationRequested || XamlRoot is not { } root) return;
            var displayNow=DateTimeOffset.UtcNow;
            if(candidate is null || !available || _preferences?.Protection is not { } policy ||
                candidate.CapturedAt>displayNow || displayNow-candidate.CapturedAt>TimeSpan.FromHours(policy.MaxAgeHours))
            {
                Status.Text=L("No verified previous workspace is available. Choose a capture manually. [D04]",
                    "لا تتوفر مساحة عمل سابقة تم التحقق منها. اختر لقطة يدوياً. [D04]");
                return;
            }
            var when=candidate.CapturedAt;
            _editing=true;
            try
            {
                var dialog = new ContentDialog {XamlRoot=root,Title=RecoveryStartup.Boundary!=null?L("Recover an interrupted session","استعادة جلسة منقطعة"):L("Resume your workspace","استئناف مساحة العمل"),
                    Content=ReportText(L($"Review the workspace saved at {when.ToLocalTime():g}? Nothing opens during review.",
                        $"هل تريد مراجعة مساحة العمل المحفوظة في {when.ToLocalTime():g}؟")),
                    PrimaryButtonText=L("Review","مراجعة"),CloseButtonText=L("Skip","تخطي"),DefaultButton=ContentDialogButton.Close};
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(dialog,"RecoveryOffer");
                bool skipped=false;
                dialog.CloseButtonClick+=(_,_)=>skipped=true;
                var decision=await dialog.ShowAsync();
                bool review=decision==ContentDialogResult.Primary,skip=skipped && decision==ContentDialogResult.None;
                if(!StartupRecoveryMarkers.ExplicitDecision(MayReviewDesktopReport && ReferenceEquals(root,XamlRoot) && token==_windowToken,
                    token.IsCancellationRequested,review,skip)) return;
                bool CurrentOfferPage()=>MayReviewDesktopReport && ReferenceEquals(root,XamlRoot) && token==_windowToken;
                ReviewWindowEntry? entry=null;
                if(review)
                {
                    // The actual review reads the exact record again after
                    // the prompt, and publishes choosing before returning.
                    Present(Phase.Restoring);
                    entry=await ShowReviewWindowAsync(candidate.Id,candidate.Digest,token,candidate);
                }
                bool current=review ? entry!=null && CurrentReviewWindow(entry,token) && ReferenceEquals(root,XamlRoot) &&
                    entry.View.IsExactStartupEntry(candidate,token) : CurrentOfferPage();
                if(!StartupRecoveryMarkers.CanAcknowledgeDecision(current,token.IsCancellationRequested,review,skip,entry!=null))
                {
                    if(entry!=null)
                    {
                        entry.StartupFailure=StartupReviewUnavailable();
                        CloseOwnedReview(entry);
                    }
                    if(review && CurrentOfferPage()) Status.Text=StartupReviewUnavailable();
                    return;
                }
                if(!RecoveryStartup.Acknowledge())
                {
                    string warning=L("Could not confirm recovery review. Choose a capture manually. [D04]",
                        "تعذر تأكيد مراجعة الاستعادة. اختر لقطة يدوياً. [D04]");
                    if(entry!=null)
                    {
                        entry.StartupFailure=warning;
                        CloseOwnedReview(entry);
                    }
                    if(CurrentOfferPage()) Status.Text=warning;
                    return;
                }
                if(entry!=null) entry.StartupAcknowledged=true;
            }
            finally { _editing=false; }
        }
        catch(Exception ex) when (ex is not OutOfMemoryException)
        { if(MayReviewDesktopReport) Status.Text=L("Restart review unavailable [D04]","مراجعة إعادة التشغيل غير متوفرة [D04]"); }
    }

    private async Task HibernateAsync(bool requested)
    {
        if (_protecting || !MayReviewDesktopReport || _editing || _desktopSupportDialog != null ||
            XamlRoot is not { } root) return;
        if (_preferences?.Protection.HibernateGuard != true)
        {
            if (requested) Status.Text = L("Enable hibernate checkpoints in Protection first.", "فعّل نقاط الإسبات في الحماية أولًا.");
            return;
        }
        _protecting = true;
        try
        {
            if (requested)
            {
                var dialog = new ContentDialog { XamlRoot=root,Title=L("Hibernate this computer?","إسبات هذا الكمبيوتر؟"),
                    Content=ReportText(L("Save your work first. Studio will save the eligible workspace, verify it, then request hibernation. An empty or failed capture cancels the request.",
                        "احفظ عملك أولاً. سيطلب التطبيق الإسبات فقط بعد حفظ لقطة والتحقق منها.")),
                    PrimaryButtonText=L("Save and hibernate","حفظ وإسبات"),CloseButtonText=L("Cancel","إلغاء"),
                    DefaultButton=ContentDialogButton.Close };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary || !MayReviewDesktopReport) return;
            }
            var result = await Task.Run(()=>LocalCaptureStore.ProtectWorkspaceAsync(false,_windowToken,true));
            if (result != CheckpointResult.Saved) throw new IOException();
            if (!MayReviewDesktopReport) return;
            await RefreshHistoryAsync(L("Hibernate checkpoint verified.","تم التحقق من نقطة الإسبات."));
            if (!requested || !MayReviewDesktopReport) return;
            using var command = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"shutdown.exe"))
                { UseShellExecute=false, CreateNoWindow=true, Arguments="/h" }) ?? throw new IOException();
            await command.WaitForExitAsync(_windowToken);
            if (command.ExitCode != 0) throw new IOException();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { if (MayReviewDesktopReport) Status.Text = L("Hibernate checkpoint or sleep request unavailable [H01]", "فشل الحفظ أو الإسبات [H01]"); }
        finally { _protecting=false; }
    }

    private async void InsightsClicked(object sender,RoutedEventArgs args)
    {
        if (_editing || !MayReviewDesktopReport || XamlRoot is not { } root) return;
        _editing=true;
        try
        {
            var store = LocalCaptureStore.OpenProfile(_profile);
            var report = await Task.Run(()=>store.Overview(_windowToken),_windowToken);
            if (!MayReviewDesktopReport) return;
            var panel = new StackPanel {Spacing=9};
            void Line(string text) => panel.Children.Add(ReportText(text));
            if(report.AssessedScore is int score)
            {
                var grade = score switch { >=90=>"Excellent", >=75=>"Good", >=55=>"Fair", >=30=>"Poor", _=>"Critical" };
                Line(L($"Recovery score · {score}/100 · {grade}", $"درجة الاستعادة · {score}/100"));
            }
            else Line(L("Recovery score unavailable · free space could not be measured.",
                "درجة الاستعادة غير متاحة · تعذر قياس المساحة الحرة."));
            var enabled=DesktopTray.AtSignIn();
            var plan=_preferences?.Protection;
            Line(!enabled?"Start at sign-in is off. Open Studio manually after restarting.":
                plan is {Enabled:true,ProtectAfterExit:true}?"Sign-in is registered for background protection. Windows startup settings may override this.":
                "Studio is registered to open at sign-in.");
            Line(plan?.ReviewEverySignIn==true?"Recovery review at every sign-in.":
                plan?.CrashPrompt==true?"Recovery review after interruption.":"Recovery prompts are off.");
            foreach (var issue in report.Findings) Line("• "+issue);
            Line($"{_allRows.Length} records · {report.UniqueApps} apps · {report.Sites} sites · {report.Notes} notes");
            Line(CaptureStorageText.Format(report.Bytes,report.FreeBytes,_culture).Detail);
            Line($"Storage · {report.Unreadable} unreadable · {report.Partials} partial files");
            bool quarantine=false;
            var cleanup=new Button { Content=L("Review quarantine…","مراجعة العزل…") };
            if (report.Unreadable+report.Partials>0) panel.Children.Add(cleanup);
            var newest = _allRows.FirstOrDefault(row=>row.CanRestore);
            if (newest?.Digest is { } digest)
            {
                var check = await Task.Run(()=>DesktopDrill.Evaluate(store,newest.Id,digest,null,null,_windowToken),_windowToken);
                Line(L($"Newest readable capture · local checks passed {check.Available}/{check.Checked} · restore review still required",
                    $"أحدث لقطة مقروءة · اجتاز التحقق المحلي {check.Available} من {check.Checked} · لا تزال مراجعة الاستعادة مطلوبة"));
                Line(L($"Blocked by restore path rules: {check.PolicyBlocked} · not verified locally: {check.Unverified} · capture exclusions: {check.ExcludedNow} · no launches",
                    $"محظور وفق قواعد مسارات الاستعادة: {check.PolicyBlocked} · لم يتم التحقق منه محليًا: {check.Unverified} · استثناءات الالتقاط: {check.ExcludedNow} · لم يُفتح أي عنصر"));
            }
            var scan = new Button {Content=L("Scan for privacy suggestions","فحص اقتراحات الخصوصية")};
            panel.Children.Add(scan);
            var suggestions = new StackPanel { Spacing=4 };
            panel.Children.Add(suggestions);
            scan.Click += async (_,_) =>
            {
                scan.IsEnabled=false;
                try
                {
                    var draft = await LocalCaptureService.OpenProfile(_profile).DiscoverAsync(_windowToken);
                    var candidates = draft.PrivacySuggestions();
                    suggestions.Children.Add(ReportText($"{candidates.Length} possible exclusions. Select only those you want to exclude."));
                    foreach (var rule in candidates)
                        suggestions.Children.Add(new CheckBox {Content=rule,IsChecked=false});
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { suggestions.Children.Add(ReportText("Privacy scan unavailable [P01]")); }
            };
            Line(L("Detected browsers","المتصفحات المكتشفة"));
            var inventory=LiveTabs.Inventory();
            foreach(var browser in inventory) Line(browser);
            if(inventory.Length==0) Line("No browser registrations or live connections detected.");
            Line("Activity · latest local captures");
            var activity=await Task.Run(()=>store.List(_windowToken).Where(r=>r.CapturedAt.HasValue).Take(10).ToArray(),_windowToken);
            if(!MayReviewDesktopReport) return;
            foreach(var entry in activity) Line($"{entry.CapturedAt?.ToLocalTime():g} · {entry.Apps} apps · {entry.Folders} folders · {entry.Tabs} tabs");
            if(activity.Length==0) Line("No capture activity yet.");
            Line(L("Restore history","سجل الاستعادة"));
            string? undo=null;
            var dialog = new ContentDialog { XamlRoot=root, Title=L("Diagnostics","التشخيص"),
                Content=new ScrollViewer {Content=panel,MaxHeight=430}, CloseButtonText=L("Close","إغلاق"),
                PrimaryButtonText=L("Apply exclusions","تطبيق الاستثناءات"),DefaultButton=ContentDialogButton.Close };
            cleanup.Click+=(_,_)=>{quarantine=true;EndPage();};
            foreach (var outcome in report.History)
            {
                string observed = outcome.Visible is int seen ? $"{seen}/{outcome.Applications}" : "unknown";
                var receipt=ReportText($"{outcome.Time.ToLocalTime():g} · {outcome.Status} · Requested {outcome.Requested} · Windows seen {observed} · Already open {outcome.AlreadyOpen}");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(receipt,"DesktopObservedReceipt");
                panel.Children.Add(receipt);
                if (_allRows.FirstOrDefault(r=>r.Id==outcome.Source) is { } source)
                    Line(L("Source capture · ","اللقطة الأصلية · ")+source.Title);
                if (outcome.SeenIndices.Length>0)
                    Line(L("Window observed for item numbers · ","شوهدت نافذة للعناصر · ")+
                        string.Join(", ",outcome.SeenIndices.Select(i=>i+1)));
                if (outcome.AbsentIndices.Length>0)
                    Line(L("No window observed for item numbers · ","لم تظهر نافذة للعناصر · ")+
                        string.Join(", ",outcome.AbsentIndices.Select(i=>i+1)));
                if (outcome.Undo is not { } key || !_allRows.Any(r=>RowKey(r)==key)) continue;
                var button=new Button {Content=L("Review this undo checkpoint","مراجعة نقطة التراجع")};
                button.Click+=(_,_)=>{undo=key;EndPage();};
                panel.Children.Add(button);
            }
            if (report.History.Length==0) Line(L("No recorded restores yet.","لا استعادة مسجلة بعد."));
            Line(L("System events · 30 days","أحداث النظام · ٣٠ يومًا"));
            if(report.Events?.FirstOrDefault(e=>e.Code is 41 or 6008 or 1001) is { } incident)
            {
                var point=await Task.Run(()=>RecoveryEvent.LastLocalBefore(store.List(_windowToken),incident.Time),_windowToken);
                if(point?.CapturedAt is { } before && point.SourceSha256 is { } fingerprint)
                {
                    Line($"Local recovery point · {before.ToLocalTime():g} · {Math.Ceiling((incident.Time-before).TotalMinutes):N0} min before the recorded event. Windows may record the event at the next boot.");
                    var inspect=new Button {Content="Review the pre-restart workspace"};
                    inspect.Click+=(_,_)=>{undo=DesktopPreferences.Key(point.Id,fingerprint);EndPage();};
                    panel.Children.Add(inspect);
                }
                else Line("No readable local capture before this event.");
            }
            if (report.Events == null) Line("Event log unavailable [D02]");
            else foreach (var change in report.Events) Line($"{change.Time.ToLocalTime():g} · {change.Meaning} · {change.Code}");
            Line($"Session Recovery · {typeof(StudioCapture).Assembly.GetName().Version} · {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
            Line("Local profile. No automatic sharing. A window observation does not verify unsaved work.");
            var result=await ShowPageAsync(dialog);
            if (!MayReviewDesktopReport) return;
            if (quarantine)
            {
                var confirm=new ContentDialog {Title=L("Quarantine old files?","عزل الملفات القديمة؟"),XamlRoot=root,
                    Content=ReportText("Move unreadable captures and interrupted capture writes older than one day to Quarantine inside this profile. No files are deleted. Accessible captures stay in history."),
                    PrimaryButtonText=L("Quarantine","عزل"),CloseButtonText=L("Cancel","إلغاء"),DefaultButton=ContentDialogButton.Close};
                if (await confirm.ShowAsync()==ContentDialogResult.Primary && MayReviewDesktopReport)
                {
                    var count=await Task.Run(()=>store.QuarantineUnavailable(_windowToken),_windowToken);
                    await RefreshHistoryAsync($"Quarantined {count} files.");
                }
            }
            else if (undo != null && _allRows.FirstOrDefault(r=>RowKey(r)==undo) is {Digest:{ } hash} row)
            {
                Present(Phase.Restoring);
                await ShowReviewWindowAsync(row.Id,hash,_windowToken);
            }
            else if (result == ContentDialogResult.Primary && _preferences is { } prefs)
            {
                var selected=suggestions.Children.OfType<CheckBox>().Where(c=>c.IsChecked==true).Select(c=>(string)c.Content).ToArray();
                if (selected.Length==0) return;
                var next=prefs.Edit(prefs.Theme,null,null,prefs.Exclusions.Union(selected.Where(s=>s.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)),StringComparer.OrdinalIgnoreCase).ToArray());
                next=next with {Protection=prefs.Protection with {BlockedSites=prefs.Protection.BlockedSites.Union(
                    selected.Where(s=>!s.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)),StringComparer.OrdinalIgnoreCase).ToArray()}};
                using var lease=store.CreateCheckpointWriteLease().TryAcquire() ?? throw new IOException();
                DesktopPreferenceStore.ForCurrentUser().Write(next);
                _preferences=next;
                Status.Text=L("Exclusions saved.","تم حفظ الاستثناءات.");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { if (MayReviewDesktopReport) Status.Text=L("Diagnostics unavailable [D03]","التشخيص غير متاح [D03]"); }
        finally { _editing=false; }
    }
}
#endif
