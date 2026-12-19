using System.Security.Cryptography;

namespace SessionRecovery.Core;

public sealed partial class LocalCaptureStore
{
    private static int backupIssue;
    public static bool BackupUnavailable => Volatile.Read(ref backupIssue)!=0;

    public static bool CanBackUp(string folder)
    {
        if(!OperatingSystem.IsWindows() || folder.Length>240 ||
            !LocalCapturePath.IsLocalSyntax(folder,LocalCaptureTargetKind.Folder)) return false;
        try
        {
            if(new DriveInfo(folder[..3]).DriveType!=DriveType.Fixed || !Directory.Exists(folder)) return false;
            LocalCapturePath.CheckOrdinaryPath(folder,false);
            var home=Path.GetDirectoryName(CaptureProfilePaths.ForCurrentWindowsUser(CaptureDataProfile.DesktopTest).Captures)!;
            return !Path.GetFullPath(folder).StartsWith(home,StringComparison.OrdinalIgnoreCase);
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { return false; }
    }

    private static void BackupProtected(Guid id,byte[] frame)
    {
        try
        {
            var folder=DesktopPreferenceStore.ForCurrentUser().Read().Protection.BackupFolder;
            if(folder.Length!=0)
            {
                if(!CanBackUp(folder) || new DriveInfo(folder[..3]).AvailableFreeSpace<frame.Length+209715200L)
                    throw new IOException();
                var path=Path.Combine(folder,Name(id));
                using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    stream.Write(frame);
                    stream.Flush(true);
                }
                if(OpenProtected(folder,CaptureDataProfile.DesktopTest).Read(id,Convert.ToHexStringLower(SHA256.HashData(frame)))==null)
                    throw new IOException();
            }
            Volatile.Write(ref backupIssue,0);
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { Volatile.Write(ref backupIssue,1); }
    }

    public static KitReview PreviewBackup(string path)
    {
        if(!OperatingSystem.IsWindows() || Path.GetDirectoryName(path) is not { } folder || !CanBackUp(folder))
            throw new InvalidDataException();
        var name=Path.GetFileName(path);
        if(name.Length!=45 || !Guid.TryParseExact(name.AsSpan(8,32),"N",out var id) || name!=Name(id))
            throw new InvalidDataException();
        var saved=OpenProtected(folder,CaptureDataProfile.DesktopTest).Read(id)??throw new InvalidDataException();
        return new KitReview(new Exchange(1,[new ExchangeEntry(saved.CapturedAt,saved.Targets.ToArray(),null,saved.EnvironmentInfo)],[],[]));
    }
}
