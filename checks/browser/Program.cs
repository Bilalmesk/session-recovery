using Microsoft.Playwright;
using SessionRecovery.Core;

if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || !OperatingSystem.IsWindows())
    return 2;
if(LiveTabs.IsConnector(args)) { await LiveTabs.RunAsync(args[0]); return 0; }
var root = Directory.CreateTempSubdirectory("StudioBrowserCheck").FullName;
var channel=args.Single();
Console.WriteLine($"Browser fixture {channel}");
bool brave=channel=="brave";
var connector=Path.GetFullPath("connector");
string extensionId="";
if(brave)
{
    var fixture=Directory.CreateDirectory(Path.Combine(root,"connector")).FullName;
    foreach(var file in Directory.GetFiles(connector)) File.Copy(file,Path.Combine(fixture,Path.GetFileName(file)));
    connector=fixture;
    var name=Path.Combine(fixture,"manifest.json");
    var manifest=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(name))!;
    using var key=System.Security.Cryptography.RSA.Create(2048);
    var publicKey=key.ExportSubjectPublicKeyInfo();
    manifest["key"]=Convert.ToBase64String(publicKey);
    File.WriteAllText(name,manifest.ToJsonString());
    extensionId=new string(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(publicKey))[..32].Select(ch=>(char)('a'+Convert.ToInt32(ch.ToString(),16))).ToArray());
}
bool firefox=channel=="firefox";
var (exe,relative)=channel switch
{
    "brave"=>("brave.exe",@"BraveSoftware\Brave-Browser\User Data"),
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
        Headless=false,
        ExecutablePath=brave?Environment.GetEnvironmentVariable("BRAVE_TEST_BINARY"):null,
        Args=brave?new[]{"--disable-extensions-except="+connector,"--load-extension="+connector}:null,
        Channel=channel is "chrome" or "msedge"?channel:null
    });
    await browser.RouteAsync("https://example.org/**",route=>route.FulfillAsync(new(){Status=200,ContentType="text/plain",Body="Studio fixture"}));
    return browser;
}
var started=DateTime.UtcNow;
string saved="";
await using(var before=await Start(profile))
{
    await before.Pages[0].GotoAsync(examples[0]);
    await (await before.NewPageAsync()).GotoAsync(examples[1]);
    if(brave)
    {
        var pair=await before.NewPageAsync();
        await pair.GotoAsync("chrome-extension://"+extensionId+"/pair.html");
        if(await pair.Locator("#identifier").InputValueAsync()!=extensionId) return 6;
        LiveTabs.Pair(extensionId);
        try
        {
            await pair.Locator("#pair").ClickAsync();
            for(int attempt=0;attempt<15;attempt++)
            {
                await Task.Delay(1000);
                saved=LiveTabs.TryRead(image,[],true)??"";
                if(saved.Split('\n').Length==2) break;
            }
            Console.WriteLine("Live connector state "+await pair.Locator("#state").TextContentAsync());
            if(saved.Split('\n').Length!=2 || before.Pages.Count<2) return 7;
            if(LiveTabs.TryRead(image,["example.org"],true)!="") return 8;
            Console.WriteLine("Observed live Brave capture and site exclusion before browser exit.");
        }
        finally { LiveTabs.Disconnect(); }
    }
    else for(int i=0;i<(firefox?35:10);i++)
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
var requests=BrowserProfiles.Requests(image,snapshot).ToArray();
var groups=saved.Split('\n').Select(line=>line.Split('\t')).GroupBy(parts=>parts[0]).ToArray();
if(!snapshot.Valid(image) || groups.Length!=requests.Length ||
    !groups.SelectMany(group=>group.Select(p=>p[1])).Order().SequenceEqual(examples.Order())) return 3;
for(int i=0;i<requests.Length;i++)
{
    var request=requests[i];
    var urls=request.Skip(1).Where(v=>v!="-new-tab").ToArray();
    if(request[0]!=(firefox?"-new-window":"--new-window") ||
        !urls.SequenceEqual(groups[i].Select(p=>p[1]))) return 4;
    await using var after=await Start(Path.Combine(root,$"replay{i}"));
    foreach(var url in urls) await (await after.NewPageAsync()).GotoAsync(url);
    if(!after.Pages.TakeLast(urls.Length).Select(p=>p.Url).SequenceEqual(urls)) return 5;
}
Console.WriteLine($"Observed both restored pages across {groups.Length} window groups using native requests and Playwright navigation.");
return 0;
