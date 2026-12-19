using Microsoft.Playwright;
using SessionRecovery.Core;

if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || !OperatingSystem.IsWindows())
    return 2;
var root = Directory.CreateTempSubdirectory("StudioBrowserCheck").FullName;
var channel=args.Single();
Console.WriteLine($"Browser fixture {channel}");
bool firefox=channel=="firefox";
var (exe,relative)=channel switch
{
    "chrome"=>("chrome.exe",@"Google\Chrome\User Data"),
    "msedge"=>("msedge.exe",@"Microsoft\Edge\User Data"),
    "firefox"=>("firefox.exe",@"Mozilla\Firefox\Profiles\test.default"),
    "chromium"=>("chromium.exe",@"Chromium\User Data"),
    _=>throw new ArgumentException()
};
var image=Path.Combine(root,exe);
var profile=Path.Combine(root,relative);
Directory.CreateDirectory(profile);
var examples = new[]{"https://example.org/one","https://example.org/two"};
using var playwright = await Playwright.CreateAsync();
async Task<IBrowserContext> Start(string folder)
{
    var engine=firefox?playwright.Firefox:playwright.Chromium;
    var browser = await engine.LaunchPersistentContextAsync(folder,new(){
        Headless=false,Channel=channel is "chrome" or "msedge"?channel:null
    });
    await browser.RouteAsync("**/*",route=>route.FulfillAsync(new(){Status=200,ContentType="text/plain",Body="Studio fixture"}));
    return browser;
}
var started=DateTime.UtcNow;
string saved="";
await using(var before=await Start(profile))
{
    await before.Pages[0].GotoAsync(examples[0]);
    await (await before.NewPageAsync()).GotoAsync(examples[1]);
    for(int i=0;i<(firefox?35:10);i++)
    {
        await Task.Delay(1000);
        saved=BrowserProfiles.Collect(image,[],true,BrowserProfiles.Sessions(image,root),BrowserProfiles.ReadBounded);
        if(saved.Split('\n').Length==2) break;
    }
    Console.WriteLine(saved.Split('\n').Length==2?"Observed two tabs during live browser capture.":"Live file unavailable. Checking persistence after normal exit.");
}
if(saved.Split('\n').Length!=2)
{
    saved=BrowserProfiles.Collect(image,[],true,BrowserProfiles.Sessions(image,root,started),BrowserProfiles.ReadBounded);
    if(saved.Split('\n').Length!=2)
    {
        foreach(var path in BrowserProfiles.Sessions(image,root,started))
        {
            if(!File.Exists(path)) continue;
            if(firefox)
            {
                var parsed=FirefoxSessionReader.Read(BrowserProfiles.ReadBounded(path,FirefoxSessionReader.MaxFileBytes));
                Console.WriteLine($"Browser fixture result {parsed.Status} tabs={parsed.Tabs.Count}");
                continue;
            }
            var bytes=BrowserProfiles.ReadBounded(path,ChromiumSessionReader.MaxFileBytes);
            var result=ChromiumSessionReader.Read(bytes,channel=="msedge"?ChromiumSessionScope.EdgeRegularSessionService:ChromiumSessionScope.RegularSessionService);
            Console.WriteLine($"Browser fixture result {result.Status} tabs={result.Tabs.Count}");
            var commands=new List<byte>();
            for(int i=8;i+2<bytes.Length;i+=BitConverter.ToUInt16(bytes,i)+2) commands.Add(bytes[i+2]);
            Console.WriteLine("SNSS command types: "+string.Join(",",commands.Distinct()));
        }
        return 1;
    }
    Console.WriteLine("Observed two persisted tabs after normal exit.");
}
var snapshot = new AppContextData(null,false,2,saved,0);
var request = BrowserProfiles.Requests(image,snapshot).Single();
var urls=request.Skip(1).Where(v=>v!="-new-tab").ToArray();
if(!snapshot.Valid(image) || request[0]!=(firefox?"-new-window":"--new-window") || !urls.SequenceEqual(examples)) return 3;
await using(var after=await Start(Path.Combine(root,"replay")))
{
    foreach(var url in urls) await (await after.NewPageAsync()).GotoAsync(url);
    if(!after.Pages.Skip(1).Select(p=>p.Url).SequenceEqual(examples)) return 4;
    Console.WriteLine("Observed both restored pages in a second browser context using the native request and Playwright navigation.");
}
return 0;
