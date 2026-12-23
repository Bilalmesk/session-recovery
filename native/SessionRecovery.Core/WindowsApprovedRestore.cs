using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SessionRecovery.Core;

[SupportedOSPlatform("windows")]
internal static class WindowsApprovedRestore
{
    private const uint ReadAttributes = 0x80;
    private const uint GenericRead = 0x80000000;
    private const uint ShareRead = 1;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const long MaxExecutableBytes = 512L * 1024 * 1024;

    internal static ApprovedRestore.ITargetLease Pin(ApprovedRestoreTarget item, CancellationToken token)
    {
        if (IsElevated()) throw new IOException("Restore requires a non-elevated Windows process.");
        var path = ValidatePath(item.Path, item.Kind, item.Context);
        if (item.Context != null && (item.Kind != ApprovedRestoreKind.Application || !item.Context.Valid(path)))
            throw new IOException("Invalid application details.");
        if(item.Kind==ApprovedRestoreKind.Application && RegisteredDesktopApp.Matches(path))
        {
            if(item.Context is {Browser:not 0} or {Resources.Length:>0} ||
                !string.Equals(RegisteredDesktopApp.Installed(),path,StringComparison.OrdinalIgnoreCase))
                throw new TargetReviewException(RestoreIssue.Missing);
            return new RegisteredDesktopApp(path,item.Context?.Position);
        }
        var pinned = new List<SafeFileHandle>();
        FileStream? exe = null;
        try
        {
            var components = new Stack<string>();
            for (string? component = path; component is not null; component = Path.GetDirectoryName(component))
                components.Push(component);
            while (components.TryPop(out string? component))
            {
                token.ThrowIfCancellationRequested();
                bool isDirectory = components.Count > 0 || item.Kind == ApprovedRestoreKind.Folder;
                var handle = Open(component, isDirectory);
                pinned.Add(handle);
                var facts = Facts(handle, isDirectory);
                // Opens each component from the root while previously opened
                // components are pinned. No following junctions or symlinks.
                var canonical = new StringBuilder(32_768);
                uint chars = GetFinalPathNameByHandle(handle, canonical, (uint)canonical.Capacity, 0);
                if (chars is 0 or >= 32_768 ||
                    !string.Equals(canonical.ToString(), @"\\?\" + component, StringComparison.OrdinalIgnoreCase))
                    throw new TargetReviewException(RestoreIssue.Linked);
                if (components.Count != 0) continue;
                var fileId = FormattableString.Invariant($"{facts.Volume:X8}:{facts.IndexHigh:X8}:{facts.IndexLow:X8}");
                string content = "";
                if (!isDirectory)
                {
                    // No sharing for writes or deletion; the same handle supplies
                    // both the PE inspection and the executable content digest.
                    exe = new FileStream(handle, FileAccess.Read);
                    if (exe.Length is <= 0 or > MaxExecutableBytes)
                        throw new TargetReviewException(RestoreIssue.Large);
                    using (var pe = new PEReader(exe, PEStreamOptions.LeaveOpen))
                        if (!pe.PEHeaders.IsExe || pe.PEHeaders.PEHeader is null)
                            throw new IOException("Restore can open executable applications only.");
                    exe.Position = 0;
                    content = HashExecutable(exe, token);
                }
                string identity = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes($"{fileId}:{content}")));
                var result = new WindowsLease(path, item.Kind, pinned, exe, identity, item.Context);
                pinned = null!;
                exe = null;
                return result;
            }
            throw new IOException("Restore target has no verified filesystem components.");
        }
        catch (BadImageFormatException error) { throw new IOException("Restore target is not an executable image.", error); }
        finally
        {
            exe?.Dispose();
            if (pinned is not null)
                foreach (var handle in pinned) handle.Dispose();
        }
    }

    private static string HashExecutable(Stream source, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int read = source.Read(buffer);
                if (read == 0) break;
                hash.AppendData(buffer.AsSpan(0, read));
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    internal static bool IsElevated()
    {
        using var process = Process.GetCurrentProcess();
        if (!OpenProcessToken(process.Handle, 0x0008, out var token))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        using (token)
        {
            if (!GetTokenInformation(token, 20 /* TokenElevation */, out uint elevation, sizeof(uint), out _))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return elevation != 0;
        }
    }

    private static readonly HashSet<string> CommandHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe", "command.exe", "powershell.exe", "powershell_ise.exe", "pwsh.exe", "wscript.exe",
        "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe", "msiexec.exe", "schtasks.exe",
        "runas.exe", "dotnet.exe", "wsl.exe", "bash.exe", "sh.exe", "zsh.exe", "fish.exe", "nu.exe",
        "python.exe", "pythonw.exe", "py.exe", "node.exe", "java.exe", "javaw.exe", "perl.exe",
        "ruby.exe", "git.exe", "git-bash.exe", "busybox.exe", "wt.exe", "windowsterminal.exe",
        "explorer.exe", "sessionrecovery.preview.exe", "sessionrecovery.exe"
    };

    private static string ValidatePath(string value, ApprovedRestoreKind kind, AppContextData? context)
    {
        var capturedKind = kind == ApprovedRestoreKind.Application
            ? LocalCaptureTargetKind.Application : LocalCaptureTargetKind.Folder;
        // In addition to ordinary Win32 names, reject display-spoofing
        // controls and punctuation used by Explorer's command-line grammar.
        if (value.Length < 4 || !LocalCapturePath.IsLocalSyntax(value, capturedKind) ||
            value.IndexOfAny([',', ';']) >= 0 || value.EnumerateRunes().Any(r =>
                Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
            throw new IOException("Restore only accepts ordinary local paths.");
        if (!string.Equals(value, Path.GetFullPath(value), StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(value[..3]).DriveType != DriveType.Fixed)
            throw new IOException("Restore requires a fixed local drive.");
        bool packagedTerminal = context is { Browser: 0, Resources.Length: > 0 } &&
            value.StartsWith(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                @"WindowsApps\Microsoft.WindowsTerminal_"),StringComparison.OrdinalIgnoreCase) &&
            value.EndsWith(@"__8wekyb3d8bbwe\WindowsTerminal.exe",StringComparison.OrdinalIgnoreCase) &&
            value.Split('\\').Length == 5;
        if (kind == ApprovedRestoreKind.Application && (!Path.GetExtension(value).Equals(".exe", StringComparison.OrdinalIgnoreCase)
                || (!packagedTerminal && CommandHosts.Contains(Path.GetFileName(value)))))
            throw new IOException("Restore does not execute scripts or command hosts.");
        return value;
    }

    private static SafeFileHandle Open(string path, bool directory)
    {
        var result = CreateFile(path, directory ? ReadAttributes : GenericRead, ShareRead, IntPtr.Zero,
            OpenExisting, OpenReparsePoint | (directory ? BackupSemantics : 0), IntPtr.Zero);
        if (result.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            result.Dispose();
            throw new Win32Exception(error);
        }
        return result;
    }

    private static FileFacts Facts(SafeFileHandle handle, bool directory)
    {
        if (!GetFileInformationByHandle(handle, out var facts))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var attributes = (FileAttributes)facts.Attributes;
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device)) != 0 ||
            attributes.HasFlag(FileAttributes.Directory) != directory ||
            (facts.IndexHigh == 0 && facts.IndexLow == 0))
            throw new TargetReviewException(RestoreIssue.Linked);
        return facts;
    }

    private static bool ExistingWindow(string path,WindowBox? placement)
    {
        var processes=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
        try
        {
            foreach(var process in processes)
                try
                {
                    if(!WindowsLocalCapture.HasRequestedWindow(process,path)) continue;
                    if(placement!=null) WindowRecovery.Apply(process,placement);
                    return true;
                }
                catch(Exception ex) when(ex is Win32Exception or InvalidOperationException or IOException) { }
            return false;
        }
        finally { foreach(var process in processes) process.Dispose(); }
    }

    private sealed class WindowsLease(string absolutePath, ApprovedRestoreKind kind,
        List<SafeFileHandle> handles, FileStream? executable, string identity, AppContextData? context) : ApprovedRestore.ITargetLease
    {
        private bool disposed;
        private Process? started;
        private string[][]? batch;
        public bool AlreadyOpen
        {
            get
            {
                if (context == null) return false;
                batch = context.Arguments(absolutePath);
                if (batch.Length == 0) return true;
                return context.Browser == 0 && context.Resources.Length == 0 &&
                    ExistingWindow(absolutePath,context.Position);
            }
        }
        public IRequestedWindow? TakeWindow()
        {
            if (started is not { } process) return null;
            started = null;
            return new RequestedWindow(process, absolutePath, context?.Position);
        }
        public string Identity { get; } = identity;

        public void Request()
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (IsElevated()) throw new IOException("Restore requires a non-elevated Windows process.");
            for (int i = 0; i < handles.Count; i++)
                _ = Facts(handles[i], i + 1 < handles.Count || kind == ApprovedRestoreKind.Folder);
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (string.IsNullOrWhiteSpace(windows) || !Path.IsPathFullyQualified(windows))
                throw new IOException("The Windows application directory is unavailable.");
            var request = new ProcessStartInfo
            {
                FileName = kind == ApprovedRestoreKind.Application ? absolutePath : Path.Combine(windows, "explorer.exe"),
                WorkingDirectory = kind==ApprovedRestoreKind.Application &&
                    Path.GetFileName(absolutePath).ToLowerInvariant() is "rustyfiles.exe" or "opencode-desktop.exe" or "opencode.exe"
                    ? Path.GetDirectoryName(absolutePath)! : windows,
                UseShellExecute = false,
                ErrorDialog = false
            };
            if (kind == ApprovedRestoreKind.Folder) request.ArgumentList.Add(absolutePath);
            foreach (var group in batch ?? new[] { Array.Empty<string>() })
            {
                if (kind == ApprovedRestoreKind.Application) request.ArgumentList.Clear();
                foreach (string argument in group) request.ArgumentList.Add(argument);
                var process = Process.Start(request) ?? throw new IOException("Windows did not acknowledge the request.");
                if (kind == ApprovedRestoreKind.Application && started == null) started = process;
                else process.Dispose();
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            started?.Dispose();
            executable?.Dispose();
            foreach (var handle in handles) handle.Dispose();
        }
    }

    internal sealed class RequestedWindow(Process process, string expected, WindowBox? saved) : IRequestedWindow
    {
        private nint candidate;
        private long firstSeen;
        public int LayoutStatus { get; private set; } = saved is null ? 0 : 6;
        public DesktopPlacementStatus DesktopStatus { get; private set; } =
            saved?.Desktop is null ? DesktopPlacementStatus.NotRequested : DesktopPlacementStatus.Unverified;
        public bool HasWindow()
        {
            // The first visible HWND can be a startup window. Each observation
            // rechecks the original process, executable, session, user and owner.
            if (!WindowsLocalCapture.HasRequestedWindow(process, expected))
            {
                candidate=0;
                return false;
            }
            if (saved == null) return true;
            var handle=process.MainWindowHandle;
            if (handle==0 || handle!=candidate)
            {
                candidate=handle;
                firstSeen=Stopwatch.GetTimestamp();
                return false;
            }
            if (Stopwatch.GetElapsedTime(firstSeen)<TimeSpan.FromMilliseconds(750)) return false;
            LayoutStatus=WindowRecovery.Apply(process,saved,out var desktopStatus);
            DesktopStatus=desktopStatus;
            if (LayoutStatus==7 || !WindowsLocalCapture.HasRequestedWindow(process,expected) ||
                process.MainWindowHandle!=candidate)
            {
                candidate=0;
                LayoutStatus=7;
                if(saved.Desktop.HasValue) DesktopStatus=DesktopPlacementStatus.Unverified;
                return false;
            }
            return true;
        }
        public void Dispose() => process.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileFacts
    {
        internal uint Attributes;
        private System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        internal uint Volume;
        private uint SizeHigh, SizeLow, Links;
        internal uint IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint capacity, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileFacts information);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeFileHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeFileHandle token, int informationClass, out uint information,
        uint length, out uint written);
}
