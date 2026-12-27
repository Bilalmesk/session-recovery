using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;
using SessionRecovery.Core;

// Only this existing friended test assembly writes synthetic dated local records.
// No changes to the production Save or DPAPI/store boundary.
[SupportedOSPlatform("windows")]
internal static class StartupOfferSeed
{
    internal static void Run()
    {
        string scenario=StartupOfferLab.RequireScope("contracts");
        Console.WriteLine("W02 StartupScope 1");
        StartupOfferLab.Logon logonProof;
        DateTimeOffset logon,now;
        var gate=StartupOfferLab.Gate.Process;
        try
        {
            logonProof=StartupOfferLab.OwnLogon(ref gate);
            gate=StartupOfferLab.Gate.Freshness;
            logon=logonProof.At;
            now=DateTimeOffset.UtcNow;
            StartupOfferLab.Check(logon.AddTicks(1)<=now && now-logon<TimeSpan.FromMinutes(30));
        }
        catch(Exception)
        {
            Console.WriteLine($"W02 StartupLogonFailure{gate} 0");
            Console.WriteLine("W02 StartupLogonAdmission 0");
            throw;
        }
        Console.WriteLine("W02 StartupLogonAdmission 1");
        var store=LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest);
        var settings=DesktopPreferenceStore.ForCurrentUser();
        StartupOfferLab.Check(!Directory.Exists(StartupOfferLab.Root) && !File.Exists(StartupOfferLab.Root) &&
            !Directory.Exists(StartupOfferLab.Data) && store.List().Count==0 && settings.Read().Revision==0);
        Directory.CreateDirectory(StartupOfferLab.Root);
        StartupOfferLab.Ordinary(StartupOfferLab.Root,true);
        bool damaged=scenario=="DamagedAr";
        var labels=StartupOfferLab.Labels.Where(x=>!damaged || x is not ("A" or "B")).ToArray();
        string source=Path.Combine(StartupOfferLab.LabRoot,"smoke");
        foreach(var label in labels)
        {
            string target=StartupOfferLab.Target(label), folder=Path.GetDirectoryName(target)!;
            Directory.CreateDirectory(folder);
            StartupOfferLab.Ordinary(folder,true);
            foreach(string file in Directory.EnumerateFiles(source))
            {
                StartupOfferLab.Ordinary(file,false);
                File.Copy(file,Path.Combine(folder,Path.GetFileName(file)),false);
            }
            StartupOfferLab.VerifyTarget(label);
        }
        LocalCaptureTarget[] Target(string label)=>[new(LocalCaptureTargetKind.Application,StartupOfferLab.Target(label))];
        var dates=new Dictionary<string,DateTimeOffset> {
            ["A"]=logon.AddMinutes(-8),["B"]=logon.AddMinutes(-12),["I"]=logon.AddMinutes(-4),
            ["F"]=logon.AddSeconds(-2),["P"]=logon.AddTicks(1),["O"]=now.AddHours(-2)
        };
        var rows=new List<StartupOfferLab.Row>();
        void Add(string label,LocalCaptureSnapshot saved)
        {
            var row=new StartupOfferLab.Row(label,saved.Id,saved.SourceSha256,saved.CapturedAt.UtcTicks,saved.Imported);
            StartupOfferLab.Check(saved.CapturedAt==dates[label] && saved.Imported==(label=="I"));
            StartupOfferLab.ReadBack(store,row);
            rows.Add(row);
        }
        using(var held=store.CreateCheckpointWriteLease().TryAcquire()??throw new IOException())
            foreach(string label in labels.Where(x=>x!="I"))
                Add(label,store.Save(Target(label),dates[label]));
        // The actual installed baseline import API marks the synthetic entry
        // Imported. No external kit, added rules, or code from the held import PR.
        var exchange=new LocalCaptureStore.Exchange(1,
            [new LocalCaptureStore.ExchangeEntry(dates["I"],Target("I"),null)],[],[]);
        StartupOfferLab.Check(store.ImportKit(new KitReview(exchange),addRules:false,CancellationToken.None)==1);
        var imported=store.List().Single(x=>x.Imported);
        Add("I",store.Read(imported.Id,imported.SourceSha256)??throw new InvalidDataException());
        Guid damagedId=Guid.Empty;
        if(damaged)
        {
            damagedId=Guid.NewGuid();
            using var held=store.CreateCheckpointWriteLease().TryAcquire()??throw new IOException();
            using var corrupt=new FileStream(StartupOfferLab.CaptureFile(damagedId),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            corrupt.Write([0,1,2]);corrupt.Flush(true);
        }
        var listing=store.List();
        StartupOfferLab.Check(listing.Count==rows.Count+(damaged?1:0) &&
            (!damaged || listing.Single(x=>x.Id==damagedId).Status==LocalCaptureStatus.Unavailable));
        // Keep the imported preference revision; only the explicit recovery
        // fixture policy differs from fresh defaults. No automatic capture.
        using(var held=store.CreateCheckpointWriteLease().TryAcquire()??throw new IOException())
        {
            var fresh=settings.Read();
            StartupOfferLab.Check(fresh.Revision==1 && fresh.Items.Count==0 && !fresh.Protection.Enabled);
            settings.Write(fresh.Edit(fresh.Theme,null,null) with {
                Language=scenario.EndsWith("Ar",StringComparison.Ordinal)?2:1,
                Protection=fresh.Protection with { ReviewEverySignIn=true,CrashPrompt=true,MaxAgeHours=1,OfferLatest=false }
            });
        }
        var policy=settings.Read().Protection;
        StartupOfferLab.Check(policy.ReviewEverySignIn && policy.CrashPrompt && policy.MaxAgeHours==1 && !policy.OfferLatest &&
            !policy.Enabled && !policy.ProtectAfterExit && !policy.Tray && !policy.CloseToTray && !policy.CaptureHotkey &&
            !policy.AutomaticUpdates && !policy.BeforeRestore && !policy.Thumbnails);
        var recent=RecoveryEvent.Recent();
        long prior=DateTimeOffset.UtcNow.UtcTicks;
        StartupOfferLab.Check(recent!=null && !recent.Any(e=>e.Code is 41 or 6008 or 1001 or 6006 or 1074 && e.Time.UtcTicks>=prior));
        Console.WriteLine("W02 StartupEventsBounded 1");
        long studio=scenario is "SkipAr" or "CloseEn"?0:scenario=="RemoveAr"?prior-1:prior;
        long protection=scenario is "SkipAr" or "CloseEn" or "RemoveAr"?prior:0;
        using(var key=Registry.CurrentUser.CreateSubKey(StartupOfferLab.Recovery))
        {
            StartupOfferLab.Check(key.GetValueNames().Length==0);
            key.SetValue("Studio",studio,RegistryValueKind.QWord);
            key.SetValue("Protection",protection,RegistryValueKind.QWord);
            key.SetValue("Reviewed",0L,RegistryValueKind.QWord);
            key.Flush();
        }
        StartupOfferLab.Check(StartupOfferLab.Markers()==(studio,protection,0L));
        using(var receipt=new FileStream(StartupOfferLab.ReceiptPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(receipt,new StartupOfferLab.Seed(scenario,logonProof,prior,studio,protection,rows.ToArray(),damagedId));
            receipt.Flush(true);
        }
        StartupOfferLab.NoRestore();
        Console.WriteLine("W02 StartupSeed 1");
    }
}
