using Microsoft.Playwright;
using SessionRecovery.Core;

if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || !OperatingSystem.IsWindows())
    return 2;
var root = Directory.CreateTempSubdirectory("StudioBrowserCheck").FullName;
var image = Path.Combine(root,"chromium.exe");
var profile = Path.Combine(root,"Chromium","User Data");
var examples = new[]{"https://example.org/one","https://example.org/two"};
using var playwright = await Playwright.CreateAsync();
async Task<IBrowserContext> Start(string folder)
{
    var browser = await playwright.Chromium.LaunchPersistentContextAsync(folder,new(){ Headless=false });
    await browser.RouteAsync("**/*",route=>route.FulfillAsync(new(){Status=200,ContentType="text/plain",Body="Studio fixture"}));
    return browser;
}
string saved="";
await using(var before=await Start(profile))
{
    await before.Pages[0].GotoAsync(examples[0]);
    await (await before.NewPageAsync()).GotoAsync(examples[1]);
    for(int i=0;i<10;i++)
    {
        await Task.Delay(1000);
        saved=BrowserProfiles.Collect(image,[],true,BrowserProfiles.Sessions(image,root),BrowserProfiles.ReadBounded);
        if(saved.Split('\n').Length==2) break;
    }
    Console.WriteLine(saved.Split('\n').Length==2?"Observed two tabs during live Chromium capture.":"Live file unavailable. Checking persistence after normal exit.");
}
if(saved.Split('\n').Length!=2)
{
    saved=BrowserProfiles.Collect(image,[],true,BrowserProfiles.Sessions(image,root),BrowserProfiles.ReadBounded);
    if(saved.Split('\n').Length!=2)
    {
        foreach(var path in BrowserProfiles.Sessions(image,root))
        {
            var bytes=BrowserProfiles.ReadBounded(path,ChromiumSessionReader.MaxFileBytes);
            var result=ChromiumSessionReader.Read(bytes,ChromiumSessionScope.RegularSessionService);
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
if(!snapshot.Valid(image) || request[0]!="--new-window" || !request.Skip(1).SequenceEqual(examples)) return 3;
await using(var after=await Start(Path.Combine(root,"replay")))
{
    foreach(var url in request.Skip(1)) await (await after.NewPageAsync()).GotoAsync(url);
    if(!after.Pages.Skip(1).Select(p=>p.Url).SequenceEqual(examples)) return 4;
    Console.WriteLine("Observed both restored pages in a second Chromium using the native request and Playwright navigation.");
}
return 0;
