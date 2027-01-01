#if SESSION_RECOVERY_DESKTOP_TEST
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

public sealed partial class StudioCapture
{
    private async Task OfferRecoveryAsync(CancellationToken token)
    {
        try
        {
            var store = LocalCaptureStore.OpenProfile(_profile);
            var candidate = await Task.Run(() =>
            {
                var before=RecoveryStartup.Boundary??DateTimeOffset.UtcNow;
                return RecoveryEvent.LastLocalBefore(store.List(token),before);
            }, token);
            if (candidate?.CapturedAt is not { } when || candidate.SourceSha256 is not { } hash ||
                _preferences?.Protection is not { } policy ||
                DateTimeOffset.UtcNow-when > TimeSpan.FromHours(policy.MaxAgeHours) || token.IsCancellationRequested ||
                !MayReviewDesktopReport || _editing || _desktopSupportDialog!=null || XamlRoot is not { } root) return;
            _editing=true;
            try
            {
                var dialog = new ContentDialog {XamlRoot=root,Title=RecoveryStartup.Boundary!=null?L("Recover an interrupted session","استعادة جلسة منقطعة"):L("Resume your workspace","استئناف مساحة العمل"),
                    Content=ReportText(L($"Review the workspace saved at {when.ToLocalTime():g}? Nothing opens during review.",
                        $"هل تريد مراجعة مساحة العمل المحفوظة في {when.ToLocalTime():g}؟")),
                    PrimaryButtonText=L("Review","مراجعة"),CloseButtonText=L("Skip","تخطي"),DefaultButton=ContentDialogButton.Close};
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(dialog,"RecoveryOffer");
                var decision=await dialog.ShowAsync();
                RecoveryStartup.Acknowledge();
                if(decision!=ContentDialogResult.Primary || !MayReviewDesktopReport || token.IsCancellationRequested) return;
                Present(Phase.Restoring);
                await ShowReviewWindowAsync(candidate.Id,hash,token);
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
            // Core writes its findings, its restore statuses and the event meanings in English.
            // The page says them in the app's language and falls back to the English sentence
            // when one has no translation yet, so a new finding shows up rather than vanishing.
            string Said(string english) => english switch
            {
                "No readable capture. Save one now." => L(english,"لا لقطة مقروءة. احفظ واحدة الآن."),
                "Stale capture. Save the current workspace." => L(english,"اللقطة قديمة. احفظ مساحة العمل الحالية."),
                "Unreadable captures. Use a verified earlier entry." => L(english,"لقطات غير مقروءة. استخدم إدخالًا سابقًا موثوقًا."),
                "Workspace protection off. Enable it in Protection." => L(english,"حماية مساحة العمل متوقفة. فعّلها من الحماية."),
                "Protection paused. Resume to record." => L(english,"الحماية موقوفة مؤقتًا. استأنف للتسجيل."),
                "Automatic history full. Review retention." => L(english,"السجل التلقائي ممتلئ. راجع مدة الاحتفاظ."),
                "Low disk space." => L(english,"مساحة القرص منخفضة."),
                "Last restore incomplete. Review the result." => L(english,"الاستعادة الأخيرة غير مكتملة. راجع النتيجة."),
                "RequestsRecorded" => L(english,"سُجلت الطلبات"),
                "NotApproved" => L(english,"غير معتمد"),
                "AlreadyUsed" => L(english,"مستخدمة سابقًا"),
                "CaptureChanged" => L(english,"تغيّرت اللقطة"),
                "TargetChanged" => L(english,"تغيّر الهدف"),
                "Cancelled" => L(english,"أُلغي"),
                "ReceiptUnavailable" => L(english,"الإيصال غير متاح"),
                "UnknownOutcome" => L(english,"نتيجة غير معروفة"),
                "Unexpected restart" => L(english,"إعادة تشغيل غير متوقعة"),
                "System error report" => L(english,"تقرير خطأ في النظام"),
                "System startup" => L(english,"بدء تشغيل النظام"),
                "Normal shutdown" => L(english,"إغلاق عادي"),
                "Requested shutdown" => L(english,"إغلاق مطلوب"),
                "System event" => L(english,"حدث نظام"),
                _ => english
            };
            // The browser inventory is Core's, and its first half is a process file name: chrome.exe
            // stays chrome.exe in every language, because a translated file name names nothing.
            // Only the state after the separator is a sentence.
            string Browser(string entry)
            {
                var parts = entry.Split(" · ", 2);
                if (parts.Length != 2) return entry;
                return parts[0] + " · " + (parts[1] == "live tabs connected"
                    ? L("live tabs connected", "تبويبات حية متصلة")
                    : L("registered", "مسجل"));
            }
            var grade = report.Score switch { >=90=>L("Excellent","ممتاز"), >=75=>L("Good","جيد"), >=55=>L("Fair","مقبول"), >=30=>L("Poor","ضعيف"), _=>L("Critical","حرج") };
            Line(L($"Recovery score · {report.Score}/100 · {grade}", $"درجة الاستعادة · {report.Score}/100 · {grade}"));
            var enabled=DesktopTray.AtSignIn();
            var plan=_preferences?.Protection;
            Line(!enabled?L("Start at sign-in is off. Open Studio manually after restarting.","التشغيل عند تسجيل الدخول متوقف. افتح الاستوديو يدويًا بعد إعادة التشغيل."):
                plan is {Enabled:true,ProtectAfterExit:true}?L("Sign-in is registered for background protection. Windows startup settings may override this.","تسجيل الدخول مسجل للحماية في الخلفية. قد تتجاوز إعدادات بدء ويندوز هذا."):
                L("Studio is registered to open at sign-in.","الاستوديو مسجل للفتح عند تسجيل الدخول."));
            Line(plan?.ReviewEverySignIn==true?L("Recovery review at every sign-in.","مراجعة الاستعادة عند كل تسجيل دخول."):
                plan?.CrashPrompt==true?L("Recovery review after interruption.","مراجعة الاستعادة بعد الانقطاع."):L("Recovery prompts are off.","تنبيهات الاستعادة متوقفة."));
            foreach (var issue in report.Findings) Line("• "+Said(issue));
            Line(L($"{_allRows.Length} records · {report.UniqueApps} apps · {report.Sites} sites · {report.Notes} notes · {report.Bytes/1024:N0} KiB", $"{_allRows.Length} سجل · {report.UniqueApps} تطبيق · {report.Sites} موقع · {report.Notes} ملاحظة · {report.Bytes/1024:N0} ك.ب"));
            Line(L($"Storage · {report.Unreadable} unreadable · {report.Partials} partial files", $"التخزين · {report.Unreadable} غير مقروء · {report.Partials} ملف جزئي"));
            bool quarantine=false, importLegacy=false;
            var cleanup=new Button { Content=L("Review quarantine…","مراجعة العزل…") };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(cleanup,"DesktopQuarantine");
            if (report.Unreadable+report.Partials>0) panel.Children.Add(cleanup);
            var legacyHome=LegacyImport.DiscoverHome();
            if (legacyHome is not null)
            {
                var import=new Button { Content=L("Import Session Recovery 4.x snapshots…","استيراد لقطات الإصدار 4.x…") };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(import,"DesktopImportLegacy");
                import.Click+=(_,_)=>{importLegacy=true;EndPage();};
                panel.Children.Add(import);
            }
            var newest = _allRows.FirstOrDefault(row=>row.CanRestore);
            if (newest?.Digest is { } digest)
            {
                var check = await Task.Run(()=>DesktopDrill.Evaluate(store,newest.Id,digest,null,null,_windowToken),_windowToken);
                Line(L($"Newest readable capture · {check.Available}/{check.Checked} targets available · {check.ExcludedNow} now excluded · no launches", $"أحدث لقطة مقروءة · {check.Available}/{check.Checked} هدفًا متاح · {check.ExcludedNow} مستثنى الآن · بلا تشغيل"));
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
                    suggestions.Children.Add(ReportText(L($"{candidates.Length} possible exclusions. Select only those you want to exclude.", $"{candidates.Length} استثناء محتمل. حدد فقط ما تريد استثناءه.")));
                    foreach (var rule in candidates)
                        suggestions.Children.Add(new CheckBox {Content=rule,IsChecked=false});
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { suggestions.Children.Add(ReportText(L("Privacy scan unavailable [P01]","فحص الخصوصية غير متاح [P01]"))); }
            };
            Line(L("Detected browsers","المتصفحات المكتشفة"));
            var inventory=LiveTabs.Inventory();
            foreach(var browser in inventory) Line(Browser(browser));
            if(inventory.Length==0) Line(L("No browser registrations or live connections detected.","لم يُعثر على متصفحات مسجلة أو اتصالات حية."));
            Line(L("Activity · latest local captures","النشاط · آخر اللقطات المحلية"));
            var activity=await Task.Run(()=>store.List(_windowToken).Where(r=>r.CapturedAt.HasValue).Take(10).ToArray(),_windowToken);
            if(!MayReviewDesktopReport) return;
            foreach(var entry in activity) Line(L($"{entry.CapturedAt?.ToLocalTime():g} · {entry.Apps} apps · {entry.Folders} folders · {entry.Tabs} tabs", $"{entry.CapturedAt?.ToLocalTime():g} · {entry.Apps} تطبيق · {entry.Folders} مجلد · {entry.Tabs} تبويب"));
            if(activity.Length==0) Line(L("No capture activity yet.","لا نشاط التقاط بعد."));
            Line(L("Restore history","سجل الاستعادة"));
            string? undo=null;
            var dialog = new ContentDialog { XamlRoot=root, Title=L("Diagnostics","التشخيص"),
                Content=new ScrollViewer {Content=panel,MaxHeight=430}, CloseButtonText=L("Close","إغلاق"),
                PrimaryButtonText=L("Apply exclusions","تطبيق الاستثناءات"),DefaultButton=ContentDialogButton.Close };
            cleanup.Click+=(_,_)=>{quarantine=true;EndPage();};
            foreach (var outcome in report.History)
            {
                string observed = outcome.Visible is int seen ? $"{seen}/{outcome.Applications}" : L("unknown","غير معروف");
                var receipt=ReportText(L($"{outcome.Time.ToLocalTime():g} · {outcome.Status} · Requested {outcome.Requested} · Windows seen {observed} · Already open {outcome.AlreadyOpen}", $"{outcome.Time.ToLocalTime():g} · {Said(outcome.Status.ToString())} · طُلب {outcome.Requested} · وُجدت نافذة {observed} · مفتوح مسبقًا {outcome.AlreadyOpen}"));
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
                    Line(L($"Local recovery point · {before.ToLocalTime():g} · {Math.Ceiling((incident.Time-before).TotalMinutes):N0} min before the recorded event. Windows may record the event at the next boot.", $"نقطة استعادة محلية · {before.ToLocalTime():g} · قبل الحدث المسجل بـ {Math.Ceiling((incident.Time-before).TotalMinutes):N0} دقيقة. قد يسجل ويندوز الحدث عند التشغيل التالي."));
                    var inspect=new Button {Content=L("Review the pre-restart workspace","مراجعة مساحة العمل قبل إعادة التشغيل")};
                    inspect.Click+=(_,_)=>{undo=DesktopPreferences.Key(point.Id,fingerprint);EndPage();};
                    panel.Children.Add(inspect);
                }
                else Line(L("No readable local capture before this event.","لا لقطة محلية مقروءة قبل هذا الحدث."));
            }
            if (report.Events == null) Line(L("Event log unavailable [D02]","سجل الأحداث غير متاح [D02]"));
            else foreach (var change in report.Events) Line($"{change.Time.ToLocalTime():g} · {Said(change.Meaning)} · {change.Code}");
            Line($"Session Recovery · {typeof(StudioCapture).Assembly.GetName().Version} · {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
            Line(L("Local profile. No automatic sharing. A window observation does not verify unsaved work.","ملف شخصي محلي. لا مشاركة تلقائية. رؤية النافذة لا تثبت وجود عمل غير محفوظ."));
            var result=await ShowPageAsync(dialog);
            if (!MayReviewDesktopReport) return;
            if (quarantine)
            {
                var confirm=new ContentDialog {Title=L("Quarantine old files?","عزل الملفات القديمة؟"),XamlRoot=root,
                    Content=ReportText(L("Move unreadable captures and interrupted capture writes older than one day to Quarantine inside this profile. No files are deleted. Accessible captures stay in history.","انقل اللقطات غير المقروءة والكتابات المتقطعة الأقدم من يوم إلى العزل داخل هذا الملف الشخصي. لا يُحذف أي ملف. تبقى اللقطات المتاحة في السجل.")),
                    PrimaryButtonText=L("Quarantine","عزل"),CloseButtonText=L("Cancel","إلغاء"),DefaultButton=ContentDialogButton.Close};
                if (await confirm.ShowAsync()==ContentDialogResult.Primary && MayReviewDesktopReport)
                {
                    var count=await Task.Run(()=>store.QuarantineUnavailable(_windowToken),_windowToken);
                    await RefreshHistoryAsync(L($"Quarantined {count} files.", $"عُزل {count} ملف."));
                }
            }
            else if (importLegacy && legacyHome is not null)
            {
                var confirm=new ContentDialog {Title=L("Import Session Recovery 4.x snapshots?","استيراد لقطات الإصدار 4.x؟"),XamlRoot=root,
                    Content=ReportText(L("Copy the readable snapshots from Session Recovery 4.x into this profile. Apps, folders and browser tabs keep their original capture times, and imported captures are labelled as imported. The 4.x folder is only read: nothing in it is renamed, rewritten or deleted, and a second import copies nothing.",
                        "انسخ اللقطات المقروءة من الإصدار 4.x إلى هذا الملف الشخصي. يُقرأ مجلد 4.x فقط ولا يُعدّل أو يُحذف منه شيء، والاستيراد مرة أخرى لا ينسخ شيئًا.")),
                    PrimaryButtonText=L("Import","استيراد"),CloseButtonText=L("Cancel","إلغاء"),DefaultButton=ContentDialogButton.Close};
                if (await confirm.ShowAsync()==ContentDialogResult.Primary && MayReviewDesktopReport)
                {
                    var imported=await Task.Run(()=>LegacyImport.ImportAsync(store,LegacyImport.SnapshotsUnder(legacyHome),null,_windowToken),_windowToken);
                    await RefreshHistoryAsync(imported.Summary);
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
