using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SessionRecovery.Presentation;

public enum DesktopTestCaptureObservation { Unknown, NotRun, SavedShown, UnavailableShown }
public enum DesktopTestRestoreObservation { Unknown, NotRun, ReviewOnly, Declined, Confirmed }
public enum DesktopTestVisibleObservation { Unknown, NotObserved, NothingOpened, SomeOpened, ExpectedOpened }

public readonly record struct DesktopTestOperatorNotes(
    DesktopTestCaptureObservation Capture,
    DesktopTestRestoreObservation Restore,
    DesktopTestVisibleObservation Visible);

public readonly record struct DesktopTestReportRuntime(
    bool IsWindows, Version? OsVersion, Version? RuntimeVersion,
    Architecture OsArchitecture, Architecture ProcessArchitecture)
{
    public static DesktopTestReportRuntime Current() =>
        new(OperatingSystem.IsWindows(), Environment.OSVersion.Version, Environment.Version,
            RuntimeInformation.OSArchitecture, RuntimeInformation.ProcessArchitecture);
}

public sealed class DesktopTestSupportPreview
{
    internal DesktopTestSupportPreview(string text) => Text = text;
    public string Text { get; }
}

/// <summary>One UI-thread review. A preview is never evidence for a different dialog or attempt.</summary>
public sealed class DesktopTestSupportReview
{
    private const string DesktopTestAssembly = "SessionRecovery.DesktopTest";
    private DesktopTestSupportPreview? _current;
    private bool _retired;

    public DesktopTestSupportPreview? Generate(Assembly loadedApplication,
        DesktopTestReportRuntime runtime, DesktopTestOperatorNotes notes)
    {
        if (_retired) return null;
        Invalidate();
        var identity = BuildIdentity(loadedApplication);
        string capture = notes.Capture switch
        {
            DesktopTestCaptureObservation.NotRun => "not run",
            DesktopTestCaptureObservation.SavedShown => "saved on screen",
            DesktopTestCaptureObservation.UnavailableShown => "unavailable on screen",
            _ => "unknown"
        };
        string restore = notes.Restore switch
        {
            DesktopTestRestoreObservation.NotRun => "not run",
            DesktopTestRestoreObservation.ReviewOnly => "review shown, not confirmed",
            DesktopTestRestoreObservation.Declined => "declined on screen",
            DesktopTestRestoreObservation.Confirmed => "confirmed on screen",
            _ => "unknown"
        };
        string visible = notes.Visible == DesktopTestVisibleObservation.NotObserved ? "not observed"
            : notes.Restore != DesktopTestRestoreObservation.Confirmed ? "unknown"
            : notes.Visible switch
            {
                DesktopTestVisibleObservation.NothingOpened => "nothing opened",
                DesktopTestVisibleObservation.SomeOpened => "some opened",
                DesktopTestVisibleObservation.ExpectedOpened => "expected items opened",
                _ => "unknown"
            };
        var osVersion = runtime.OsVersion;
        var runtimeVersion = runtime.RuntimeVersion;
        string windows = runtime.IsWindows && osVersion is { Major: 10, Minor: 0, Build: >= 0 and <= 999999 }
            ? osVersion.Build.ToString(CultureInfo.InvariantCulture) : "unknown";
        string dotnet = runtimeVersion is { Major: > 0 and <= 100, Minor: >= 0 and <= 999, Build: >= 0 and <= 999 }
            ? runtimeVersion.ToString(3) : "unknown";

        // All lines come from fixed labels, closed states, bounded integers, or
        // the shortened Source Link revision confirmed on the loaded assembly.
        // This input has no app receipt/attempt carrier or arbitrary user text.
        _current = new(string.Join("\n",
            "Session Recovery Desktop Test support report v1",
            $"App version: {identity.Version}",
            $"Build revision: {identity.Revision}",
            $"Windows build: {windows}",
            $".NET runtime: {dotnet}",
            $"OS architecture: {ArchitectureName(runtime.OsArchitecture)}",
            $"Process architecture: {ArchitectureName(runtime.ProcessArchitecture)}",
            "Support screen: capture history",
            $"Capture (your observation): {capture}",
            $"Restore confirmation (your observation): {restore}",
            $"Visible outcome (your observation): {visible}",
            "Windows launch request: unknown (no bound attempt)",
            "Verified restore receipt: unknown (no bound attempt)") + "\n");
        return _current;
    }

    public string? TextForCopy(DesktopTestSupportPreview? reviewed) =>
        !_retired && reviewed is not null && ReferenceEquals(_current, reviewed) ? reviewed.Text : null;

    public void Invalidate() => _current = null;

    public void Retire()
    {
        _retired = true;
        Invalidate();
    }

    private static string ArchitectureName(Architecture architecture) => architecture switch
    {
        Architecture.X64 => "x64",
        Architecture.X86 => "x86",
        Architecture.Arm64 => "arm64",
        Architecture.Arm => "arm",
        _ => "unknown"
    };

    private static (string Version, string Revision) BuildIdentity(Assembly loadedApplication)
    {
        var loaded = loadedApplication.GetName();
        if (!string.Equals(loaded.Name, DesktopTestAssembly, StringComparison.Ordinal) ||
            loaded.Version is not { Major: >= 0 and <= 9999, Minor: >= 0 and <= 9999,
                Build: >= 0 and <= 9999, Revision: >= 0 and <= 9999 } assemblyVersion)
            return ("unknown", "unknown");

        string version = assemblyVersion.ToString(4);
        string? informational = null;
        try
        {
            informational = loadedApplication.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion;
        }
        catch (Exception ex) when (ex is AmbiguousMatchException or CustomAttributeFormatException)
        {
            // Malformed assembly metadata does not authorize a revision.
        }
        if (informational is null or { Length: > 70 }) return (version, "unknown");
        int separator = informational.IndexOf('+', StringComparison.Ordinal);
        if (separator <= 0 || informational.Length - separator - 1 != 40)
            return (version, "unknown");

        // Accept only the simple numeric SDK version, and require it to agree
        // with this same assembly before emitting any Git hint.
        ReadOnlySpan<char> stamped = informational.AsSpan(0, separator);
        if (!stamped.SequenceEqual(version) &&
            (assemblyVersion.Revision != 0 || !stamped.SequenceEqual(assemblyVersion.ToString(3))))
            return (version, "unknown");
        ReadOnlySpan<char> revision = informational.AsSpan(separator + 1);
        foreach (char value in revision)
            if (value is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                return (version, "unknown");
        return (version, revision[..12].ToString());
    }
}
