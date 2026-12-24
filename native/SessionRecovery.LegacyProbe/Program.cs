using System.Text.Json;
using System.Text.RegularExpressions;
using SessionRecovery.Core;
static void Check(bool b,int n) { if(!b) throw new InvalidOperationException($"W08 Failure {n}"); }
try {
    Check(OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
        Environment.GetEnvironmentVariable("SR_DISPOSABLE_DESKTOP") == "1" &&
        Regex.IsMatch(Environment.UserName,"^srLab[0-9a-f]{8}$") && args.Length==0, 91);
    var expected=JsonSerializer.Deserialize<Expected[]>(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"..","results","expected.json")),
        new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
    var store=LocalCaptureStore.OpenProfile(CaptureDataProfile.DesktopTest);
    var rows=store.List();
    Check(rows.Count==3 && expected.Length==3 && expected.Select(x=>x.At).Distinct().Count()==3,92);
    foreach(var entry in expected) {
        var row=rows.SingleOrDefault(r=>r.Imported && r.CapturedAt==entry.At);
        Check(row is {SourceSha256:not null},93);
        var saved=store.Read(row!.Id,row.SourceSha256);
        Check(saved is not null && saved.Targets.Any(t=>t.Kind==LocalCaptureTargetKind.Application &&
            string.Equals(t.Path,entry.Fixture,StringComparison.OrdinalIgnoreCase)),94);
    }
    Console.WriteLine("W08 OriginalTimesAndOwnedTargets 3");
    return 0;
} catch(Exception ex) {
    Console.WriteLine(Regex.IsMatch(ex.Message,@"^W08 Failure [0-9]+$")?ex.Message:"W08 Unexpected "+ex.GetType().Name);
    return 1;
}
internal sealed record Expected(DateTimeOffset At,string Fixture);
