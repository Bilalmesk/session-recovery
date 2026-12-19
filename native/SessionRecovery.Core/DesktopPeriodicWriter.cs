using System.Runtime.InteropServices;
using System.Text;

namespace SessionRecovery.Core;

internal static class DesktopConditions
{
    [DllImport("user32.dll")] private static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(nint handle, int index, StringBuilder value, uint size, out uint required);
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte Ac, Flags, Percent, Saver;
        public uint Remaining, Full;
    }
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);

    internal static bool MayCapture()=>MayCapture(null);
    internal static bool MayCapture(DesktopTuning? tuning)
    {
        if (!OperatingSystem.IsWindows() || !Environment.UserInteractive ||
            !GetSystemPowerStatus(out var power) || (power.Ac == 0 && (power.Percent <= (tuning?.BatteryPercent??20) || power.Saver == 1)))
            return false;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (Path.GetPathRoot(local) is not { Length: 3 } root ||
            new DriveInfo(root).AvailableFreeSpace < (tuning?.FreeMiB??200) * 1024L * 1024) return false;
        var input = OpenInputDesktop(0, false, 1);
        if (input == 0) return false;
        try
        {
            var name = new StringBuilder(128);
            return GetUserObjectInformation(input, 2, name, 256, out _) &&
                string.Equals(name.ToString(), "Default", StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseDesktop(input); }
    }
}

internal sealed class DesktopPeriodicWriter(LocalCaptureService service, LocalCaptureStore store,
    LocalCaptureTarget[] approved, Func<LocalCaptureTarget, bool> verify, Func<bool> allowed, TimeProvider clock)
    : IAutomaticCheckpointWriter
{
    internal static LocalCaptureTarget[] ActiveSelection(IEnumerable<LocalCaptureTarget> scope,
        IReadOnlyList<LocalCaptureTarget> observed) =>
        scope.Select(target => observed.FirstOrDefault(entry =>
            target.Path == entry.Path && entry.Kind == target.Kind &&
            target.Context?.Resources == entry.Context?.Resources && target.Context?.Browser == entry.Context?.Browser))
            .OfType<LocalCaptureTarget>().Distinct().ToArray();

    public async ValueTask<CheckpointResult> WriteAsync(CheckpointReason reason, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!store.IsDesktopTest || !allowed()) return CheckpointResult.Blocked;
        LocalCaptureDraft draft;
        try { draft = await service.DiscoverAsync(token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
        { return CheckpointResult.Blocked; }
        var selected = ActiveSelection(approved, draft.Targets);
        if (selected.Length == 0) return CheckpointResult.Unchanged;
        if (!service.AllowedByCurrentRules(selected) || !selected.All(verify) || !allowed()) return CheckpointResult.Blocked;
        token.ThrowIfCancellationRequested();
        return store.SaveDesktopCheckpoint(selected, clock.GetUtcNow(), token);
    }
}
