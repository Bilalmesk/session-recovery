using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace SessionRecovery.Core;

/// <summary>One asynchronous writer's lifetime, independent of .capture.lock.</summary>
internal sealed class FileCheckpointWriteLease(string captureRoot) : ICheckpointWriteLease
{
    private const string FileName = ".checkpoint-writer.lock";
    private const int WindowsSharingViolation = unchecked((int)0x80070020);
    private const int LinuxWouldBlock = 11; // EWOULDBLOCK (EAGAIN).
    private const int LockExclusiveNonblocking = 2 | 4; // Linux LOCK_EX | LOCK_NB.

    internal static void RequireSupportedPlatform(OSPlatform platform)
    {
        if (platform != OSPlatform.Windows && platform != OSPlatform.Linux)
            throw new PlatformNotSupportedException("Checkpoint writer locking is unavailable.");
    }

    public IDisposable? TryAcquire(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool linux = OperatingSystem.IsLinux();
        OSPlatform platform = linux ? OSPlatform.Linux : OperatingSystem.IsWindows() ? OSPlatform.Windows : default;
        RequireSupportedPlatform(platform);

        string path = Path.Combine(captureRoot, FileName);
        LocalCapturePath.CheckOrdinaryPath(path, allowMissing: true);
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(captureRoot);
        LocalCapturePath.CheckOrdinaryPath(path, allowMissing: true);

        SafeFileHandle? handle = null;
        try
        {
            try { handle = File.OpenHandle(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when (ex.HResult == (linux ? LinuxWouldBlock : WindowsSharingViolation))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }

            // BCL file sharing on Unix is best-effort and can be disabled by
            // configuration. Explicitly prove the lock on this same descriptor.
            if (linux && Flock(handle, LockExclusiveNonblocking) != 0)
            {
                int error = Marshal.GetLastPInvokeError();
                cancellationToken.ThrowIfCancellationRequested();
                if (error == LinuxWouldBlock) return null;
                throw new IOException("The checkpoint writer lock is unavailable.");
            }

            const FileAttributes rejected = FileAttributes.Directory | FileAttributes.Device |
                FileAttributes.ReparsePoint | FileAttributes.Offline;
            if ((File.GetAttributes(handle) & rejected) != 0 || RandomAccess.GetLength(handle) != 0)
                throw new IOException("The checkpoint writer lock is not an empty ordinary file.");

            cancellationToken.ThrowIfCancellationRequested();
            var borrowed = handle;
            handle = null; // The returned handle alone owns the lease until disposed.
            return borrowed;
        }
        finally
        {
            handle?.Dispose();
        }
    }

    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int Flock(SafeFileHandle handle, int operation);
}
