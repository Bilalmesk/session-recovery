using System.Globalization;

namespace SessionRecovery.Core;

public sealed record DesktopTuning
{
    public int IdleMinutes { get; init; } = 15;
    public int BatteryPercent { get; init; } = 20;
    public int FreeMiB { get; init; } = 200;
    public int KeepDays { get; init; }
    public int HourlyDays { get; init; } = 7;
    public int DailyDays { get; init; } = 30;
    public int SleepCount { get; init; } = 3;
    public string LaunchOrder { get; init; } = "";

    // Only order already reviewed apps. Never turn a preference into a launch target or arguments.
    public bool IsValid()
    {
        if(IdleMinutes is not (5 or 10 or 15 or 30 or 60) ||
           BatteryPercent is not (10 or 15 or 20 or 25 or 30 or 40) ||
           FreeMiB is not (200 or 500 or 1024 or 2048 or 4096) ||
           KeepDays is not (0 or 1 or 3 or 7 or 14 or 30) ||
           HourlyDays is not (0 or 1 or 3 or 7 or 14) ||
           DailyDays is not (0 or 7 or 14 or 30 or 60 or 90) ||
           SleepCount is <1 or >3 || LaunchOrder is null || LaunchOrder.Length>4096) return false;
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var line in Lines())
        {
            var fields=line.Split(',',StringSplitOptions.TrimEntries);
            var app=fields[0];
            if(fields.Length>2 || app.Length is <5 or >128 ||
                !app.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ||
                app.Any(c=>!char.IsLetterOrDigit(c) && c is not (' ' or '.' or '-' or '_' or '(' or ')')) ||
                !seen.Add(app) || seen.Count>32 ||
                fields.Length==2 && (!int.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out var seconds) ||
                    seconds is <0 or >15)) return false;
        }
        return true;
    }

    private string[] Lines()=>LaunchOrder.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
    internal (int Rank,int Delay) RuleFor(ApprovedRestoreTarget item)
    {
        if(item.Kind==ApprovedRestoreKind.Application)
        {
            int rank=0;
            foreach(var line in Lines())
            {
                var fields=line.Split(',',StringSplitOptions.TrimEntries);
                if(fields[0].Equals(BrowserProfiles.Leaf(item.Path),StringComparison.OrdinalIgnoreCase))
                    return (rank,fields.Length==1?0:int.Parse(fields[1],CultureInfo.InvariantCulture));
                rank++;
            }
        }
        return (int.MaxValue,0);
    }
}
