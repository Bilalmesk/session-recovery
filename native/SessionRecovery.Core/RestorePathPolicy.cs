using System.Globalization;
using System.Text;

namespace SessionRecovery.Core;

// Shared lexical screen only. The actual restore still checks the local
// filesystem, pinned handle identity, executable content and review approval.
internal static class RestorePathPolicy
{
    private static readonly HashSet<string> CommandHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe", "command.exe", "powershell.exe", "powershell_ise.exe", "pwsh.exe", "wscript.exe",
        "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe", "msiexec.exe", "schtasks.exe",
        "runas.exe", "dotnet.exe", "wsl.exe", "bash.exe", "sh.exe", "zsh.exe", "fish.exe", "nu.exe",
        "python.exe", "pythonw.exe", "py.exe", "node.exe", "java.exe", "javaw.exe", "perl.exe",
        "ruby.exe", "git.exe", "git-bash.exe", "busybox.exe", "wt.exe", "windowsterminal.exe",
        "explorer.exe", "sessionrecovery.preview.exe", "sessionrecovery.exe"
    };

    internal static string TerminalPrefix() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"WindowsApps\Microsoft.WindowsTerminal_");

    internal static bool OrdinarySyntax(string value, LocalCaptureTargetKind kind) =>
        value.Length >= 4 && LocalCapturePath.IsLocalSyntax(value, kind) &&
        value.IndexOfAny([',', ';']) < 0 && !value.EnumerateRunes().Any(r =>
            Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    // The caller already checked OrdinarySyntax. Preserve the narrow existing
    // packaged Terminal exception: a reviewed resource list, not shell args.
    internal static bool AllowsHost(string value, LocalCaptureTargetKind kind, AppContextData? context,
        string terminalPrefix)
    {
        if (kind != LocalCaptureTargetKind.Application) return true;
        bool packagedTerminal = context is { Browser: 0, Resources.Length: > 0 } &&
            terminalPrefix.Length > 0 && value.StartsWith(terminalPrefix, StringComparison.OrdinalIgnoreCase) &&
            value.EndsWith(@"__8wekyb3d8bbwe\WindowsTerminal.exe", StringComparison.OrdinalIgnoreCase) &&
            value.Split('\\').Length == 5;
        return Path.GetExtension(value).Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
            (packagedTerminal || !CommandHosts.Contains(value[(value.LastIndexOf('\\')+1)..]));
    }
}
