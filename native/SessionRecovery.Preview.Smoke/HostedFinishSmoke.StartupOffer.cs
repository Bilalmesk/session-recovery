using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Windows.Automation;
using Microsoft.Win32;
using SessionRecovery.Core;

internal static partial class HostedFinishSmoke
{
    internal static void VerifyStartupOffer(int pid)
    {
        using var app=Process.GetProcessById(pid);
        string scenario=StartupOfferLab.RequireScope("smoke");
        var seed=StartupOfferLab.ReadSeed(scenario);
        bool ar=scenario.EndsWith("Ar",StringComparison.Ordinal), damaged=scenario=="DamagedAr";
        string L(string en,string arabic)=>ar?arabic:en;
        RequireDesktopLab();
        Require(string.Equals(app.MainModule?.FileName,StartupOfferLab.Studio,StringComparison.OrdinalIgnoreCase) &&
            StartupOfferLab.SameAs(seed.Logon,StartupOfferLab.OwnLogon()) &&
            StartupOfferLab.SameAs(seed.Logon,StartupOfferLab.Observe(app)),"Wrong exact startup process/session.");
        Console.WriteLine("W02 StartupStudioLogonMatched 1");
        using(var key=Registry.CurrentUser.OpenSubKey(StartupOfferLab.RunKey))
            Require(string.Equals(key?.GetValue(StartupOfferLab.RunValue) as string,
                "\"" + StartupOfferLab.Studio + "\" --sign-in",StringComparison.OrdinalIgnoreCase),"Wrong startup fixture.");
        var store=LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest);
        foreach(var row in seed.Rows)StartupOfferLab.ReadBack(store,row);
        var current=store.List();
        Require(current.Count==seed.Rows.Length+(damaged?1:0) && (!damaged ||
            current.Single(r=>r.Id==seed.DamagedId).Status==LocalCaptureStatus.Unavailable),"Wrong seed rows.");
        long fence=seed.Logon.At.AddSeconds(-2).UtcTicks;
        long seenNow=DateTimeOffset.UtcNow.UtcTicks;
        var eligible=seed.Rows.Where(row=>!row.Imported && row.Ticks<fence &&
            seenNow-row.Ticks<=TimeSpan.FromHours(1).Ticks).OrderByDescending(row=>row.Ticks).ToArray();
        Require(seed.Rows.Single(r=>r.Label=="I").Imported && seed.Rows.Single(r=>r.Label=="I").Ticks<fence &&
            seed.Rows.Single(r=>r.Label=="F").Ticks==fence && seed.Rows.Single(r=>r.Label=="P").Ticks>seed.Logon.Ticks &&
            seenNow-seed.Rows.Single(r=>r.Label=="O").Ticks>TimeSpan.FromHours(1).Ticks &&
            (damaged?eligible.Length==0:eligible.Select(r=>r.Label).SequenceEqual(new[]{"A","B"}) &&
                seed.Rows.Single(r=>r.Label=="I").Ticks>eligible[0].Ticks),
            "Wrong independent fixture selection.");
        Console.WriteLine("W02 StartupBoundaries 1");
        AutomationElement? root=null;
        Until(app,"owned startup root",()=>{
            app.Refresh();
            if(app.MainWindowHandle==0)return false;
            var element=AutomationElement.FromHandle(app.MainWindowHandle);
            if(element.Current.ProcessId!=app.Id)return false;
            root=element;
            return element.Current.NativeWindowHandle!=0;
        });
        var hwnd=(nint)root!.Current.NativeWindowHandle;
        bool Own(AutomationElement? element)=>element!=null && !app.HasExited &&
            element.Current.ProcessId==app.Id && GetWindowThreadProcessId(hwnd,out uint owner)!=0 && owner==app.Id;
        bool Visible(AutomationElement? element)=>Own(element) && !element!.Current.IsOffscreen &&
            !element.Current.BoundingRectangle.IsEmpty && element.Current.BoundingRectangle.Width>0 && element.Current.BoundingRectangle.Height>0;
        AutomationElement? Find(AutomationElement owner,string id,bool visible=true)
        {
            Require(Own(owner),"Wrong window owner.");
            var nodes=owner.FindAll(TreeScope.Descendants,new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty,app.Id),
                new PropertyCondition(AutomationElement.AutomationIdProperty,id))).Cast<AutomationElement>()
                .Where(n=>!visible || Visible(n)).ToArray();
            Require(nodes.Length<=1,"Ambiguous exact control.");
            return nodes.SingleOrDefault();
        }
        void Invoke(AutomationElement? element)
        {
            Require(Visible(element) && element!.Current.IsEnabled && element.TryGetCurrentPattern(InvokePattern.Pattern,out _),"Wrong owned action.");
            ((InvokePattern)element!.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        }
        string title=L("Recover an interrupted session","استعادة جلسة منقطعة");
        string review=L("Review","مراجعة"),skip=L("Skip","تخطي");
        string unavailable=L("Could not open the exact previous workspace. Choose a capture manually. [D04]",
            "تعذر فتح مساحة العمل السابقة المحددة. اختر لقطة يدوياً. [D04]");
        string empty=L("No verified previous workspace is available. Choose a capture manually. [D04]",
            "لا تتوفر مساحة عمل سابقة تم التحقق منها. اختر لقطة يدوياً. [D04]");
        string PromptText(StartupOfferLab.Row selection)
        {
            // The Studio formats the date with the UI thread's current culture.
            // Its prompt shows minutes, while the exact protected digest/UTC
            // and uniquely associated target are independently verified.
            var at=new DateTimeOffset(selection.Ticks,TimeSpan.Zero).ToLocalTime();
            return L($"Review the workspace saved at {at.ToString("g",CultureInfo.CurrentCulture)}? Nothing opens during review.",
                $"هل تريد مراجعة مساحة العمل المحفوظة في {at.ToString("g",CultureInfo.CurrentCulture)}؟");
        }
        AutomationElement? Prompt(string name)
        {
            var dialog=Find(root!,"RecoveryOffer");
            if(!Visible(dialog))return null;
            bool Named(AutomationElement n,string text)=>n.Current.Name==text ||
                n.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.NameProperty,text))
                    .Cast<AutomationElement>().Any(Visible);
            if(!Named(dialog!,title))return null;
            var primary=Find(dialog!,"PrimaryButton");
            var close=Find(dialog!,"CloseButton");
            if(!Visible(primary) || !Visible(close) || primary!.Current.Name!=review || close!.Current.Name!=skip ||
                !primary.Current.IsEnabled || !close.Current.IsEnabled)return null;
            if(!damaged && !Named(dialog!,PromptText(eligible[0])))return null;
            return name==review?primary:close;
        }
        AutomationElement? Review()
        {
            var windows=AutomationElement.RootElement.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ProcessIdProperty,app.Id)).Cast<AutomationElement>()
                .Where(w=>Visible(w) && w.Current.NativeWindowHandle!=0 && w.Current.NativeWindowHandle!=hwnd &&
                    (Find(w,"LocalRestoreChoices",false)!=null || Find(w,"LocalRestoreBack",false)!=null ||
                    Find(w,"LocalRestoreStatus",false)!=null || w.Current.Name==L("Restore a session · Session Recovery","استعادة جلسة"))).ToArray();
            Require(windows.Length<=1,"Ambiguous owned review window.");
            if(windows.Length==0)return null;
            var window=windows[0];
            Require(GetWindowThreadProcessId((nint)window.Current.NativeWindowHandle,out uint owner)!=0 && owner==app.Id,
                "Wrong review window identity.");
            return window;
        }
        var initial=StartupOfferLab.Markers();
        Require(initial.Studio>=seed.Prior && initial.Protection==seed.ProtectionPrior && initial.Reviewed==0,
            "Unexpected predecision markers.");
        long armed=initial.Studio;
        Require(armed>seed.Prior && armed>=app.StartTime.ToUniversalTime().Ticks,"Studio did not arm its own marker.");
        void NoAck()=>Require(StartupOfferLab.Markers()==(armed,seed.ProtectionPrior,0L),"Marker acknowledged before exact decision.");
        void NoDispatch()
        {
            StartupOfferLab.NoRestore();
            var launched=Process.GetProcessesByName("SRDesktopFixture");
            try { Require(launched.Length==0,"Unexpected fixture launch."); }
            finally {foreach(var process in launched)process.Dispose();}
        }
        void SettledWithoutReview(string message)
        {
            var timer=Stopwatch.StartNew();
            do
            {
                Require(Find(root!,"RecoveryOffer")==null && Review()==null &&
                    (message.Length==0 || Find(root!,"LocalCaptureStatus")?.Current.Name==message),"Unexpected review or status.");
                NoAck();NoDispatch();
                Thread.Sleep(75);
            }while(timer.ElapsedMilliseconds<750);
        }
        bool acknowledged=false;
        long acknowledgement=0;
        string? replacementBackup=null;
        var exact=damaged?null:eligible[0];
        if(damaged)
        {
            Until(app,"incomplete history manual guidance",()=>Find(root!,"LocalCaptureStatus")?.Current.Name==empty);
            SettledWithoutReview(empty);
            Console.WriteLine("W02 StartupDamaged 1");
        }
        else
        {
            Until(app,"localized owned startup prompt",()=>Prompt(review)!=null);
            Require(Review()==null,"Review opened before decision.");
            NoAck();NoDispatch();
            Console.WriteLine("W02 StartupVisiblePrompt 1");
            if(scenario=="ReviewEn")
            {
                Invoke(Prompt(review));
                AutomationElement? window=null;
                Until(app,"exact choosing surface",()=>{
                    window=Review();
                    return window!=null && Find(window,"LocalRestoreChoices") is {Current.IsEnabled:true} choices &&
                        choices.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.NameProperty,
                            StartupOfferLab.Target(exact!.Label),PropertyConditionFlags.IgnoreCase)).Cast<AutomationElement>()
                            .Count(Visible)==1;
                });
                var list=Find(window!,"LocalRestoreChoices")!;
                var choices=list.FindAll(TreeScope.Descendants,Condition.TrueCondition).Cast<AutomationElement>()
                    .Where(n=>Visible(n) && n.TryGetCurrentPattern(SelectionItemPattern.Pattern,out _)).ToArray();
                Require(choices.Length==1 && !((SelectionItemPattern)choices[0].GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected &&
                    Find(window!,"LocalRestoreNext") is {Current.IsEnabled:false} &&
                    Find(window!,"LocalRestoreOpen",false) is {Current.IsEnabled:false},"Restore selection/consent was not empty.");
                Until(app,"reviewed marker after choosing",()=>{
                    var marks=StartupOfferLab.Markers();
                    return marks.Studio==armed && marks.Protection==seed.ProtectionPrior &&
                        marks.Reviewed>=app.StartTime.ToUniversalTime().Ticks && marks.Reviewed<=armed;
                });
                acknowledgement=StartupOfferLab.Markers().Reviewed; acknowledged=true;NoDispatch();
                // Continue only to the ordinary restore confirmation, never its
                // actual consent toggle or launch. Back cancels the review.
                ((SelectionItemPattern)choices[0].GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                Until(app,"owned selection",()=>Find(window!,"LocalRestoreNext") is {Current.IsEnabled:true});
                Invoke(Find(window!,"LocalRestoreNext"));
                Until(app,"separate unchecked confirmation",()=>Find(window!,"LocalRestoreConsentCheck") is {Current.IsEnabled:true} check &&
                    ((TogglePattern)check.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState==ToggleState.Off &&
                    Find(window!,"LocalRestoreOpen",false) is {Current.IsEnabled:false});
                var items=Find(window!,"LocalRestoreExactItems");
                Require(items!=null && items.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.NameProperty,
                    StartupOfferLab.Target(exact!.Label),PropertyConditionFlags.IgnoreCase)).Cast<AutomationElement>().Count(Visible)==1,
                    "Wrong exact confirmation item.");
                NoDispatch();
                Invoke(Find(window!,"LocalRestoreBack"));
                Until(app,"returned to selection",()=>Find(window!,"LocalRestoreChoices") is {Current.IsEnabled:true});
                Invoke(Find(window!,"LocalRestoreBack"));
                Until(app,"review closed",()=>Review()==null);
                Console.WriteLine("W02 StartupReviewed 1");
            }
            else if(scenario=="SkipAr")
            {
                Invoke(Prompt(skip));
                Until(app,"explicit skip acknowledged",()=>Find(root!,"RecoveryOffer")==null &&
                    StartupOfferLab.Markers().Reviewed>=app.StartTime.ToUniversalTime().Ticks);
                var marks=StartupOfferLab.Markers();
                Require(marks.Studio==armed && marks.Protection==seed.ProtectionPrior && marks.Reviewed<=armed && Review()==null,
                    "Wrong explicit skip.");
                acknowledgement=StartupOfferLab.Markers().Reviewed; acknowledged=true;
                var settled=Stopwatch.StartNew();
                do
                {
                    Require(Find(root!,"RecoveryOffer")==null && Review()==null &&
                        StartupOfferLab.Markers()==(armed,seed.ProtectionPrior,acknowledgement),"Skip opened a delayed review or rewrote its marker.");
                    NoDispatch();Thread.Sleep(75);
                }while(settled.ElapsedMilliseconds<750);
                Console.WriteLine("W02 StartupSkipped 1");
            }
            else if(scenario is "ReplaceEn" or "RemoveAr")
            {
                var fallback=eligible[1];
                StartupOfferLab.ReadBack(store,exact!);StartupOfferLab.ReadBack(store,fallback);
                string file=StartupOfferLab.CaptureFile(exact!.Id);
                if(scenario=="ReplaceEn")
                {
                    using var held=store.CreateCheckpointWriteLease().TryAcquire()??throw new IOException();
                    string stage=Path.Combine(StartupOfferLab.Root,"replacement.srse");
                    replacementBackup=Path.Combine(StartupOfferLab.Root,"original.srse");
                    Require(!File.Exists(stage) && !File.Exists(replacementBackup),"Unexpected replacement evidence.");
                    File.Copy(StartupOfferLab.CaptureFile(fallback.Id),stage,false);
                    Require(StartupOfferLab.Digest(stage)==fallback.Digest,"Wrong replacement bytes.");
                    File.Replace(stage,file,replacementBackup);
                    Require(StartupOfferLab.Digest(replacementBackup)==exact.Digest && StartupOfferLab.Digest(file)==fallback.Digest,
                        "Synthetic replacement did not change only bound record.");
                    bool rejected=false;
                    try{_=store.Read(exact.Id,exact.Digest);}catch(IOException){rejected=true;}
                    Require(rejected,"Changed protected record remained readable.");
                }
                else
                {
                    store.MoveHistoryItem(exact.Id,exact.Digest,false);
                    Require(!File.Exists(file) && store.Read(exact.Id,exact.Digest)==null &&
                        StartupOfferLab.Digest(Path.Combine(StartupOfferLab.Records,"Archive",Path.GetFileName(file)))==exact.Digest &&
                        store.RecentArchived(default).Any(r=>r.Id==exact.Id && r.SourceSha256==exact.Digest),"Wrong synthetic archived record.");
                }
                StartupOfferLab.ReadBack(store,fallback);
                Require(Prompt(review)!=null,"Visible prompt was replaced before explicit Review.");
                NoAck();NoDispatch();
                Console.WriteLine("W02 StartupChangedWhileVisible 1");
                Invoke(Prompt(review));
                Until(app,"exact review rejected",()=>Find(root!,"LocalCaptureStatus")?.Current.Name==unavailable);
                SettledWithoutReview(unavailable);
                Console.WriteLine("W02 StartupRejected 1");
            }
            else
            {
                Require(scenario=="CloseEn" && Prompt(review)!=null,"Wrong teardown state.");
                // No logical Skip, Escape, forced termination, or broadcast input.
                Console.WriteLine("W02 StartupOwnerClosing 1");
            }
        }
        NoDispatch();
        var beforeClose=StartupOfferLab.Markers();
        Require(beforeClose.Studio==armed && beforeClose.Protection==seed.ProtectionPrior &&
            beforeClose.Reviewed==acknowledgement && (acknowledged?beforeClose.Reviewed>=app.StartTime.ToUniversalTime().Ticks &&
            beforeClose.Reviewed<=armed:beforeClose.Reviewed==0),"Wrong decision marker.");
        using var exit=ObserveExit(app);
        app.Refresh();
        Require(app.MainWindowHandle==hwnd && GetWindowThreadProcessId(hwnd,out uint closingOwner)!=0 && closingOwner==app.Id &&
            app.CloseMainWindow(),"Could not close exact startup owner.");
        VerifyExit(exit,15000,"Startup owner");
        var latestEvents=RecoveryEvent.Recent();
        Require(latestEvents!=null && !latestEvents.Any(e=>e.Code is 41 or 6008 or 1001 or 6006 or 1074 &&
            e.Time.UtcTicks>=seed.Prior),"A real system event superseded the seeded marker.");
        var ended=StartupOfferLab.Markers();
        Require(ended.Studio==(acknowledged?0:seed.Prior) && ended.Protection==seed.ProtectionPrior &&
            ended.Reviewed==beforeClose.Reviewed,"Graceful cleanup lost interruption evidence.");
        if(scenario=="CloseEn")Console.WriteLine("W02 StartupOwnerClosed 1");
        Console.WriteLine("W02 StartupEventsStable 1");
        if(replacementBackup!=null)
        {
            using var held=store.CreateCheckpointWriteLease().TryAcquire()??throw new IOException();
            Require(StartupOfferLab.Digest(replacementBackup)==exact!.Digest &&
                StartupOfferLab.Digest(StartupOfferLab.CaptureFile(exact.Id))==eligible[1].Digest,"Wrong preserved replacement evidence.");
            File.Replace(replacementBackup,StartupOfferLab.CaptureFile(exact.Id),Path.Combine(StartupOfferLab.Root,"rejected.srse"));
            StartupOfferLab.ReadBack(store,exact);
        }
        NoDispatch();
        Console.WriteLine("W02 StartupMarkerRetained 1");
        Console.WriteLine("W02 StartupNoLaunch 1");
    }
}
