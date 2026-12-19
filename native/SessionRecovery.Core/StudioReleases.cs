using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace SessionRecovery.Core;

public sealed class StudioRelease
{
    private const string Project="Bilalmesk/session-recovery";
    private const int Limit=160*1024*1024;
    public Version Version { get; }
    public string Digest { get; }
    public string Download { get; }
    public string FileName => $"SessionRecovery-{Version}-Setup.exe";
    private readonly int size;
    private StudioRelease(Version version,string url,string sha,int length)
    { Version=version; Download=url; Digest=sha; size=length; }

    internal static StudioRelease? Read(byte[] bytes,Version installed)
    {
        if(bytes.Length>1024*1024) throw new InvalidDataException();
        using var doc=JsonDocument.Parse(bytes);
        var release=doc.RootElement;
        string? tag=release.GetProperty("tag_name").GetString();
        if(release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
            tag==null || !tag.StartsWith('v') || !System.Version.TryParse(tag[1..],out var version) ||
            version.Build<0 || version.Revision!=-1 || version.ToString()!=tag[1..])
            throw new InvalidDataException();
        if(version<=installed || version.Major<5) return null;
        var asset=release.GetProperty("assets").EnumerateArray().Single(a=>a.GetProperty("name").GetString()=="Setup.exe");
        var url=$"https://github.com/{Project}/releases/download/{tag}/Setup.exe";
        var hash=asset.GetProperty("digest").GetString();
        int length=asset.GetProperty("size").GetInt32();
        if(asset.GetProperty("browser_download_url").GetString()!=url || asset.GetProperty("state").GetString()!="uploaded" ||
            length is <1024 or >Limit || hash is not {Length:71} || !hash.StartsWith("sha256:",StringComparison.Ordinal) ||
            !hash[7..].All(char.IsAsciiHexDigit)) throw new InvalidDataException();
        return new StudioRelease(version,url,hash[7..],length);
    }

    private static HttpClient Client(int max)
    {
        var client=new HttpClient(new HttpClientHandler {UseCookies=false}) {
            MaxResponseContentBufferSize=max, Timeout=TimeSpan.FromMinutes(3) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SessionRecoveryStudio/5.1");
        return client;
    }

    public static async Task<StudioRelease?> CheckAsync(Version installed,CancellationToken token)
    {
        using var client=Client(1024*1024);
        var bytes=await client.GetByteArrayAsync($"https://api.github.com/repos/{Project}/releases/latest",token).ConfigureAwait(false);
        return Read(bytes,installed);
    }

    public static string Folder=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Bilalmesk","Session Recovery Studio 5.1 Data","Updates");

    private async Task VerifyFile(string file,CancellationToken token)
    {
        LocalCapturePath.CheckOrdinaryPath(file,false);
        await using var stream=File.OpenRead(file);
        if(stream.Length!=size || !Convert.ToHexString(await SHA256.HashDataAsync(stream,token).ConfigureAwait(false))
            .Equals(Digest,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
    }

    public Task PrepareAsync(CancellationToken token)=>SaveAsync(Folder,token);

    internal async Task SaveAsync(string folder,CancellationToken token)
    {
        if(!OperatingSystem.IsWindows() || !LocalCapturePath.IsLocalSyntax(folder,LocalCaptureTargetKind.Folder) ||
            new DriveInfo(folder[..3]).DriveType!=DriveType.Fixed) throw new IOException();
        LocalCapturePath.CheckOrdinaryPath(folder,true);
        Directory.CreateDirectory(folder);
        LocalCapturePath.CheckOrdinaryPath(folder,false);
        string file=Path.Combine(folder,FileName);
        if(File.Exists(file)) { await VerifyFile(file,token).ConfigureAwait(false); return; }
        if(new DriveInfo(folder[..3]).AvailableFreeSpace<209715200L+size) throw new IOException();
        using var client=Client(size);
        using var response=await client.GetAsync(Download,token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if(response.RequestMessage?.RequestUri is not {Scheme:"https"} endpoint ||
            endpoint.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
            throw new InvalidDataException();
        var bytes=await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        if(bytes.Length!=size || bytes[0]!=77 || bytes[1]!=90 ||
            !Convert.ToHexString(SHA256.HashData(bytes)).Equals(Digest,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        var part=Path.Combine(folder,Guid.NewGuid().ToString("N")+".part");
        bool own=false;
        try
        {
            await using(var stream=new FileStream(part,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true))
            {
                own=true;
                await stream.WriteAsync(bytes,token).ConfigureAwait(false);
                stream.Flush(true);
            }
            await File.WriteAllTextAsync(part+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n",token).ConfigureAwait(false);
            await VerifyFile(part,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(part,file,overwrite:false);
            own=false;
            await VerifyFile(file,token).ConfigureAwait(false);
        }
        finally { if(own) File.Delete(part); }
    }
}
