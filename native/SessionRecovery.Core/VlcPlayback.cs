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

    internal static int Observe(uint processId,string file,int saved,string directory)
    {
        bool autoResume=false;
        try
        {
            var settings=BrowserProfiles.ReadBounded(Path.Combine(directory,"vlcrc"),1024*1024);
            autoResume=Encoding.UTF8.GetString(settings).Split('\n').Any(line=>line.Trim()=="qt-continue=1");
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { }
        try
        {
            using var player=Process.GetProcessById(checked((int)processId));
            if(!player.ProcessName.Equals("vlc",StringComparison.OrdinalIgnoreCase) || player.HasExited) return 0;
            var sample=new VlcSample(player.Id,player.StartTime.ToUniversalTime().Ticks,file,saved,
                player.TotalProcessorTime.TotalMilliseconds,Environment.TickCount64,0);
            lock(Gate)
            {
                int position=Estimate(previous,sample,autoResume);
                previous=sample with {Position=position};
                return position;
            }
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { return autoResume?saved:0; }
    }
}
