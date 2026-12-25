using System.Diagnostics;
using System.Text;

namespace SessionRecovery.Core;

internal sealed record VlcSample(int ProcessId,long Start,string File,int Saved,double CpuMs,long Tick,int Position)
{
    public override string ToString() => "VLC";
}

internal static class VlcPlayback
{
    private static readonly object Gate=new();
    private static VlcSample? previous;
    internal static int Estimate(VlcSample? prior,VlcSample now,bool autoResume)
    {
        int saved=autoResume ? now.Saved : 0;
        if(prior is null || prior.Start!=now.Start || prior.ProcessId!=now.ProcessId ||
            !string.Equals(prior.File,now.File,StringComparison.OrdinalIgnoreCase) || prior.Saved!=now.Saved)
            return saved;
        long ms=now.Tick-prior.Tick;
        if(ms<0 || ms>TimeSpan.FromMinutes(31).TotalMilliseconds || now.CpuMs<prior.CpuMs) return saved;
        if(prior.Position<=0 || !autoResume) return 0;
        if(now.CpuMs-prior.CpuMs<ms*0.003) return prior.Position;
        return (int)Math.Min(2147484L,prior.Position+ms/1000);
    }

    // VLC 3 Qt: 0 = Never, 1 = Ask, 2 = Always. A RecentsMRL time is
    // historical; the Ask prompt is not evidence that the user accepted it.
    // Even Always is only a heuristic when the running input overrides it.
    internal static bool QtAlwaysResumes(int major, string vlcrc)
    {
        if (major != 3) return false;
        ReadOnlySpan<char> data = vlcrc.AsSpan();
        if (!data.IsEmpty && data[0] == '\uFEFF') data = data[1..];
        const string key = "qt-continue=";
        bool always = false;
        foreach (var range in data.Split('\n'))
        {
            var line = data[range].TrimEnd('\r');
            if (line.StartsWith(key, StringComparison.Ordinal))
                // VLC 3's config loader drops the last byte of each line, even
                // when EOF is reached without a newline. Do not trust that setting.
                always = range.End.GetOffset(data.Length) < data.Length && line[key.Length..].SequenceEqual("2");
        }
        return always;
    }

    internal static int Observe(uint processId,string file,int saved,string directory)
    {
        try
        {
            using var player=Process.GetProcessById(checked((int)processId));
            if(!player.ProcessName.Equals("vlc",StringComparison.OrdinalIgnoreCase) || player.HasExited) return 0;
            // Unknown releases must not inherit a stale VLC 3 setting.
            int major=player.MainModule?.FileVersionInfo.FileMajorPart ?? 0;
            if (major != 3) return 0;
            var settings=BrowserProfiles.ReadBounded(Path.Combine(directory,"vlcrc"),1024*1024);
            bool autoResume=QtAlwaysResumes(major,Encoding.UTF8.GetString(settings));
            var sample=new VlcSample(player.Id,player.StartTime.ToUniversalTime().Ticks,file,saved,
                player.TotalProcessorTime.TotalMilliseconds,Environment.TickCount64,0);
            lock(Gate)
            {
                int position=Estimate(previous,sample,autoResume);
                previous=sample with {Position=position};
                return position;
            }
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { return 0; }
    }
}
