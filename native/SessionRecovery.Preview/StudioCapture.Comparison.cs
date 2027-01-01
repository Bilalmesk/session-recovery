#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

public sealed partial class StudioCapture
{
    private async void CompareClicked(object sender,RoutedEventArgs args)
    {
        if (_editing || !MayReviewDesktopReport || XamlRoot is not { } root) return;
        var rows=_allRows.Where(r=>r.CanRestore).ToArray();
        if (rows.Length<2)
        {
            Status.Text=L("Save two captures to compare them.","احفظ لقطتين للمقارنة.");
            return;
        }
        _editing=true;
        try
        {
            var names=rows.Select((row,i)=>$"{i+1} · {row.Title} · {row.Details}").ToArray();
            int selected=History.SelectedItem is CaptureHistoryRow current ? Array.FindIndex(rows,r=>r.Id==current.Id) : -1;
            var from=ProtectionChoice(L("From","من"),names);
            var to=ProtectionChoice(L("To","إلى"),names);
            to.SelectedIndex=selected<0?0:selected;
            from.SelectedIndex=to.SelectedIndex+1<rows.Length?to.SelectedIndex+1:0;
            var change=new Button {Content=L("Compare","مقارنة")};
            AutomationProperties.SetAutomationId(change,"DesktopCompareApply");
            var results=new ListView {MaxHeight=220,SelectionMode=ListViewSelectionMode.None};
            var summary=ReportText(L("Details stay on this PC. No apps will open.","تبقى التفاصيل محلية دون فتح تطبيقات."));
            AutomationProperties.SetAutomationId(summary,"DesktopComparisonSummary");
            var panel=new StackPanel {Spacing=6};
            panel.Children.Add(from);
            panel.Children.Add(to);
            panel.Children.Add(change);
            panel.Children.Add(summary);
            panel.Children.Add(results);
            void Reset(object sender,SelectionChangedEventArgs args)
            {
                results.ItemsSource=null;
                summary.Text="";
                change.IsEnabled=from.SelectedIndex!=to.SelectedIndex;
            }
            from.SelectionChanged+=Reset;
            to.SelectionChanged+=Reset;
            change.Click+=async (_,_) =>
            {
                try
                {
                    change.IsEnabled=from.IsEnabled=to.IsEnabled=false;
                    var a=rows[from.SelectedIndex];
                    var b=rows[to.SelectedIndex];
                    var diff=await Task.Run(() =>
                    {
                        var store=LocalCaptureStore.OpenProfile(_profile);
                        return DesktopComparison.Compare(store.Read(a.Id,a.Digest)??throw new IOException(),
                            store.Read(b.Id,b.Digest)??throw new IOException());
                    },_windowToken);
                    summary.Text=$"+ {diff.Added.Length}   − {diff.Removed.Length}";
                    results.ItemsSource=diff.Added.Select(s=>"+ "+s).Concat(diff.Removed.Select(s=>"− "+s)).ToArray();
                }
                catch(Exception ex) when(ex is not OutOfMemoryException) { summary.Text="Comparison unavailable [D05]"; }
                finally {change.IsEnabled=from.IsEnabled=to.IsEnabled=true;}
            };
            var dialog=new ContentDialog {Title=L("Compare captures","مقارنة اللقطات"),Content=panel,
                XamlRoot=root,CloseButtonText=L("Close","إغلاق")};
            await ShowPageAsync(dialog);
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { Status.Text=L("Comparison unavailable [D05]","المقارنة غير متاحة [D05]"); }
        finally { _editing=false; }
    }
}
#endif
