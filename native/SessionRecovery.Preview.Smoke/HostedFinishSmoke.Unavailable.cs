using System.Diagnostics;
using System.IO;
using System.Windows.Automation;

internal static partial class HostedFinishSmoke
{
    private static string MakeDisposableTarget(string name)
    {
        RequireDesktopLab();
        var folder=Directory.CreateTempSubdirectory("SRDisposableApp").FullName;
        foreach(var source in Directory.GetFiles(AppContext.BaseDirectory))
            File.Copy(source,Path.Combine(folder,Path.GetFileName(source)),false);
        return Path.Combine(folder,name);
    }

    private static void CheckMissing(Process app,Func<string,AutomationElement?> find,Action<string> click,
        Action noLaunch,string path)
    {
        RequireDesktopLab();
        var saved=path+".offline";
        Require(Path.GetFileName(path)=="SRDesktopFixture.exe" && Path.GetDirectoryName(path) is { } folder &&
            Path.GetFileName(folder).StartsWith("SRDisposableApp",StringComparison.Ordinal) &&
            Path.GetFullPath(folder).StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase),"Unexpected fixture.");
        Require(find("LocalRestoreChoices")!.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.NameProperty,path,PropertyConditionFlags.IgnoreCase))!=null,"Wrong target.");
        File.Move(path,saved,false);
        try
        {
            Require(!File.Exists(path),"Expected missing fixture.");
            click("LocalRestoreNext");
            int diagnostic=0;
            Until(app,"missing item identified",()=>{
                var status=find("LocalRestoreStatus")?.Current.Name??"";
                int code=Enumerable.Range(11,7).FirstOrDefault(n=>status.Contains("[R"+n+"]"));
                if(code==0) code=status.Contains("Nothing")?2:status.Contains("Review every")?3:status.Contains("Verifying")?4:
                    status.Contains("selected")?5:status.Length==0?6:1;
                if(code!=diagnostic) Console.WriteLine("W02 BlockedStatus "+(diagnostic=code));
                return code==11 && find("LocalRestoreChoices")?.FindAll(TreeScope.Descendants,
                    Condition.TrueCondition).Cast<AutomationElement>().Any(node=>node.Current.Name.Contains("[R11]"))==true;
            });
            Require(find("LocalRestoreNext") is {Current.IsEnabled:false},"Blocked target retained.");
            noLaunch();
        }
        finally { File.Move(saved,path,false); }
        Console.WriteLine("W02 MissingTarget 1");
        using var busy=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        try
        {
            using var probe=File.OpenRead(path);
            throw new InvalidOperationException("Exclusive test lock was ineffective.");
        }
        catch(IOException ex) when((ex.HResult & 65535)==32) { }
        var choice=find("LocalRestoreChoices")!.FindAll(TreeScope.Descendants,Condition.TrueCondition)
            .Cast<AutomationElement>().First(x=>x.TryGetCurrentPattern(SelectionItemPattern.Pattern,out _));
        ((SelectionItemPattern)choice.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        click("LocalRestoreNext");
        Until(app,"busy app",()=>find("LocalRestoreStatus")?.Current.Name.Contains("[R13]")==true);
        noLaunch();
        Console.WriteLine("W02 BusyTarget 1");
    }
}
