using SessionRecovery.Core;

namespace SessionRecovery.Preview;

internal static class DesktopTestBuild
{
#if SESSION_RECOVERY_DESKTOP_TEST
    internal static bool Active => true;
    internal static CaptureDataProfile Profile => CaptureDataProfile.DesktopTest;
#else
    internal static bool Active => false;
    internal static CaptureDataProfile Profile => CaptureDataProfile.Preview;
#endif
}
