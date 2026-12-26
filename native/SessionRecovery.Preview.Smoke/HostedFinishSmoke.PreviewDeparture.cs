using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using SessionRecovery.Core;

internal static partial class HostedFinishSmoke
{
    private static int PreviewLanguage()
    {
        RequireDesktopLab();
        Require(Regex.IsMatch(Environment.UserName, "^srLab[0-9a-f]{8}$",RegexOptions.CultureInvariant),
            "Expected the exact disposable account name.");
        string target=File.ReadAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "StudioBrowserFixture","target.txt")).Trim();
        return (Environment.GetEnvironmentVariable("SR_LAB_PREVIEW_DEPARTURE"),target) switch
        {
            ("en","StudioPreviewDepartureEn") => 1, ("ar","StudioPreviewDepartureAr") => 2,
            _ => throw new InvalidOperationException("Expected an exact disposable preview-departure scenario.")
        };
    }

    // The factory value is off. Seed only the intentionally enabled preview
    // preference and locale, in an empty standard-user profile, before Studio
    // reads its first baseline. Never capture a thumbnail or modify sign-in.
    internal static void SeedPreviewDeparture()
    {
        int language=PreviewLanguage();
        var store=LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest);
        var settings=DesktopPreferenceStore.ForCurrentUser();
        using var held=store.CreateCheckpointWriteLease().TryAcquire() ?? throw new IOException("Preference lease busy.");
        var fresh=settings.Read();
        Require(fresh.Revision==0 && fresh.Language==0 && !fresh.Protection.Thumbnails && store.List().Count==0 &&
            JsonSerializer.Serialize(fresh)==JsonSerializer.Serialize(DesktopPreferences.Fresh()),"Expected fresh protected defaults.");
        settings.Write(fresh.Edit(fresh.Theme,null,null) with {Language=language,Protection=fresh.Protection with {Thumbnails=true}});
        var actual=settings.Read();
        Require(actual.Revision==1 && actual.Language==language && actual.Protection.Thumbnails &&
            !actual.Protection.Enabled && !actual.Protection.ProtectAfterExit && !actual.Protection.Tray &&
            !actual.Protection.CloseToTray && !actual.Protection.CaptureHotkey && !actual.Protection.AutomaticUpdates,
            "Unexpected preview seed.");
        Console.WriteLine("W02 PreviewSeed 1");
    }

    private static void PreviewDepartureParity(Process app,AutomationElement root)
    {
        int language=PreviewLanguage();
        bool ar=language==2;
        string L(string en,string arabic)=>ar?arabic:en;
        var settings=DesktopPreferenceStore.ForCurrentUser();
        var store=LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest);
        var data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Bilalmesk","Session Recovery Studio 5.3 Data");
        var preferences=Path.Combine(data,"Preferences");
        var preserved=new Dictionary<int,string>();
        string title=L("Save changes to window previews?","حفظ تغييرات معاينات النوافذ؟");
        string save=L("Save changes","حفظ التغييرات");
        string discard=L("Discard changes","تجاهل التغييرات");
        string keep=L("Keep editing","متابعة التحرير");
        string editor=L("Protection and recovery","الحماية والاستعادة");
        string busy=L("Could not confirm the save. Your edits remain; check settings and retry. [B01]",
            "تعذر تأكيد الحفظ. تعديلاتك باقية؛ تحقق من الإعدادات وحاول مجدداً. [B01]");
        string stale=L("Settings changed elsewhere. Discard these edits and reopen Protection to see the latest settings. [B01]",
            "تغيّرت الإعدادات في مكان آخر. تجاهل هذه التعديلات وأعد فتح الحماية للاطلاع على أحدث الإعدادات. [B01]");

        Require(root.Current.ProcessId==app.Id && root.Current.NativeWindowHandle!=0,"Wrong Studio root.");
        var hwnd=(nint)root.Current.NativeWindowHandle;
        Require(hwnd==app.MainWindowHandle && GetWindowThreadProcessId(hwnd,out var pid)!=0 && pid==app.Id,"Changed Studio identity.");
        if(root.TryGetCurrentPattern(WindowPattern.Pattern,out var window) && window is WindowPattern windowPattern &&
            windowPattern.Current.CanMaximize && windowPattern.Current.WindowVisualState!=WindowVisualState.Maximized)
            windowPattern.SetWindowVisualState(WindowVisualState.Maximized);
        bool Visible(AutomationElement element)
        {
            if(element.Current.ProcessId!=app.Id || element.Current.IsOffscreen) return false;
            var b=element.Current.BoundingRectangle;
            var w=root.Current.BoundingRectangle;
            return !b.IsEmpty && b.Width>0 && b.Height>0 && w.Contains(b);
        }
        AutomationElement? Unique(Condition condition,bool visible=true)
        {
            Require(!app.HasExited && GetWindowThreadProcessId(hwnd,out var owner)!=0 && owner==app.Id,"Lost owned Studio.");
            var matches=root.FindAll(TreeScope.Descendants,new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty,app.Id),condition)).Cast<AutomationElement>()
                .Where(item=>!visible || Visible(item)).ToArray();
            Require(matches.Length<=1,"Ambiguous owned control.");
            return matches.SingleOrDefault();
        }
        AutomationElement? ById(string id,bool visible=true)=>Unique(new PropertyCondition(AutomationElement.AutomationIdProperty,id),visible);
        AutomationElement? Named(string text,ControlType type)=>Unique(new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty,text),new PropertyCondition(AutomationElement.ControlTypeProperty,type)));
        bool Ready(AutomationElement? item)=>item is {Current.IsEnabled:true} && Visible(item);
        bool PromptVisible()=>Named(save,ControlType.Button)!=null || Named(discard,ControlType.Button)!=null ||
            Named(keep,ControlType.Button)!=null;
        bool EditorVisible()=>ById("StudioPageTitle")?.Current.Name==editor;
        bool ProtectionSelected()
        {
            var nav=ById("DesktopNavProtection");
            return Ready(nav) && nav!.TryGetCurrentPattern(SelectionItemPattern.Pattern,out var pattern) &&
                pattern is SelectionItemPattern selection && selection.Current.IsSelected;
        }
        void Invoke(AutomationElement element)
        {
            if(!Ready(element) || !element.TryGetCurrentPattern(InvokePattern.Pattern,out var action) || action is not InvokePattern invoke)
                throw new InvalidOperationException("Owned action unavailable.");
            invoke.Invoke();
        }
        void Nav(string key,bool initial=false)
        {
            string id=key=="Dashboard"?"CaptureDestination":"DesktopNav"+key;
            AutomationElement? item=null;
            Until(app,"owned sidebar destination",()=>Ready(item=ById(id)));
            if(item==null || !Ready(item) || item.Current.ProcessId!=app.Id || item.Current.AutomationId!=id ||
                GetWindowThreadProcessId(hwnd,out var owner)==0 || owner!=app.Id)
                throw new InvalidOperationException("Owned sidebar action unavailable.");
            if(initial) Console.WriteLine("W02 PreviewInitialSidebar 1");
            // WinUI 3 in WinAppSDK 2.7.2 intentionally exposes SelectionItem,
            // not InvokePattern. Select activates OnNavigationViewItemInvoked.
            if(!item.TryGetCurrentPattern(SelectionItemPattern.Pattern,out var pattern) || pattern is not SelectionItemPattern selection)
                throw new InvalidOperationException("Sidebar selection activation unavailable.");
            if(initial) Console.WriteLine("W02 PreviewInitialPattern 1");
            Require(Ready(item) && item.Current.ProcessId==app.Id && item.Current.AutomationId==id &&
                ById(id)?.Equals(item)==true && GetWindowThreadProcessId(hwnd,out owner)!=0 && owner==app.Id,
                "Sidebar action identity changed.");
            selection.Select();
            if(initial) Console.WriteLine("W02 PreviewInitialActivate 1");
        }
        bool Route(string key)
        {
            var expected=key switch { "Dashboard"=>L("Dashboard","لوحة التحكم"),"Snapshots"=>L("Snapshots","اللقطات"),
                "Workspaces"=>L("Workspaces","مساحات العمل"),_=>throw new InvalidOperationException() };
            var nav=ById(key=="Dashboard"?"CaptureDestination":"DesktopNav"+key);
            return !EditorVisible() && !PromptVisible() && ById("DesktopPageTitle")?.Current.Name==expected &&
                nav!=null && nav.TryGetCurrentPattern(SelectionItemPattern.Pattern,out var p) && ((SelectionItemPattern)p).Current.IsSelected;
        }
        void WaitRoute(string key,bool rejectPrompt=false)
        {
            Until(app,"exact destination",()=>{
                if(rejectPrompt) Require(!PromptVisible(),"Unexpected departure confirmation.");
                return Route(key);
            });
        }
        bool PreviewIs(bool on)
        {
            var option=ById("Thumbnails",visible:false);
            return option!=null && option.Current.IsEnabled && option.TryGetCurrentPattern(TogglePattern.Pattern,out var t) &&
                ((TogglePattern)t).Current.ToggleState==(on?ToggleState.On:ToggleState.Off);
        }
        AutomationElement Focus(AutomationElement control)
        {
            Require(control.Current.ProcessId==app.Id && control.Current.IsEnabled && control.Current.IsKeyboardFocusable,"Expected owned focusable control.");
            if(control.Current.IsOffscreen && control.TryGetCurrentPattern(ScrollItemPattern.Pattern,out var scroll))
                ((ScrollItemPattern)scroll).ScrollIntoView();
            control.SetFocus();
            Until(app,"actual keyboard focus",()=>Visible(control) && control.Current.HasKeyboardFocus);
            Require(control.Current.ProcessId==app.Id && control.Current.HasKeyboardFocus,"Keyboard focus changed.");
            return control;
        }
        void ChangePreview(bool target)
        {
            Require(EditorVisible() && !PromptVisible() && PreviewIs(!target),"Expected opposite preview value.");
            var control=Focus(ById("Thumbnails",visible:false)!);
            Require(control.Current.HasKeyboardFocus && PreviewIs(!target),"Checkbox no longer focused.");
            OwnedPreviewKeyboard.PostSpace(hwnd,app.Id,control);
            Until(app,"keyboard preview toggle",()=>PreviewIs(target) && EditorVisible() && !PromptVisible());
        }
        void Escape(AutomationElement control)
        {
            var focused=Focus(control);
            Require(focused.Current.HasKeyboardFocus,"Escape focus changed.");
            OwnedPreviewKeyboard.PostEscape(hwnd,app.Id,focused);
        }
        void OpenEditor(bool saved,bool initial=false)
        {
            Nav("Protection",initial);
            Until(app,"view current protected preview preference",()=>EditorVisible() && ProtectionSelected() && !PromptVisible() && PreviewIs(saved));
            if(initial) Console.WriteLine("W02 PreviewInitialEditor 1");
        }
        AutomationElement? PromptButton(string choice)
        {
            var buttons=new[]{Named(save,ControlType.Button),Named(discard,ControlType.Button),Named(keep,ControlType.Button)};
            if(!buttons.All(Ready)) return null;
            // WinUI may expose the title as the modal's name or as a text
            // child. All exact choice buttons must belong to that same
            // owned, visible subtree, never the inline editor behind it.
            for(var modal=TreeWalker.ControlViewWalker.GetParent(buttons[0]!);
                modal!=null && !modal.Equals(root);modal=TreeWalker.ControlViewWalker.GetParent(modal))
            {
                if(!Visible(modal)) continue;
                var hasTitle=modal.Current.Name==title || modal.FindAll(TreeScope.Descendants,new PropertyCondition(
                    AutomationElement.NameProperty,title)).Cast<AutomationElement>().Any(Visible);
                if(!hasTitle)continue;
                bool OwnsChoice(AutomationElement button)=>
                    modal.FindAll(TreeScope.Descendants,new AndCondition(
                        new PropertyCondition(AutomationElement.NameProperty,button.Current.Name),
                        new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button)))
                    .Cast<AutomationElement>().Any(row=>Visible(row)&&row.Equals(button));
                if(buttons.All(button=>OwnsChoice(button!)))
                    return buttons.Single(button=>button!.Current.Name==choice);
            }
            return null;
        }
        void AwaitPrompt()
        {
            Until(app,"localized owned departure dialog",()=>PromptButton(save)!=null);
            Require(PromptButton(save)!.Current.Name!=L("Save","حفظ"),"Ambiguous modal action.");
        }
        void Decision(string choice)
        {
            AwaitPrompt();
            Invoke(PromptButton(choice) ?? throw new InvalidOperationException("Lost exact modal."));
        }
        void AwaitEditor(bool value,string? hint=null)
        {
            Until(app,"edited value kept without navigation",()=>EditorVisible() && ProtectionSelected() && !PromptVisible() && PreviewIs(value) &&
                (hint==null || ById("StudioPageHint")?.Current.Name==hint));
        }
        void VerifyRevision(int rev,bool previews,int palette=0)
        {
            var actual=settings.Read();
            var expected=DesktopPreferences.Fresh() with {Revision=rev,Language=language,Palette=palette,
                Protection=DesktopPreferences.Fresh().Protection with {Thumbnails=previews}};
            Require(JsonSerializer.Serialize(actual)==JsonSerializer.Serialize(expected),"Unexpected preference revision or unrelated state.");
            var files=Directory.GetFiles(preferences,"preferences-*.srp");
            Require(files.Length==rev,"Unexpected protected preference count.");
            for(int i=1;i<=rev;i++)
            {
                string path=Path.Combine(preferences,FormattableString.Invariant($"preferences-{i:D4}.srp"));
                var file=new FileInfo(path);
                Require(file.Exists && file.Length>0 && !file.Attributes.HasFlag(FileAttributes.ReparsePoint),"Invalid protected preference evidence.");
                string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
                if(preserved.TryGetValue(i,out var old)) Require(hash==old,"Protected preference changed.");
                else preserved.Add(i,hash);
            }
        }
        void StableEditor(bool value,int rev,bool saved,int palette=0,string? hint=null)
        {
            var timer=Stopwatch.StartNew();
            do
            {
                Require(EditorVisible() && ProtectionSelected() && !PromptVisible() && PreviewIs(value) &&
                    (hint==null || ById("StudioPageHint")?.Current.Name==hint),"Editor or warning did not remain visible.");
                VerifyRevision(rev,saved,palette);
                Thread.Sleep(75);
            }while(timer.ElapsedMilliseconds<750);
        }
        void StableRoute(string key,int rev,bool saved,int palette=0)
        {
            var timer=Stopwatch.StartNew();
            do
            {
                Require(Route(key),"Unexpected post-close navigation.");
                VerifyRevision(rev,saved,palette);
                Thread.Sleep(75);
            }while(timer.ElapsedMilliseconds<750);
        }

        Console.WriteLine("W02 PreviewStep 1");
        WaitRoute("Dashboard"); VerifyRevision(1,true);
        Console.WriteLine("W02 PreviewBaseline 1");
        var bounds=root.Current.BoundingRectangle;
        Require(bounds.Width>=560 && bounds.Height>=480,"Insufficient owned display area.");
        Console.WriteLine("W02 PreviewDisplayReady 1");
        OpenEditor(true,initial:true);
        Console.WriteLine("W02 PreviewStep 2");
        ChangePreview(false); VerifyRevision(1,true);
        Nav("Snapshots");
        AwaitPrompt(); VerifyRevision(1,true);
        Console.WriteLine("W02 PreviewStep 3");
        Decision(keep);
        AwaitEditor(false); StableEditor(false,1,true);

        // Escape invokes the guard through the actual keyboard, then a second
        // Escape dismisses only the prompt. No stale navigation or save.
        Console.WriteLine("W02 PreviewStep 4");
        Escape(ById("Thumbnails",visible:false)!);
        AwaitPrompt(); VerifyRevision(1,true);
        Escape(PromptButton(keep) ?? throw new InvalidOperationException("Lost exact modal."));
        AwaitEditor(false); StableEditor(false,1,true);
        Console.WriteLine("W02 PreviewKeep 1");

        Console.WriteLine("W02 PreviewStep 5");
        Nav("Snapshots");
        Decision(save);
        WaitRoute("Snapshots"); StableRoute("Snapshots",2,false);
        Console.WriteLine("W02 PreviewSave 1");

        Console.WriteLine("W02 PreviewStep 6");
        OpenEditor(false);
        ChangePreview(true); VerifyRevision(2,false);
        var primary=Named(L("Save","حفظ"),ControlType.Button);
        Require(primary!=null && primary.Current.AutomationId=="PrimaryButton","Normal Save unavailable.");
        Invoke(primary!);
        WaitRoute("Snapshots"); StableRoute("Snapshots",3,true);

        OpenEditor(true); ChangePreview(false); VerifyRevision(3,true);
        Console.WriteLine("W02 PreviewStep 7");
        Nav("Workspaces"); Decision(discard);
        WaitRoute("Workspaces"); StableRoute("Workspaces",3,true);
        Console.WriteLine("W02 PreviewDiscard 1");

        OpenEditor(true);
        Console.WriteLine("W02 PreviewStep 8");
        Nav("Dashboard"); WaitRoute("Dashboard",rejectPrompt:true); StableRoute("Dashboard",3,true);
        Console.WriteLine("W02 PreviewNoChange 1");

        OpenEditor(true); ChangePreview(false); VerifyRevision(3,true);
        Console.WriteLine("W02 PreviewStep 9");
        ChangePreview(true); VerifyRevision(3,true);
        Nav("Snapshots"); WaitRoute("Snapshots",rejectPrompt:true); StableRoute("Snapshots",3,true);
        Console.WriteLine("W02 PreviewReverted 1");

        Console.WriteLine("W02 PreviewStep 10");
        OpenEditor(true); ChangePreview(false);
        using(var held=store.CreateCheckpointWriteLease().TryAcquire() ?? throw new IOException("Busy fixture lease unavailable."))
        {
            Nav("Workspaces"); Decision(save);
            AwaitEditor(false,busy); StableEditor(false,3,true,hint:busy);
        }
        Console.WriteLine("W02 PreviewBusy 1");

        Console.WriteLine("W02 PreviewStep 11");
        // Replace only an unrelated palette in the real append-only store,
        // using the real writer lease after the dirty editor captured rev3.
        using(var held=store.CreateCheckpointWriteLease().TryAcquire() ?? throw new IOException("Stale fixture lease unavailable."))
        {
            var current=settings.Read();
            Require(current.Revision==3 && current.Protection.Thumbnails,"Unexpected stale fixture baseline.");
            settings.Write(current.Edit(current.Theme,null,null) with {Palette=1});
        }
        VerifyRevision(4,true,1);
        Nav("Workspaces"); Decision(save);
        AwaitEditor(false,stale); StableEditor(false,4,true,1,stale);
        Nav("Workspaces"); Decision(discard);
        WaitRoute("Workspaces"); StableRoute("Workspaces",4,true,1);
        OpenEditor(true);
        Nav("Dashboard"); WaitRoute("Dashboard",rejectPrompt:true); StableRoute("Dashboard",4,true,1);
        Console.WriteLine("W02 PreviewStale 1");
        Require(store.List().Count==0,"Unexpected capture or thumbnail.");
        foreach(string path in new[]{Path.Combine(data,"Restore Requests"),Path.Combine(data,"Local Captures","Outcomes")})
            Require(!Directory.Exists(path) || !Directory.EnumerateFileSystemEntries(path).Any(),"Unexpected restore publication.");
        Console.WriteLine("W02 PreviewNoLaunch 1");
        Console.WriteLine("W02 PreviewDisplay 1");
    }
}
