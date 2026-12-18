using System.Runtime.InteropServices;

namespace SessionRecovery.Core;

/// <summary>Only a supported native same-directory no-replace operation; never copy, delete, or fall back.</summary>
internal static class BrowserCaptureNoReplace
{
    internal enum Result { Published, Collision, Unsupported, Unconfirmed }

    internal static Result Move(string stage, string destination)
    {
        if (!Path.IsPathFullyQualified(stage) || !Path.IsPathFullyQualified(destination) ||
            !string.Equals(Path.GetDirectoryName(stage), Path.GetDirectoryName(destination), StringComparison.Ordinal) ||
            string.Equals(stage, destination, StringComparison.Ordinal))
            return Result.Unsupported;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // No MOVEFILE_REPLACE_EXISTING or MOVEFILE_COPY_ALLOWED.
                // Windows same-directory behavior still needs native lab proof.
                if (MoveFileExW(stage, destination, 0)) return Result.Published;
                return Marshal.GetLastPInvokeError() switch
                {
                    80 or 183 => Result.Collision, 1 or 50 => Result.Unsupported, _ => Result.Unconfirmed
                };
            }
            if (OperatingSystem.IsLinux())
            {
                const int RelativeToCurrentDirectory = -100;
                const uint RenameNoReplace = 1;
                if (RenameAt2(RelativeToCurrentDirectory, stage, RelativeToCurrentDirectory, destination, RenameNoReplace) == 0)
                    return Result.Published;
                return Marshal.GetLastPInvokeError() switch
                {
                    17 => Result.Collision, 22 or 38 or 95 => Result.Unsupported, _ => Result.Unconfirmed
                };
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { return Result.Unsupported; }
        return Result.Unsupported;
    }

    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string stage, string destination, uint flags);

    [DllImport("libc", EntryPoint = "renameat2", ExactSpelling = true, SetLastError = true)]
    private static extern int RenameAt2(int oldRoot, [MarshalAs(UnmanagedType.LPUTF8Str)] string stage,
        int newRoot, [MarshalAs(UnmanagedType.LPUTF8Str)] string destination, uint flags);
}
