using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace SessionRecovery.Preview;

// Opt-in only for the disposable synthetic preview. Never prints raw
// exception messages, paths, usernames, command-line values or captures.
internal static class SyntheticStartupDiagnostics
{
    private static readonly bool Enabled = !DesktopTestBuild.Active && Environment.GetCommandLineArgs().Contains("--preview-render-probe");

    [ModuleInitializer]
    internal static void Install()
    {
        if (!Enabled) return;
        AppDomain.CurrentDomain.UnhandledException += (_, failure) =>
        {
            if (failure.ExceptionObject is Exception error) Record(error);
        };
        Mark("managed entry available");
    }

    internal static void Mark(string phase)
    {
        if (!Enabled) return;
        try { Console.Error.WriteLine("SR synthetic startup: " + phase); }
        catch (IOException) { }
    }

    internal static void Record(Exception error)
    {
        if (!Enabled) return;
        for (Exception? item = error; item is not null; item = item.InnerException)
            Mark($"{item.GetType().FullName} HRESULT=0x{item.HResult:X8}");
        foreach (var frame in new StackTrace(error, fNeedFileInfo: false).GetFrames().Take(8))
            if (frame.GetMethod() is { } method)
                Mark($"{method.DeclaringType?.FullName}.{method.Name}");
    }
}
