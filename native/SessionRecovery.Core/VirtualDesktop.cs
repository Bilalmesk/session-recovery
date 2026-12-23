using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SessionRecovery.Core;

[SupportedOSPlatform("windows")]
internal static class VirtualDesktop
{
    [ComImport,Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(nint hwnd,out int current);
        [PreserveSig] int GetWindowDesktopId(nint hwnd,out Guid desktop);
        [PreserveSig] int MoveWindowToDesktop(nint hwnd,ref Guid desktop);
    }
    [ComImport,Guid("aa509086-5ca9-4c25-b814-4ce35a3a0e10")]
    private class Manager { }

    internal static Guid? Read(nint window)
    {
        try
        {
            var manager=(IManager)new Manager();
            return manager.GetWindowDesktopId(window,out var id)==0 && id!=Guid.Empty?id:null;
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) {return null;}
    }

    internal static DesktopPlacementStatus TryPlace(nint window,Guid desktop)
    {
        try
        {
            if(desktop==Guid.Empty || !DesktopPreferenceStore.ForCurrentUser().Read().Protection.VirtualDesktops) return DesktopPlacementStatus.Unavailable;
            var manager=(IManager)new Manager();
            if(manager.GetWindowDesktopId(window,out var current)!=0 || current==Guid.Empty)
                return DesktopPlacementStatus.Unavailable;
            if(current==desktop) return DesktopPlacementStatus.Verified;
            // The COM call acknowledges a request, not where the window ended.
            var destination=desktop;
            if(manager.MoveWindowToDesktop(window,ref destination)!=0) return DesktopPlacementStatus.Unverified;
            return manager.GetWindowDesktopId(window,out var observed)==0 && observed==desktop
                ? DesktopPlacementStatus.Verified : DesktopPlacementStatus.Unverified;
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { return DesktopPlacementStatus.Unavailable; }
    }
}
