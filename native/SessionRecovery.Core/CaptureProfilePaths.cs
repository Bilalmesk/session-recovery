namespace SessionRecovery.Core;

public enum CaptureDataProfile { Preview = 1, DesktopTest = 2 }

public static class DesktopTestEntry
{
    // This executable deliberately supports no file, fixture, preview, or
    // legacy background invocation. The platform has already tokenized args.
    public static bool AcceptsArguments(int argumentsAfterExecutable) => argumentsAfterExecutable == 0;
}

internal sealed record CaptureProfilePaths(string Captures, string RestoreRequests)
{
    internal static CaptureProfilePaths ForCurrentWindowsUser(CaptureDataProfile profile)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (!LocalCapturePath.IsLocalSyntax(local, LocalCaptureTargetKind.Folder) ||
            new DriveInfo(local[..3]).DriveType != DriveType.Fixed)
            throw new IOException("Session Recovery needs a fixed local data directory.");
        return ForLocalAppData(local, profile);
    }

    internal static CaptureProfilePaths ForLocalAppData(string local, CaptureDataProfile profile)
    {
        if (!Path.IsPathFullyQualified(local) ||
            local.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "." or ".."))
            throw new ArgumentException("The capture profile needs a direct absolute data root.", nameof(local));
        var name = profile switch
        {
            CaptureDataProfile.Preview => "Session Recovery Preview Data",
            CaptureDataProfile.DesktopTest => "Session Recovery Desktop Test Data",
            _ => throw new ArgumentOutOfRangeException(nameof(profile))
        };
        var root = Path.Combine(local, "Bilalmesk", name);
        return new(Path.Combine(root, "Local Captures"), Path.Combine(root, "Restore Requests"));
    }
}
