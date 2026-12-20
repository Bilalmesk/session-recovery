#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

internal sealed class TuningPanel
{
    public Expander View { get; }
    private readonly TextBox order;
    private readonly ComboBox idle,battery,disk,hourly,daily,sleep;
    private readonly NumberBox days;
    internal TuningPanel(DesktopTuning value)
    {
        var content=new StackPanel { Spacing=12 };
        View=new Expander { Header="Capture limits and launch order",Content=content,
            HorizontalAlignment=HorizontalAlignment.Stretch, HorizontalContentAlignment=HorizontalAlignment.Stretch };
        ComboBox Choice(string label,int selected,params int[] values)
        {
            var box=new ComboBox {Header=label,ItemsSource=values,SelectedIndex=Array.IndexOf(values,selected),
                HorizontalAlignment=HorizontalAlignment.Stretch};
            AutomationProperties.SetName(box,label);
            content.Children.Add(box);
            return box;
        }
        idle=Choice("Idle threshold (minutes)",value.IdleMinutes,5,10,15,30,60);
        battery=Choice("Pause on battery at or below (%)",value.BatteryPercent,10,15,20,25,30,40);
        disk=Choice("Minimum free storage (MiB)",value.FreeMiB,200,500,1024,2048,4096);
        content.Children.Add(new TextBlock { Text="When archiving is enabled, preserve recent snapshots and one per hour or day. Zero turns off that tier. Pinned items stay available.",TextWrapping=TextWrapping.Wrap });
        days=new NumberBox {Header="Keep every snapshot for this many days (0–3650)",Minimum=0,Maximum=3650,Value=value.KeepDays,
            SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Compact};
        content.Children.Add(days);
        hourly=Choice("Hourly history (days)",value.HourlyDays,0,1,3,7,14);
        daily=Choice("Daily history (days)",value.DailyDays,0,7,14,30,60,90);
        sleep=Choice("Pinned hibernation checkpoints",value.SleepCount,1,2,3);
        order=new TextBox {Header="Launch order and delay",AcceptsReturn=true,MinHeight=96,MaxLength=4096,
            Text=value.LaunchOrder,PlaceholderText="notepad.exe\rbrave.exe, 3"};
        AutomationProperties.SetName(order,"Launch order and delay");
        content.Children.Add(order);
        content.Children.Add(new TextBlock { Text="One app name per line, optionally followed by a comma and a delay of 0–15 seconds before opening it. Only selected apps can open. Unlisted items follow, with unsaved work first.",TextWrapping=TextWrapping.Wrap });
    }
    internal DesktopTuning Read()=>new() {
        IdleMinutes=(int)idle.SelectedItem, BatteryPercent=(int)battery.SelectedItem, FreeMiB=(int)disk.SelectedItem,
        KeepDays=double.IsFinite(days.Value) && days.Value==Math.Truncate(days.Value)?(int)days.Value:-1, HourlyDays=(int)hourly.SelectedItem, DailyDays=(int)daily.SelectedItem,
        SleepCount=(int)sleep.SelectedItem, LaunchOrder=order.Text.Trim()
    };
}
#endif
