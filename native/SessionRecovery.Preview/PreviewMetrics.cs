using System.Diagnostics.Tracing;

namespace SessionRecovery.Preview;

// Local ETW markers for a Windows trace. No filenames, filters, URLs or identifiers.
[EventSource(Name = "SessionRecovery-Preview")]
internal sealed class PreviewMetrics : EventSource
{
    public static readonly PreviewMetrics Log = new();

    [Event(1)] public void Started() => WriteEvent(1);
    [Event(2)] public void ShellLoaded() => WriteEvent(2);
    [Event(3)] public void CatalogReady(int rows) => WriteEvent(3, rows);
    [Event(4)] public void ResultsBound(int rows) => WriteEvent(4, rows);
    [Event(5)] public void FirstContainerPrepared() => WriteEvent(5);
}
