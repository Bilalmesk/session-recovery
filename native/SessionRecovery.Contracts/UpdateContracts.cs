using System.Text;
using System.Text.Json;
using SessionRecovery.Core;

/// <summary>
/// The update decision: which release manifest this app will accept. It is pure, so it is proved
/// here. The download, the size check and the SHA-256 of the file are proved by the installed run,
/// because they need the network and a real release asset.
/// </summary>
internal static class UpdateContracts
{
    private static byte[] Manifest(string tag, string digest, int size, string state = "uploaded",
        bool draft = false, bool prerelease = false, string? url = null)
    {
        var assets = new[] { new { name = "Setup.exe", digest, size, state,
            browser_download_url = url ?? $"https://github.com/Bilalmesk/session-recovery/releases/download/{tag}/Setup.exe" } };
        return JsonSerializer.SerializeToUtf8Bytes(new { tag_name = tag, draft, prerelease, assets });
    }

    private static string Digest(char c = 'a') => "sha256:" + new string(c, 64);

    internal static void Run(Action<bool, string> check)
    {
        var installed = Version.Parse("5.0.0");
        var accepted = StudioRelease.Read(Manifest("v5.3.0", Digest(), 67_173_465), installed);
        check(accepted is { Version.Major: 5 } release && release.Digest == new string('a', 64) &&
            release.FileName == "SessionRecovery-5.3.0-Setup.exe" &&
            release.Download == "https://github.com/Bilalmesk/session-recovery/releases/download/v5.3.0/Setup.exe",
            "a newer uploaded release with a sha256 digest and an exact asset URL is accepted");

        check(StudioRelease.Read(Manifest("v5.0.0", Digest(), 67_173_465), installed) is null,
            "the installed version is not an update");
        check(StudioRelease.Read(Manifest("v4.9.9", Digest(), 67_173_465), installed) is null,
            "an older release is not an update");
        check(StudioRelease.Read(Manifest("v6.0.0", Digest(), 67_173_465), Version.Parse("4.0.1")) is { Version.Major: 6 },
            "a release newer than an old install is offered");

        bool Refuses(byte[] manifest)
        {
            try { StudioRelease.Read(manifest, installed); return false; }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or InvalidOperationException or KeyNotFoundException) { return true; }
        }
        check(Refuses(Manifest("v5.3.0", Digest(), 67_173_465, draft: true)), "a draft release is refused");
        check(Refuses(Manifest("v5.3.0", Digest(), 67_173_465, prerelease: true)), "a prerelease is refused");
        check(Refuses(Manifest("5.3.0", Digest(), 67_173_465)), "a tag without the v prefix is refused");
        check(Refuses(Manifest("v5.3", Digest(), 67_173_465)), "a two-part version is refused");
        check(Refuses(Manifest("v5.3.0", Digest(), 67_173_465, state: "new")), "an asset that is not uploaded is refused");
        check(Refuses(Manifest("v5.3.0", Digest(), 100)), "an asset far too small to be the installer is refused");
        check(Refuses(Manifest("v5.3.0", Digest(), 200 * 1024 * 1024)), "an asset larger than the limit is refused");
        check(Refuses(Manifest("v5.3.0", "md5:" + new string('a', 64), 67_173_465)), "a digest that is not sha256 is refused");
        check(Refuses(Manifest("v5.3.0", "sha256:" + new string('z', 64), 67_173_465)), "a digest that is not hexadecimal is refused");
        check(Refuses(Manifest("v5.3.0", Digest(), 67_173_465, url: "https://evil.example/Setup.exe")),
            "an asset hosted anywhere but this project's release URL is refused");
        check(Refuses(Encoding.UTF8.GetBytes(new string(' ', 1024 * 1024 + 1))), "a manifest over the size limit is refused");
    }
}
