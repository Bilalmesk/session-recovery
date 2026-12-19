#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

public sealed partial class StudioCapture
{
    private Window? _ownerWindow;

    private async void TransferClicked(object sender, RoutedEventArgs args)
    {
        if (_ownerWindow == null || !MayReviewDesktopReport || _editing || XamlRoot is not { } root) return;
        var id = _ownerWindow.AppWindow.Id;
        var selected = History.SelectedItem as CaptureHistoryRow;
        var panel = new StackPanel { Spacing = 10 };
        var action = ProtectionChoice(L("Action","الإجراء"), L("Export","تصدير"), L("Import","استيراد"));
        action.SelectedIndex = 0;
        var format = ProtectionChoice(L("Format","الصيغة"), L("Encrypted Recovery Kit","حزمة استعادة مشفرة"), L("Readable JSON","ملف JSON مقروء"),"Protected local backup (.srse)");
        format.SelectedIndex = 0;
        var pass = new PasswordBox { Header = L("Password · 12 or more characters","كلمة المرور · ١٢ حرفًا على الأقل"), MaxLength = 256 };
        var confirm = new PasswordBox { Header = L("Confirm password","تأكيد كلمة المرور"), MaxLength = 256 };
        var only = new CheckBox { Content = L("Selected capture only","اللقطة المحددة فقط"), IsEnabled = selected?.CanRestore == true };
        var rules = new CheckBox { Content = L("Add imported exclusions","أضف الاستثناءات المستوردة") };
        void Options()
        {
            pass.Visibility = format.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            confirm.Visibility = format.SelectedIndex == 0 && action.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            only.Visibility = action.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            rules.Visibility = action.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        }
        action.SelectionChanged += (_,_) => Options();
        format.SelectionChanged += (_,_) => Options();
        Options();
        foreach (var item in new Control[] { action, format, pass, confirm, only, rules }) panel.Children.Add(item);
        panel.Children.Add(ReportText(L("Includes private file locations, saved pages and notes. JSON is unencrypted. Export creates a new file. Import previews the contents first. Only use a trusted source.",
            "تتضمن الحزمة مواقع خاصة وصفحات وملاحظات. ملف JSON غير مشفر. راجع البيانات قبل استيرادها.")));
        var dialog = new ContentDialog { XamlRoot = root, Title = L("Recovery Kit","حزمة الاستعادة"), Content = new ScrollViewer
            { Content = panel, MaxHeight = 390 }, PrimaryButtonText = L("Choose location","اختر الموقع"), CloseButtonText = L("Cancel","إلغاء"),
            DefaultButton = ContentDialogButton.Close, FlowDirection = this.FlowDirection };
        _editing = true;
        bool importing = false;
        try
        {
            bool ValidKit()
            {
                if(format.SelectedIndex==2 && action.SelectedIndex==0)
                {
                    PageHint.Text="Set a backup folder in Automatic protection. Choose Import here to recover a protected backup.";
                    return false;
                }
                if(format.SelectedIndex!=0 || pass.Password.Length>=12 && (action.SelectedIndex!=0 || pass.Password==confirm.Password)) return true;
                PageHint.Text=L("Use 12 or more characters and matching passwords [K01]","تحقق من كلمة المرور [K01]");
                (pass.Password.Length<12?pass:confirm).Focus(FocusState.Programmatic);
                return false;
            }
            if (await ShowPageAsync(dialog,ValidKit) != ContentDialogResult.Primary || !MayReviewDesktopReport) return;
            var store = LocalCaptureStore.OpenProfile(_profile);
            string? password = format.SelectedIndex == 0 ? pass.Password : null;
            if (password != null && (password.Length < 12 || action.SelectedIndex == 0 && password != confirm.Password))
            {
                Status.Text = L("Check password length and confirmation [K01]", "تحقق من كلمة المرور [K01]");
                return;
            }
            pass.Password = confirm.Password = "";
            if (action.SelectedIndex == 0)
            {
                var folder = await new FolderPicker(id).PickSingleFolderAsync();
                if (folder == null || !MayReviewDesktopReport) return;
                string destination = folder.Path;
                var row = only.IsChecked == true ? selected : null;
                if (only.IsChecked == true && row?.CanRestore != true) return;
                int total = await Task.Run(() => store.ExportKit(destination,password,row?.Id,row?.Digest,_windowToken));
                Status.Text = L($"Exported and verified {total} captures.","تم التحقق من التصدير.");
                return;
            }
            var picker = new FileOpenPicker(id);
            picker.FileTypeFilter.Add(format.SelectedIndex==2 ? ".srse" : password == null ? ".json" : ".srkit");
            var choice = await picker.PickSingleFileAsync();
            if (choice == null || !MayReviewDesktopReport) return;
            string source = choice.Path;
            bool backup=format.SelectedIndex==2;
            var preview = await Task.Run(() => backup?LocalCaptureStore.PreviewBackup(source):LocalCaptureStore.PreviewKit(source,password));
            if (!MayReviewDesktopReport) return;
            var intro = L($"{preview.Count} captures, {preview.Targets} items and {preview.Rules} exclusions. Existing entries stay. No launch. First 20 locations:",
                $"{preview.Count} لقطات، {preview.Targets} عناصر، {preview.Rules} استثناءات. لا تشغيل. أول ٢٠ موقعًا:");
            var approval = new ContentDialog { XamlRoot = root, Title = L("Review import","راجع الاستيراد"),
                Content = new ScrollViewer { MaxHeight = 350, Content = ReportText(intro + "\n\n" + string.Join("\n",preview.Examples)) },
                PrimaryButtonText = L("Import","استيراد"), CloseButtonText = L("Cancel","إلغاء"), DefaultButton = ContentDialogButton.Close };
            if (await approval.ShowAsync() != ContentDialogResult.Primary || !MayReviewDesktopReport) return;
            bool merge = rules.IsChecked == true;
            importing = true;
            int added = await Task.Run(() => store.ImportKit(preview,merge,_windowToken));
            if (MayReviewDesktopReport) await RefreshHistoryAsync(L($"Imported {added} captures. Review before opening.",$"تم استيراد {added} لقطات."));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (MayReviewDesktopReport) Status.Text = importing ?
                L("Import stopped. Check history for saved items [K03]","توقف الاستيراد. تحقق من السجل [K03]") :
                L("Could not verify transfer. Check format, space and password [K02]","تعذر التحقق. راجع الصيغة والمساحة وكلمة المرور [K02]");
        }
        finally { pass.Password = confirm.Password = ""; _editing = false; }
    }
}
#endif
