using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SessionRecovery.Core;

/// <summary>
/// Reads what a window itself says about its identity and its unsaved work, under a
/// budget it cannot exceed. A wedged app is the design constraint, not an edge case: the
/// whole read runs on its own thread and is abandoned at the deadline, so one window that
/// stopped answering costs the capture a fixed wait and never the whole scan. An
/// abandoned read reports <see cref="WindowDocumentState.Unreadable"/> - it is unknown,
/// which is not the same fact as clean.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowProbe
{
    // A healthy app answers in single-digit milliseconds. The first read in a process
    // pays for loading the automation client, so it gets a longer budget once.
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan FirstBudget = TimeSpan.FromSeconds(2);
    private static int warmed;

    internal static WindowEvidence Read(nint window, string image, bool captionMarked)
    {
        string app = BrowserProfiles.Leaf(image);
        TimeSpan budget = Interlocked.Exchange(ref warmed, 1) == 0 ? FirstBudget : Budget;
        var slot = new Slot();
        var worker = new Thread(() =>
        {
            try { slot.Value = Probe(window, app, captionMarked); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
        })
        { IsBackground = true, Name = "Session Recovery window identity" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
        if (!worker.Join(budget))
            return new WindowEvidence
            {
                Identity = WindowIdentitySource.Title, Document = WindowDocumentState.Unreadable, App = app,
                Basis = FormattableString.Invariant(
                    $"This window did not answer within {budget.TotalMilliseconds:0} ms, so its unsaved state is unknown, not saved.")
            };
        if (slot.Value is { } evidence) return evidence;
        return new WindowEvidence
        {
            Identity = WindowIdentitySource.Title, Document = WindowDocumentState.Unreadable, App = app,
            Basis = "Windows did not describe this window, so its unsaved state is unknown, not saved."
        };
    }

    private sealed class Slot
    {
        internal WindowEvidence? Value;
    }

    private static WindowEvidence Probe(nint window, string app, bool captionMarked)
    {
        _ = CoInitializeEx(0, 0 /* COINIT_MULTITHREADED */);
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("FF48DBA4-60EF-4201-AA87-54103EEF594E"), throwOnError: true)!;
            var automation = (IUIAutomation)Activator.CreateInstance(type)!;
            if (automation.ElementFromHandle(window, out var element) != 0 || element is null)
                return Unreadable(app, "Windows did not describe this window, so its unsaved state is unknown, not saved.");
            string name = Text(element, 30005 /* UIA_NamePropertyId */);
            string id = Text(element, 30011 /* UIA_AutomationIdPropertyId */);
            string windowClass = Text(element, 30012 /* UIA_ClassNamePropertyId */);
            bool identified = id.Length != 0;
            bool nameMarked = WindowRecovery.HasMarker(name);
            var identity = identified ? WindowIdentitySource.Automation : WindowIdentitySource.Title;
            if (captionMarked || nameMarked)
                return new WindowEvidence
                {
                    Identity = identity, AutomationId = Null(id), WindowClass = Null(windowClass), App = app,
                    Document = WindowDocumentState.Dirty,
                    Basis = nameMarked && captionMarked
                        ? "The app's own window name marks unsaved changes."
                        : nameMarked
                            ? "The app's own window name marks unsaved changes; the window caption does not."
                            : "Only the window caption marks unsaved changes; the app's own name does not."
                };
            return new WindowEvidence
            {
                Identity = identity, AutomationId = Null(id), WindowClass = Null(windowClass), App = app,
                Document = WindowDocumentState.CleanNoSignal,
                Basis = identified
                    ? "Readable, and this app reports nothing about its document state: no signal, not saved."
                    : "Readable by caption only, and this window reports nothing about its document state: no signal, not saved."
            };
        }
        finally { CoUninitialize(); }
    }

    private static WindowEvidence Unreadable(string app, string basis) => new()
    { Identity = WindowIdentitySource.Title, Document = WindowDocumentState.Unreadable, App = app, Basis = basis };

    private static string? Null(string value) => value.Length == 0 ? null : value;

    private static string Text(IUIAutomationElement element, int property)
    {
        try
        {
            if (element.GetCurrentPropertyValue(property, out object? value) != 0 || value is not string text) return "";
            // Identity is a label, not a document: keep it short and refuse control text.
            return text.Length > 300 || text.Any(char.IsControl) ? "" : text;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or NotSupportedException
            or MarshalDirectiveException or ArgumentException) { return ""; }
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint model);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();

    [ComImport, Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        [PreserveSig] int CompareElements(nint first, nint second, out int same);
        [PreserveSig] int CompareRuntimeIds(nint first, nint second, out int same);
        [PreserveSig] int GetRootElement(out IUIAutomationElement element);
        [PreserveSig] int ElementFromHandle(nint window, out IUIAutomationElement element);
    }

    [ComImport, Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        [PreserveSig] int SetFocus();
        [PreserveSig] int GetRuntimeId(out nint runtimeId);
        [PreserveSig] int FindFirst(int scope, nint condition, out IUIAutomationElement found);
        [PreserveSig] int FindAll(int scope, nint condition, out nint found);
        [PreserveSig] int FindFirstBuildCache(int scope, nint condition, nint cache, out IUIAutomationElement found);
        [PreserveSig] int FindAllBuildCache(int scope, nint condition, nint cache, out nint found);
        [PreserveSig] int BuildUpdatedCache(nint cache, out IUIAutomationElement updated);
        [PreserveSig] int GetCurrentPropertyValue(int property, [MarshalAs(UnmanagedType.Struct)] out object? value);
    }
}
