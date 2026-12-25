using System.Text.Json;
using System.Text.RegularExpressions;
using SessionRecovery.Core;
static void Check(bool b,int n) { if(!b) throw new InvalidOperationException($"W08 Failure {n}"); }
try {
    Check(OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
        Environment.GetEnvironmentVariable("SR_DISPOSABLE_DESKTOP") == "1" &&
        Regex.IsMatch(Environment.UserName,"^srLab[0-9a-f]{8}$") && args.Length==0, 91);
    var expected=JsonSerializer.Deserialize<Expected>(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"..","results","expected.json")),
        new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
    var store=LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest);
    var rows=store.List();
    Check(rows.Count==4 && rows.Select(x=>x.Id).Distinct().Count()==4,92);
    foreach(var row in rows) {
        Check(row is {Imported:false,SourceSha256:not null},93);
        var saved=store.Read(row.Id,row.SourceSha256);
        Check(saved is not null && saved.Targets.Count==1 && saved.Targets.Any(t=>t.Kind==LocalCaptureTargetKind.Application &&
            string.Equals(t.Path,expected.Fixture,StringComparison.OrdinalIgnoreCase)),94);
    }
    Console.WriteLine("W08 ExactNativeCaptures 4");
    return 0;
} catch(Exception ex) {
    Console.WriteLine(Regex.IsMatch(ex.Message,@"^W08 Failure [0-9]+$")?ex.Message:"W08 Unexpected "+ex.GetType().Name);
    return 1;
}
internal sealed record Expected(string Fixture);
