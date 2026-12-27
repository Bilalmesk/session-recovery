using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace SessionRecovery.Core;

/// <summary>Read only this process token's own Windows logon time; never enumerate sessions.</summary>
public static class CurrentUserLogonTime
{
    public static DateTimeOffset? Read(DateTimeOffset started)
    {
        if(!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) return null;
        try { return NativeLayoutValid ? ReadWindows(started) : null; }
        catch(Exception ex) when(ex is not OutOfMemoryException) { return null; }
    }

    // Only actual interactive logon sessions qualify. Unlock, network or task
    // logons, mismatched identities/sessions and missing or future times do not.
    internal static DateTimeOffset? Validate(long filetime,uint type,bool sameAuthenticationId,
        bool sameSid,int session,uint reportedSession,DateTimeOffset started)
    {
        if(type is not (2 or 10 or 11 or 12) || !sameAuthenticationId || !sameSid || session<=0 ||
            reportedSession!=(uint)session || filetime<=0) return null;
        try
        {
            var time=DateTimeOffset.FromFileTime(filetime).ToUniversalTime();
            return time>DateTimeOffset.UnixEpoch && time<=started?time:null;
        }
        catch(ArgumentOutOfRangeException) { return null; }
    }

    [SupportedOSPlatform("windows")]
    private static DateTimeOffset? ReadWindows(DateTimeOffset started)
    {
        if(!Environment.UserInteractive) return null;
        using var process=Process.GetCurrentProcess();
        int session=process.SessionId;
        if(session<=0) return null;
        bool opened=OpenProcessToken(process.Handle,TokenQuery,out var token);
        using(token)
        {
            if(!opened || token.IsInvalid) return null;
            uint length=(uint)Marshal.SizeOf<TokenStatistics>();
            if(!GetTokenInformation(token,TokenStatisticsClass,out var stats,length,out uint used) ||
                used!=length || stats.TokenType!=1) return null;
            var id=stats.AuthenticationId;
            if(id.Low==0 && id.High==0) return null;
            using var identity=new WindowsIdentity(token.DangerousGetHandle());
            nint buffer=0;
            try
            {
                if(LsaGetLogonSessionData(ref id,out buffer)!=0 || buffer==0) return null;
                // The API returns its allocated structure. Inspect only the
                // fixed prefix through LogonTime, never the returned strings.
                uint size=unchecked((uint)Marshal.ReadInt32(buffer));
                if(!ValidPrefixSize(size)) return null;
                var data=Marshal.PtrToStructure<LogonPrefix>(buffer);
                if(data.Size!=size) return null;
                bool sameId=data.LogonId.Equals(stats.AuthenticationId);
                bool sameSid=sameId && data.Session==(uint)session && SameOwner(data.Sid,identity.User);
                return Validate(data.LogonTime,data.LogonType,sameId,sameSid,session,data.Session,started);
            }
            finally { if(buffer!=0) _=LsaFreeReturnBuffer(buffer); }
        }
    }

    // Only a complete fixed prefix is marshalled. A future unexpectedly
    // large structure fails closed rather than assuming a different ABI.
    private const uint LogonPrefixSize=88;
    internal static bool ValidPrefixSize(uint size) => size is >=LogonPrefixSize and <=4096;

    [SupportedOSPlatform("windows")]
    private static bool SameOwner(nint sid,SecurityIdentifier? owner)
    {
        // LSA supplies this SID pointer within its successful result. Never
        // dereference name strings or copy an unbounded account identifier.
        if(!(sid!=0 && owner!=null && IsValidSid(sid))) return false;
        uint length=GetLengthSid(sid);
        if(length!=(uint)owner.BinaryLength || length<SecurityIdentifier.MinBinaryLength ||
            length>SecurityIdentifier.MaxBinaryLength) return false;
        byte[] bytes=new byte[(int)length];
        try
        {
            Marshal.Copy(sid,bytes,0,bytes.Length);
            return owner.Equals(new SecurityIdentifier(bytes,0));
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    // Documented Win64 layouts (x64 and ARM64), checked before any native call.
    // TOKEN_STATISTICS and the prefix of SECURITY_LOGON_SESSION_DATA:
    // https://learn.microsoft.com/windows/win32/api/winnt/ns-winnt-token_statistics
    // https://learn.microsoft.com/windows/win32/api/ntsecapi/ns-ntsecapi-security_logon_session_data
    // LsaGetLogonSessionData permits the owner of the supplied logon session.
    internal static bool NativeLayoutValid =>
        IntPtr.Size==8 && Marshal.SizeOf<Luid>()==8 && Marshal.SizeOf<TokenStatistics>()==56 &&
        Marshal.OffsetOf<TokenStatistics>(nameof(TokenStatistics.AuthenticationId)).ToInt64()==8 &&
        Marshal.SizeOf<LsaString>()==16 && Marshal.OffsetOf<LsaString>(nameof(LsaString.Buffer)).ToInt64()==8 &&
        Marshal.SizeOf<LogonPrefix>()==LogonPrefixSize &&
        Marshal.OffsetOf<LogonPrefix>(nameof(LogonPrefix.LogonId)).ToInt64()==4 &&
        Marshal.OffsetOf<LogonPrefix>(nameof(LogonPrefix.LogonType)).ToInt64()==64 &&
        Marshal.OffsetOf<LogonPrefix>(nameof(LogonPrefix.Session)).ToInt64()==68 &&
        Marshal.OffsetOf<LogonPrefix>(nameof(LogonPrefix.Sid)).ToInt64()==72 &&
        Marshal.OffsetOf<LogonPrefix>(nameof(LogonPrefix.LogonTime)).ToInt64()==80;

    private const uint TokenQuery=0x0008;
    private const int TokenStatisticsClass=10;

    [StructLayout(LayoutKind.Sequential,Pack=8)]
    private struct Luid { internal uint Low; internal int High; }

    [StructLayout(LayoutKind.Sequential,Pack=8)]
    private struct TokenStatistics
    {
        internal Luid TokenId,AuthenticationId;
        internal long ExpirationTime;
        internal uint TokenType,ImpersonationLevel,DynamicCharged,DynamicAvailable,GroupCount,PrivilegeCount;
        internal Luid ModifiedId;
    }

    [StructLayout(LayoutKind.Sequential,Pack=8)]
    private struct LsaString
    {
        internal ushort Length,MaximumLength;
        internal nint Buffer;
    }

    [StructLayout(LayoutKind.Sequential,Pack=8)]
    private struct LogonPrefix
    {
        internal uint Size;
        internal Luid LogonId;
        internal LsaString UserName,LogonDomain,AuthenticationPackage;
        internal uint LogonType,Session;
        internal nint Sid;
        internal long LogonTime;
    }

    [DllImport("advapi32.dll",SetLastError=true)]
    private static extern bool OpenProcessToken(nint process,uint access,out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll",SetLastError=true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token,int kind,out TokenStatistics data,
        uint length,out uint used);
    [DllImport("advapi32.dll",ExactSpelling=true)]
    private static extern bool IsValidSid(nint sid);
    [DllImport("advapi32.dll",ExactSpelling=true)]
    private static extern uint GetLengthSid(nint sid);
    [DllImport("secur32.dll",ExactSpelling=true)]
    private static extern int LsaGetLogonSessionData(ref Luid logon,out nint buffer);
    [DllImport("secur32.dll",ExactSpelling=true)]
    private static extern int LsaFreeReturnBuffer(nint buffer);
}
