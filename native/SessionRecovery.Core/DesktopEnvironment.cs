using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.IO.Enumeration;

namespace SessionRecovery.Core;

public sealed record DesktopEnvironment(string Machine, int Displays, int Width, int Height, int Dpi, string Language)
{
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();

    internal bool Valid() => Machine is { Length: 64 } && Machine.All(char.IsAsciiHexDigit) &&
        Displays is > 0 and <= 128 && Width is > 0 and <= 1000000 && Height is > 0 and <= 1000000 &&
        Dpi is >= 48 and <= 2000 && Language is { Length: <= 85 } &&
        Language.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-');

    internal static DesktopEnvironment? Current()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10,0,14393)) return null;
        try
        {
            var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName)));
            var state=new DesktopEnvironment(key,GetSystemMetrics(80),GetSystemMetrics(78),GetSystemMetrics(79),
                (int)GetDpiForSystem(),CultureInfo.InstalledUICulture.Name);
            return state.Valid() ? state : null;
        }
        catch(Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    public string[] Differences(DesktopEnvironment? now)
    {
        if(now==null) return ["Display information unavailable"];
        List<string> changes=[];
        if(Machine!=now.Machine) changes.Add("Different computer");
        if(Displays!=now.Displays || Width!=now.Width || Height!=now.Height)
            changes.Add($"Displays {Displays} ({Width}×{Height}) → {now.Displays} ({now.Width}×{now.Height})");
        if(Dpi!=now.Dpi) changes.Add($"Scale {Dpi*100/96}% → {now.Dpi*100/96}%");
        if(Language!=now.Language) changes.Add($"System language {Language} → {now.Language}");
        return changes.ToArray();
    }

    public string[] CompareHere() => Differences(Current());
}

public static class RestoreSelection
{
    public static bool Matches(string path,string include,string exclude)
    {
        var normalized=path.Replace('\\','/');
        bool Test(string pattern) => pattern.Split(';',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
            .Select(mask=>mask.Replace('\\','/'))
            .Any(mask=>FileSystemName.MatchesSimpleExpression(mask,normalized,true) ||
                FileSystemName.MatchesSimpleExpression(mask,normalized.AsSpan(normalized.LastIndexOf('/')+1),true));
        return (string.IsNullOrWhiteSpace(include)||Test(include)) && !Test(exclude);
    }
}
