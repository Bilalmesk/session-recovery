#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SessionRecovery.Core;
using System.Diagnostics;
using System.Security.Cryptography;

namespace SessionRecovery.Preview;

internal static class ProtectionHost
{
    private const string Helper="SessionRecovery.Protection.exe";
    private const string Studio="SessionRecovery.DesktopTest.exe";
    private const string StopName=@"Local\SessionRecovery.Studio53.StopProtection";
    private static readonly NamedWaitHandleOptions Scope=new() { CurrentUserOnly=true,CurrentSessionOnly=true };
    internal static bool IsWorker=>string.Equals(Path.GetFileName(Environment.ProcessPath),Helper,StringComparison.OrdinalIgnoreCase);

    private static void StartPeer(string name)
    {
        var directory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Bilalmesk","Session Recovery Studio 5.3");
        string path=Path.Combine(directory,name);
        if(!string.Equals(Environment.ProcessPath,Path.Combine(directory,IsWorker?Helper:Studio),StringComparison.OrdinalIgnoreCase))
            throw new IOException();
        using var self=File.OpenRead(Environment.ProcessPath!);
        using var peer=File.OpenRead(path);
        if(!SHA256.HashData(self).SequenceEqual(SHA256.HashData(peer))) throw new IOException();
        using var started=Process.Start(new ProcessStartInfo(path){UseShellExecute=false,WorkingDirectory=directory});
    }

    internal static bool Start()
    {
        try { StartPeer(Helper); return true; }
        catch(Exception e) when(e is not OutOfMemoryException) { return false; }
    }

    internal static bool Stop()
    {
        try
        {
            if(EventWaitHandle.TryOpenExisting(StopName,Scope,out var signal))
                using(signal) return signal.Set();
        }
        catch(Exception e) when(e is not OutOfMemoryException) { }
        return false;
    }

    internal static async Task RunAsync()
    {
        using var stop=new EventWaitHandle(false,EventResetMode.ManualReset,StopName,Scope,out bool first);
        if(!first) return;
        var settings=DesktopPreferenceStore.ForCurrentUser();
        var prefs=settings.Read();
        var policy=prefs.Protection;
        if(!policy.Enabled || !policy.ProtectAfterExit) return;
        RecoveryStartup.Arm();
        var window=new Window {Title="Session Recovery · Background protection"};
        var panel=new StackPanel {Spacing=10,Padding=new Thickness(20)};
        var label=new TextBlock {Text="Protection is running. Studio is closed.",TextWrapping=TextWrapping.Wrap};
        var quit=new Button {Content="Stop protection"};
        quit.Click+=(_,_)=>stop.Set();
        panel.Children.Add(label);
        panel.Children.Add(quit);
        window.Content=panel;
        window.Closed+=(_,_)=>stop.Set();
        bool paused=policy.Paused(DateTimeOffset.UtcNow);
        bool localPause=false;
        void Command(int choice)
        {
            if(choice==4) stop.Set();
            if(choice==3)
            {
                if(paused) choice=1;
                else localPause=!localPause;
            }
            if(choice==1)
            {
                try { StartPeer(Studio); }
                catch(Exception e) when(e is not OutOfMemoryException) { window.Activate(); }
            }
            if(choice==5 && policy.HibernateGuard && !paused && !localPause) _=HibernateCheckpoint();
        }
        static async Task HibernateCheckpoint()
        {
            try { await LocalCaptureStore.ProtectWorkspaceAsync(false,CancellationToken.None,true); }
            catch(Exception e) when(e is not OutOfMemoryException) { }
        }
        using var tray=new DesktopTray(window,Command,()=>paused || localPause){MonitorOnly=true};
        tray.Enable(true);
        if(!tray.Active) window.Activate();
        else tray.Notice("Studio closed. Protection is running. Use the tray menu to pause or stop.");
        using var cancel=new CancellationTokenSource();
        _=StudioUpdates.WatchAsync(tray.Notice,cancel.Token);
        var wait=ThreadPool.RegisterWaitForSingleObject(stop,(_,_)=>cancel.Cancel(),null,Timeout.Infinite,true);
        var next=DateTimeOffset.UtcNow.AddMinutes(policy.Minutes);
        var last=DateTimeOffset.UtcNow;
        DateTimeOffset? changed=null;
        nint prior=0;
        try
        {
            while(!stop.WaitOne(0))
            {
                await Task.Delay(1500,cancel.Token);
                var now=DateTimeOffset.UtcNow;
                bool wasPaused=paused;
                paused=policy.Paused(now);
                if(wasPaused!=paused || localPause) tray.Enable(true);
                if(paused || localPause || policy.PauseIdle && DesktopTray.Idle(policy.Tuning?.IdleMinutes??15) ||
                    policy.PauseFullscreen && DesktopTray.Fullscreen()) continue;
                var foreground=DesktopTray.GetForegroundWindow();
                if(foreground!=0 && foreground!=prior)
                {
                    if(prior!=0 && policy.Changes) changed=now;
                    prior=foreground;
                }
                if(now<next && !(changed.HasValue && now-changed.Value>=TimeSpan.FromSeconds(4) &&
                    now-last>=TimeSpan.FromSeconds(30))) continue;
                changed=null;
                last=now;
                next=now.AddMinutes(policy.Minutes);
                try
                {
                    policy=settings.Read().Protection;
                    if(!policy.Enabled || !policy.ProtectAfterExit) break;
                    var result=await Task.Run(()=>LocalCaptureStore.ProtectWorkspaceAsync(false,cancel.Token),cancel.Token);
                    if(result==CheckpointResult.Saved && policy.NotifySaved) tray.NotifySaved();
                    if(result==CheckpointResult.CapacityReached) tray.Notice("History full [A03]. Review storage in Studio.");
                }
                catch(Exception e) when(e is not (OutOfMemoryException or OperationCanceledException))
                { tray.Notice("Background capture unavailable [B17]. Open Studio to review."); }
            }
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested) { }
        finally { wait.Unregister(null); cancel.Cancel(); if(stop.WaitOne(0)) RecoveryStartup.End(); }
    }
}
#endif
