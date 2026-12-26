using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace SessionRecovery.Core;

public sealed record RecoveryEvent(DateTimeOffset Time, int Code)
{
    public static LocalCaptureSummary? LastLocalBefore(IEnumerable<LocalCaptureSummary> rows,DateTimeOffset before)=>
        rows.Where(x=>x.SourceSha256!=null && !x.Imported && x.Status==LocalCaptureStatus.Ready &&
            x.CapturedAt is { } saved && saved<=before).OrderByDescending(x=>x.CapturedAt).FirstOrDefault();

    public string Meaning => Code switch
    {
        41 or 6008 => "Unexpected restart", 1001 => "System error report", 6005 => "System startup",
        6006 => "Normal shutdown", 1074 => "Requested shutdown", _ => "System event"
    };

    [DllImport("wevtapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern nint EvtQuery(nint session,string channel,string query,int flags);
    [DllImport("wevtapi.dll",SetLastError=true)] private static extern bool EvtNext(nint result,int size,out nint item,int timeout,int flags,out int returned);
    [DllImport("wevtapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern bool EvtRender(nint context,nint item,int flags,int size,StringBuilder text,out int used,out int count);
    [DllImport("wevtapi.dll")] private static extern bool EvtClose(nint handle);

    public static IReadOnlyList<RecoveryEvent>? Recent()
    {
        if (!OperatingSystem.IsWindows()) return null;
        const string query = "*[System[TimeCreated[timediff(@SystemTime) <= 2592000000] and (EventID=41 or EventID=6008 or EventID=6005 or EventID=6006 or EventID=1074 or EventID=1001)]]";
        nint results = EvtQuery(0,"System",query,0x201);
        if (results == 0) return null;
        try
        {
            var rows = new List<RecoveryEvent>();
            for (int i=0;i<120;i++)
            {
                if (!EvtNext(results,1,out var item,500,0,out _)) return Marshal.GetLastWin32Error()==259 ? rows : null;
                try
                {
                    var xml = new StringBuilder(16384);
                    if (!EvtRender(0,item,1,xml.Capacity*2,xml,out _,out _)) continue;
                    var sys = XElement.Parse(xml.ToString()).Elements().FirstOrDefault(e=>e.Name.LocalName=="System");
                    var provider = (string?)sys?.Elements().FirstOrDefault(e=>e.Name.LocalName=="Provider")?.Attribute("Name");
                    var date = (string?)sys?.Elements().FirstOrDefault(e=>e.Name.LocalName=="TimeCreated")?.Attribute("SystemTime");
                    if (!int.TryParse(sys?.Elements().FirstOrDefault(e=>e.Name.LocalName=="EventID")?.Value,out int code) ||
                        !DateTimeOffset.TryParse(date,out var when) ||
                        code == 41 && provider != "Microsoft-Windows-Kernel-Power" ||
                        code == 1001 && provider != "Microsoft-Windows-WER-SystemErrorReporting") continue;
                    rows.Add(new(when.ToUniversalTime(),code));
                }
                finally { EvtClose(item); }
            }
            return rows;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
        finally { EvtClose(results); }
    }
}

public sealed record DesktopOutcome(DateTimeOffset Time, Guid Source, int Requested, int? Visible, int Applications,
    int AlreadyOpen, ApprovedRestoreStatus Status, string? Undo)
{
    public int[] SeenIndices { get; init; } = [];
    public int[] AbsentIndices { get; init; } = [];
}

public sealed record RecoveryOverview(int Score, string[] Findings, int UniqueApps, int Sites, int Notes, long Bytes,
    int Unreadable, int Partials, DesktopOutcome[] History, IReadOnlyList<RecoveryEvent>? Events, DateTimeOffset? BeforeRestart)
{
    // Bytes is the sum of verified readable active frame lengths, not the
    // allocated disk usage or the total size of the profile.
    public long? FreeBytes { get; init; }
    // If free space was not measurable, the prior numerical calculation
    // is incomplete. Neither dashboard nor diagnostics presents that score.
    public int? AssessedScore => FreeBytes.HasValue ? Score : null;
}

public sealed partial class LocalCaptureStore
{
    private string ResultsFolder => Path.Combine(root,"Outcomes");

    public static void SaveOutcome(Guid source,WindowObservation observation,string? undo)
    {
        try
        {
            var store = OpenProfile(CaptureDataProfile.DesktopTest);
            var dir = store.ResultsFolder;
            LocalCapturePath.CheckOrdinaryPath(dir,true);
            Directory.CreateDirectory(dir);
            LocalCapturePath.CheckOrdinaryPath(dir,false);
            var result = observation.Result;
            var row = new DesktopOutcome(DateTimeOffset.UtcNow,source,result.AcknowledgedRequests,observation.Observed,
                observation.Applications,result.AlreadyOpen,result.Status,undo)
                { SeenIndices=observation.SeenIndices,AbsentIndices=observation.AbsentIndices };
            byte[] data = store.seal(JsonSerializer.SerializeToUtf8Bytes(row,Json));
            var file = Path.Combine(dir,$"result-{row.Time.UtcTicks:D19}-{Guid.NewGuid():N}.sro");
            using var stream = new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            stream.Write(data);
            stream.Flush(true);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { /* launch evidence remains in the request journal */ }
    }

    private DesktopOutcome[] Outcomes()
    {
        LocalCapturePath.CheckOrdinaryPath(ResultsFolder,true);
        if (!Directory.Exists(ResultsFolder)) return [];
        var list = new List<DesktopOutcome>();
        foreach (var file in Directory.EnumerateFiles(ResultsFolder,"result-*.sro")
            .OrderByDescending(n=>n,StringComparer.Ordinal).Take(30))
        {
            try
            {
                var bytes = open(BrowserProfiles.ReadBounded(file,32768));
                if (bytes != null && JsonSerializer.Deserialize<DesktopOutcome>(bytes,Json) is { Source: var id } value &&
                    id != Guid.Empty && Enum.IsDefined(value.Status)) list.Add(value);
            }
            catch (Exception e) when (e is not OutOfMemoryException) { }
        }
        return list.ToArray();
    }

    internal (long LogicalBytes, int Failed, int UniqueApps, int Sites) ReadActiveOverviewMetrics(
        IReadOnlyList<LocalCaptureSummary> records, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var apps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long size = 0;
        int failed = 0;
        foreach (var row in records)
        {
            token.ThrowIfCancellationRequested();
            if (row.SourceSha256 == null ||
                ReadRecord(row.Id,row.SourceSha256) is not { Snapshot: var capture, FrameLength: var length }) { failed++; continue; }
            // The same digest-verified frame supplies its logical length.
            // Do not reopen its path or attempt to measure archive contents.
            size += length;
            foreach (var item in capture.Targets)
            {
                if (item.Kind == LocalCaptureTargetKind.Application) apps.Add(item.Path);
                if (item.Context is { Browser: > 0 } data)
                    foreach (var line in data.Lines) sites.Add(new Uri(line.Split('\t')[1]).IdnHost);
            }
        }
        return (size,failed,apps.Count,sites.Count);
    }

    // Drive capacity is independent of capture sizes. The profile is on a
    // fixed ordinary Windows drive; do not enumerate anything extra here.
    internal static long? ProfileDriveFreeBytes(string captureRoot)
    {
        try
        {
            if(!Path.IsPathFullyQualified(captureRoot) || Path.GetPathRoot(captureRoot) is not { Length: >0 } driveRoot)
                return null;
            var drive = new DriveInfo(driveRoot);
            if(drive.DriveType != DriveType.Fixed) return null;
            long free=drive.AvailableFreeSpace;
            return free>=0?free:null;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Security.SecurityException) { return null; }
    }

    internal static int? DiskSpaceDeduction(long? free) => free switch
    {
        null => null, < 200L*1024*1024 => 25, _ => 0
    };

    public RecoveryOverview Overview(CancellationToken token)
    {
        if (!IsDesktopTest) throw new NotSupportedException();
        var prefs = DesktopPreferenceStore.ForCurrentUser().Read();
        var records = List(token);
        var outcomes = Outcomes();
        var events = RecoveryEvent.Recent();
        var metrics = ReadActiveOverviewMetrics(records,token);
        long? free = ProfileDriveFreeBytes(root);
        int failed = metrics.Failed;
        var newest = records.FirstOrDefault(row => row.SourceSha256 != null)?.CapturedAt;
        var findings = new List<string>();
        int score = 100;
        void Deduct(int points,string info) { score -= points; findings.Add(info); }
        if (!newest.HasValue) Deduct(80,"No readable capture. Save one now.");
        else if (DateTimeOffset.UtcNow - newest.Value > TimeSpan.FromMinutes(45)) Deduct(25,"Stale capture. Save the current workspace.");
        if (failed > 0) Deduct(35,"Unreadable captures. Use a verified earlier entry.");
        if (!prefs.Protection.Enabled) Deduct(15,"Workspace protection off. Enable it in Protection.");
        if (prefs.Protection.Paused(DateTimeOffset.UtcNow)) Deduct(20,"Protection paused. Resume to record.");
        if (records.Count >= MaxCaptures-ManualCaptureReserve) Deduct(20,"Automatic history full. Review retention.");
        if (DiskSpaceDeduction(free) is int points)
        {
            if(points>0) Deduct(points,"Low disk space.");
        }
        else findings.Add("Free disk space unavailable. Recovery score incomplete.");
        if (outcomes.FirstOrDefault() is { } last && (last.Status != ApprovedRestoreStatus.RequestsRecorded ||
            last.Visible is int seen && seen < last.Applications)) Deduct(15,"Last restore incomplete. Review the result.");
        var crash = events?.FirstOrDefault(row=>row.Code is 41 or 6008 or 1001);
        var before = crash == null ? null : RecoveryEvent.LastLocalBefore(records,crash.Time)?.CapturedAt;
        return new(Math.Max(0,score),findings.ToArray(),metrics.UniqueApps,metrics.Sites,prefs.Items.Values.Count(i=>i.Note.Length!=0),
            metrics.LogicalBytes,failed,Directory.Exists(root) ? Directory.EnumerateFiles(root,"*.part").Count() : 0,outcomes,events,before) {FreeBytes=free};
    }
}
