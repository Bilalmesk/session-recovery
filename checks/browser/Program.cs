using Microsoft.Playwright;
using SessionRecovery.Core;

if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || !OperatingSystem.IsWindows())
    return 2;
if(LiveTabs.IsConnector(args)) { await LiveTabs.RunAsync(args[0]); return 0; }
var root = Directory.CreateTempSubdirectory("StudioBrowserCheck").FullName;
var channel=args.Single();
if(channel=="updates")
{
    string sample=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        @"WindowsApps\OpenAI.Codex_26.1215.2850.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe");
    if(!RegisteredDesktopApp.Matches(sample) || RegisteredDesktopApp.Matches(sample+".other") ||
        RegisteredDesktopApp.Matches(sample.Replace("2p2nqsd0c76g0","otherpublisher"))) return 51;
    var siteRules=new DesktopProtection {SiteOnly=true,BlockedSites=["blocked.example.org"]};
    var siteTabs=BrowserProfiles.ApplyPrivacy("0\thttps://example.org/one\n1\thttps://example.org/two\n2\thttps://blocked.example.org/test\n",siteRules);
    if(siteTabs!="0\thttps://example.org/\n") return 39;
    Console.WriteLine("Origin-only mode removed paths, excluded a blocked site and collapsed duplicates.");
    var interrupted=DateTimeOffset.UtcNow;
    var prior=new LocalCaptureSummary(Guid.NewGuid(),interrupted.AddMinutes(-3),1,0,new string('a',64),LocalCaptureStatus.Ready);
    var later=prior with {Id=Guid.NewGuid(),CapturedAt=interrupted.AddMinutes(1)};
    var imported=prior with {Id=Guid.NewGuid(),CapturedAt=interrupted.AddMinutes(-1),Imported=true};
    var damaged=imported with {Imported=false,Status=LocalCaptureStatus.Unavailable};
    if(RecoveryEvent.LastLocalBefore([later,damaged,prior,imported],interrupted)!=prior ||
        RecoveryEvent.LastLocalBefore([later,imported,damaged],interrupted)!=null) return 38;
    Console.WriteLine("Selected pre-interruption workspace, skipping post-restart, imported and unreadable rows.");
    using var client=new HttpClient();
    client.DefaultRequestHeaders.UserAgent.ParseAdd("SessionRecoveryStudioTest/5.3");
    var metadata=await client.GetByteArrayAsync("https://api.github.com/repos/Bilalmesk/session-recovery/releases/tags/v5.0.0");
    var release=StudioRelease.Read(metadata,new Version(4,0,1));
    if(release==null || release.Version!=new Version(5,0,0) ||
        release.Digest!="ec73da818dfbbef3eb0ea8a88a1e0d1a1e51443644db4907b0ef083c8580d5f5") return 35;
    await release.SaveAsync(root,default);
    await release.SaveAsync(root,default);
    if(StudioRelease.Read(metadata,new Version(5,3,0))!=null) return 36;
    _=await StudioRelease.CheckAsync(new Version(5,3,0),default);
    string testFile=Path.Combine(root,release.FileName);
    using(var changed=new FileStream(testFile,FileMode.Open,FileAccess.Write)) changed.SetLength(512);
    try { await release.SaveAsync(root,default); return 37; }
    catch(InvalidDataException) { }
    Console.WriteLine("Official installer downloaded, SHA-256 verified, downgrade and damaged file rejected. No installer executed.");
    return 0;
}
Console.WriteLine($"Browser fixture {channel}");
bool manual=channel.EndsWith("-native",StringComparison.Ordinal);
bool thumbnailOnly=channel=="installed-thumbnails";
bool installed=channel=="installed" || thumbnailOnly;
if(installed)
{
    if(Environment.GetEnvironmentVariable("SR_DISPOSABLE_DESKTOP")!="1" ||
        !System.Text.RegularExpressions.Regex.IsMatch(Environment.UserName,"^srLab[0-9a-f]{8}$")) return 11;
    manual=true;
    channel=Environment.GetEnvironmentVariable("SR_LAB_BROWSER") switch
    {
        "Chrome"=>"chrome-native", "Brave"=>"brave-native", "Chromium"=>"chromium-native",
        _=>throw new InvalidOperationException()
    };
}
if(manual) channel=channel[..^7];
bool brave=channel=="brave";
var connector=Path.GetFullPath("connector");
string extensionId="";
if(brave && !manual)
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
    "brave" or "brave-native"=>("brave.exe",@"BraveSoftware\Brave-Browser\User Data"),
    "chrome"=>("chrome.exe",@"Google\Chrome\User Data"),
    "msedge"=>("msedge.exe",@"Microsoft\Edge\User Data"),
    "firefox"=>("firefox.exe",@"Mozilla\Firefox\Profiles\test.default"),
    "chromium"=>("chromium.exe",@"Chromium\User Data"),
    _=>throw new ArgumentException()
};
var image=manual && brave?Environment.GetEnvironmentVariable("BRAVE_TEST_BINARY")!:Path.Combine(root,exe);
var profile=Path.Combine(root,relative);
Directory.CreateDirectory(profile);
var examples = new[]{"https://example.org/one","https://example.org/two"};
using var listener=installed ? new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0) : null;
if(installed)
{
    listener.Server.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback,0));
    var address="http://"+listener.Server.LocalEndPoint+"/"+Guid.NewGuid().ToString("N");
    examples=[address+"/one",address+"/two"];
}
using var playwright = await Playwright.CreateAsync();
if(manual && !brave)
{
    image=channel=="chromium"?playwright.Chromium.ExecutablePath:
        new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86}
            .Select(baseDir=>Path.Combine(Environment.GetFolderPath(baseDir),
                channel=="chrome"?@"Google\Chrome\Application\chrome.exe":@"Microsoft\Edge\Application\msedge.exe"))
            .First(File.Exists);
}
async Task<IBrowserContext> Start(string folder)
{
    var engine=firefox?playwright.Firefox:playwright.Chromium;
    var browser = await engine.LaunchPersistentContextAsync(folder,new(){
        Headless=false,
        ExecutablePath=brave?Environment.GetEnvironmentVariable("BRAVE_TEST_BINARY"):null,
        Args=brave && !manual?new[]{"--disable-extensions-except="+connector,"--load-extension="+connector}:null,
        Channel=channel is "chrome" or "msedge"?channel:null
    });
    await browser.RouteAsync(installed ? "http://"+listener.Server.LocalEndPoint+"/**" : "https://example.org/**",route=>route.FulfillAsync(new(){Status=200,ContentType="text/plain",Body="Studio fixture"}));
    return browser;
}
if(thumbnailOnly)
{
    if(!string.Equals(image,Environment.GetEnvironmentVariable("SR_TEST_BROWSER"),StringComparison.OrdinalIgnoreCase))
        return 54; // actual actor and installed capture must use the same verified executable.
    bool preexisting=BrowserProfiles.Running(image);
    Console.WriteLine($"W02 ThumbnailBrowserPreexisting {(preexisting?1:0)}");
    if(preexisting) return 53; // never attribute an unrelated window to this fixture.
}
var started=DateTime.UtcNow;
string saved="";
byte[] geckoFixture=null;
await using(var before=await Start(profile))
{
    await before.Pages[0].GotoAsync(examples[0]);
    await (await before.NewPageAsync()).GotoAsync(examples[1]);
    if(manual) await before.Pages[1].Mouse.ClickAsync(100,100);
    if(installed)
    {
        File.WriteAllText("ready","");
        for(int i=0;i<270 && !File.Exists("stop");i++) await Task.Delay(1000);
        if(!File.Exists("stop") || !before.Pages.Select(p=>p.Url).SequenceEqual(examples)) return 12;
        if(thumbnailOnly)
        {
            // DisposeAsync alone can disconnect from a persistent browser before
            // its visible windows disappear. Request the normal context close.
            // This actor owns the context and its unique temporary profile.
            await before.CloseAsync();
            Console.WriteLine("W02 ThumbnailBrowserCloseRequested 1");
        }
    }
    else if(manual)
    {
        await Task.Delay(2000);
        saved=BrowserProfiles.Automatic(image,[],true,default,Console.WriteLine);
        Console.WriteLine($"Without extension live tabs={saved.Split('\n',StringSplitOptions.RemoveEmptyEntries).Length}");
        if(saved.Split('\n').Length!=2) return 9;
        if(BrowserProfiles.Automatic(image,["example.org"],true,default)!="") return 10;
        Console.WriteLine("Observed two open tabs and exclusion with no connector.");
    }
    else if(brave)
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
        if(saved.Split('\n').Length==2)
        {
            if(firefox) geckoFixture=File.ReadAllBytes(BrowserProfiles.Sessions(image,root).First(File.Exists));
            break;
        }
    }
    Console.WriteLine(saved.Split('\n').Length==2?"Observed two tabs during live browser capture.":"Live file unavailable. Checking persistence after normal exit.");
}
if(installed)
{
    for(int i=0;i<(thumbnailOnly?100:40) && BrowserProfiles.Running(image);i++) await Task.Delay(250);
    bool browserStillRunning=BrowserProfiles.Running(image);
    if(thumbnailOnly) Console.WriteLine($"W02 ThumbnailBrowserStillRunning {(browserStillRunning?1:0)}");
    if(browserStillRunning) return 13;
    if(thumbnailOnly) { File.WriteAllText("closed",""); return 0; }
    // Playwright fulfilled the initial pages. Only a new browser can reach the listener now.
    listener.Server.Listen(8);
    File.WriteAllText("closed","");
    var expected=examples.Select(url=>"GET "+new Uri(url).AbsolutePath+" HTTP/1.1").ToHashSet();
    using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(48));
    try
    {
        while(expected.Count>0)
        {
            using var client=await listener.Server.AcceptAsync(deadline.Token);
            using var stream=new System.Net.Sockets.NetworkStream(client);
            using var read=new StreamReader(stream);
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            limit.CancelAfter(2000);
            try
            {
                var request=await read.ReadLineAsync(limit.Token);
                if(request==null) continue;
                for(int i=0;i<64 && !string.IsNullOrEmpty(await read.ReadLineAsync(limit.Token));i++) { }
                var response=System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nCache-Control: no-store\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK");
                await stream.WriteAsync(response,limit.Token);
                expected.Remove(request);
            }
            catch(OperationCanceledException) when(!deadline.IsCancellationRequested) { }
            catch(IOException) { }
        }
    }
    catch(OperationCanceledException) { return (BrowserProfiles.Running(image)?20:30)+expected.Count; }
    if(!BrowserProfiles.Running(image)) return 17;
    File.WriteAllText("observed","");
    return 0;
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
if(firefox)
{
    geckoFixture??=File.ReadAllBytes(BrowserProfiles.Sessions(image,root,started).First(File.Exists));
    foreach(var family in new[]{"Waterfox","LibreWolf"})
    {
        var folder=Directory.CreateDirectory(Path.Combine(root,family,"Profiles","test.default","sessionstore-backups"));
        File.WriteAllBytes(Path.Combine(folder.FullName,"recovery.jsonlz4"),geckoFixture);
        var variant=Path.Combine(root,family.ToLowerInvariant()+".exe");
        var replay=BrowserProfiles.Collect(variant,[],true,BrowserProfiles.Sessions(variant,root),BrowserProfiles.ReadBounded);
        if(replay!=saved || !BrowserProfiles.Gecko(variant)) return 15;
    }
    Console.WriteLine("Waterfox and LibreWolf layouts parsed the Firefox sample.");
}
var snapshot = new AppContextData(null,false,2,saved,0);
if(brave || manual)
{
    var store=LocalCaptureStore.OpenProtected(Path.Combine(root,"fixture-store"),CaptureDataProfile.DesktopTest);
    var record=store.Save([new LocalCaptureTarget(LocalCaptureTargetKind.Application,image){Context=snapshot}],DateTimeOffset.UtcNow);
    snapshot=store.Read(record.Id,record.SourceSha256)!.Targets.Single().Context!;
    var file=Path.Combine(root,"fixture-store",$"capture-{record.Id:N}.srse");
    var copy=Directory.CreateDirectory(Path.Combine(root,"protected-copy"));
    var destination=Path.Combine(copy.FullName,Path.GetFileName(file));
    File.Copy(file,destination);
    if(LocalCaptureStore.PreviewBackup(destination).Targets!=1) return 19;
    Console.WriteLine("Protected snapshot and standalone backup read back.");
}
var requests=snapshot.Arguments(image);
var groups=saved.Split('\n').Select(line=>line.Split('\t')).GroupBy(parts=>parts[0]).ToArray();
if(!snapshot.Valid(image) || groups.Length!=requests.Length ||
    !groups.SelectMany(group=>group.Select(p=>p[1])).Order().SequenceEqual(examples.Order())) return 3;
for(int i=0;i<requests.Length;i++)
{
    var request=requests[i];
    var direct=BrowserProfiles.Leaf(image) is "chrome.exe" or "brave.exe";
    if(direct && request.ElementAtOrDefault(1)!="--no-first-run") return 18;
    var urls=request.Skip(direct?2:1).Where(v=>v!="-new-tab").ToArray();
    if(request[0]!=(firefox?"-new-window":"--new-window") ||
        !urls.SequenceEqual(groups[i].Select(p=>p[1]))) return 4;
    await using var after=await Start(Path.Combine(root,$"replay{i}"));
    foreach(var url in urls) await (await after.NewPageAsync()).GotoAsync(url);
    if(!after.Pages.TakeLast(urls.Length).Select(p=>p.Url).SequenceEqual(urls)) return 5;
}
Console.WriteLine($"Observed both restored pages across {groups.Length} window groups using native requests and Playwright navigation.");
return 0;
