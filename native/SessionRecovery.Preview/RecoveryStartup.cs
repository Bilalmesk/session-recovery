#if SESSION_RECOVERY_DESKTOP_TEST
using Microsoft.Win32;
using SessionRecovery.Core;

namespace SessionRecovery.Preview;

// Only time markers are persisted. Never infer consent to launch from an event.
internal static class RecoveryStartup
{
    private const string State=@"Software\Bilalmesk\Session Recovery Studio 5.3\Recovery";
    private static long session;
    private static bool worker=>ProtectionHost.IsWorker;
    internal static DateTimeOffset? Boundary {get; private set;}
    internal static bool Requested {get; private set;}
    private static long Read(string key)
    {
        try
        {
            using var data=Registry.CurrentUser.OpenSubKey(State);
            return data?.GetValue(key) is long value ? value : 0;
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { return 0; }
    }
    private static void Store(string key,long value)
    {
        try
        {
            using var data=Registry.CurrentUser.CreateSubKey(State);
            data.SetValue(key,value,RegistryValueKind.QWord);
            data.Flush();
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { }
    }
    internal static void Arm()
    {
        session=DateTimeOffset.UtcNow.UtcTicks;
        Store(worker?"Protection":"Studio",session);
    }
    internal static void End()
    {
        string name=worker?"Protection":"Studio";
        if(session!=0 && Read(name)==session) Store(name,0);
        session=0;
    }
    internal static void Acknowledge()
    {
        if(Boundary is { } time) Store("Reviewed",time.UtcTicks);
        Requested=false;
    }
    internal static bool Begin(bool signIn)
    {
        bool handedOff=ProtectionHost.Stop();
        try
        {
            var policy=DesktopPreferenceStore.ForCurrentUser().Read().Protection;
            var now=DateTimeOffset.UtcNow;
            var previous=Math.Max(Read("Studio"),handedOff?0:Read("Protection"));
            if(policy.CrashPrompt)
            {
                var events=RecoveryEvent.Recent();
                var recent=events?.Where(e=>e.Time<=now && e.Code is 41 or 6008 or 1001 or 6006 or 1074)
                    .OrderByDescending(e=>e.Time).FirstOrDefault();
                long reviewed=Read("Reviewed");
                if(recent is {Code:41 or 6008 or 1001} && recent.Time.UtcTicks>reviewed &&
                    now-recent.Time<=TimeSpan.FromHours(policy.MaxAgeHours))
                    Boundary=recent.Time;
                if(previous>reviewed && previous<=now.UtcTicks && (recent==null || recent.Time.UtcTicks<previous))
                    Boundary=now;
            }
            if(Boundary is { } before)
            {
                var point=RecoveryEvent.LastLocalBefore(LocalCaptureStore.OpenProfile(DesktopTestBuild.Profile).List(),before);
                if(point?.CapturedAt is not { } saved || now-saved>TimeSpan.FromHours(policy.MaxAgeHours))
                {
                    Acknowledge();
                    Boundary=null;
                }
            }
            Requested=Boundary!=null || signIn && policy.ReviewEverySignIn;
            if(!handedOff) Store("Protection",0);
            if(signIn && !Requested && !handedOff && policy.Enabled && policy.ProtectAfterExit &&
                ProtectionHost.Start()) { Store("Studio",0); return true; }
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { }
        Arm();
        return false;
    }
}
#endif