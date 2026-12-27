using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.RegularExpressions;

// A proof-only current-runner capability. This neither seeds a capture nor
// invokes Studio. In particular it does not substitute another LSA session,
// change a token or report the account as a genuine disposable standard user.
internal static class WindowsArmLogonCapability
{
    internal static bool HostedRoute(Func<string,string?> get)
    {
        string? reference=get("GITHUB_REF");
        return get("GITHUB_ACTIONS")=="true" &&
            get("RUNNER_ENVIRONMENT")=="github-hosted" &&
            get("RUNNER_OS")=="Windows" &&
            get("RUNNER_ARCH")=="ARM64" &&
            get("GITHUB_REPOSITORY")=="Bilalmesk/session-recovery" &&
            get("GITHUB_EVENT_NAME")=="pull_request" &&
            get("GITHUB_JOB")=="windows11-arm-client" &&
            get("GITHUB_HEAD_REF")=="dot/windows11-arm-client-lab" &&
            get("GITHUB_BASE_REF")=="main" &&
            reference!=null && Regex.IsMatch(reference,@"\Arefs/pull/[1-9][0-9]*/merge\z",RegexOptions.CultureInvariant) &&
            get("GITHUB_WORKFLOW_REF")=="Bilalmesk/session-recovery/.github/workflows/windows11-arm-client-lab.yml@"+reference &&
            get("GITHUB_SHA") is string sha && Regex.IsMatch(sha,@"\A[0-9a-f]{40}\z",RegexOptions.CultureInvariant);
    }

    internal static int ScopeRefused()
    {
        Console.WriteLine("W03 ArmRunnerScope 0");
        return 1;
    }

    [SupportedOSPlatform("windows")]
    internal static int Run()
    {
        bool adminToken;
        try
        {
            using var process=Process.GetCurrentProcess();
            if(!HostedRoute(Environment.GetEnvironmentVariable) ||
                !(RuntimeInformation.OSArchitecture==Architecture.Arm64 &&
                  RuntimeInformation.ProcessArchitecture==Architecture.Arm64 &&
                  Environment.Is64BitProcess && IntPtr.Size==8 &&
                  Environment.UserInteractive && process.SessionId>0))
                return ScopeRefused();
            using var identity=WindowsIdentity.GetCurrent();
            adminToken=new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch(Exception) { return ScopeRefused(); }
        Console.WriteLine("W03 ArmRunnerScope 1");
        // This labels the effective token only, never a standard-account claim.
        Console.WriteLine(adminToken?"W03 ArmRunnerAdminToken 1":"W03 ArmRunnerAdminToken 0");
        var gate=StartupOfferLab.Gate.Process;
        try
        {
            // OwnLogon independently observes the exact own primary process
            // token and compares the real production reader's result. Discard
            // the returned evidence; no identity, numeric session, or clock.
            _=StartupOfferLab.OwnLogon(ref gate);
        }
        catch(Exception)
        {
            Console.WriteLine($"W03 ArmRunnerFailure{gate} 0");
            Console.WriteLine("W03 ArmRunnerOwnLogon 0");
            return 1;
        }
        Console.WriteLine("W03 ArmRunnerOwnLogon 1");
        Console.WriteLine("W03 ArmRunnerComplete 1");
        return 0;
    }

    // Pure route controls; never reassign process env or invoke Windows APIs.
    internal static void CheckRouteContracts(Action<bool,string> check)
    {
        var expected=new Dictionary<string,string>(StringComparer.Ordinal) {
            ["GITHUB_ACTIONS"]="true", ["RUNNER_ENVIRONMENT"]="github-hosted",
            ["RUNNER_OS"]="Windows", ["RUNNER_ARCH"]="ARM64",
            ["GITHUB_REPOSITORY"]="Bilalmesk/session-recovery", ["GITHUB_EVENT_NAME"]="pull_request",
            ["GITHUB_JOB"]="windows11-arm-client", ["GITHUB_HEAD_REF"]="dot/windows11-arm-client-lab",
            ["GITHUB_BASE_REF"]="main", ["GITHUB_REF"]="refs/pull/55/merge",
            ["GITHUB_WORKFLOW_REF"]="Bilalmesk/session-recovery/.github/workflows/windows11-arm-client-lab.yml@refs/pull/55/merge",
            ["GITHUB_SHA"]=new string('a',40)
        };
        bool Allows(Dictionary<string,string> route)=>HostedRoute(key=>route.GetValueOrDefault(key));
        check(Allows(expected),"ARM own-runner synthetic exact route allowed");
        foreach(var key in expected.Keys)
        {
            var missing=new Dictionary<string,string>(expected,StringComparer.Ordinal);
            missing.Remove(key);
            check(!Allows(missing),"ARM own-runner missing route field denied");
            var changed=new Dictionary<string,string>(expected,StringComparer.Ordinal) { [key]="invalid" };
            check(!Allows(changed),"ARM own-runner changed route field denied");
        }
        var wrong=new Dictionary<string,string>(expected,StringComparer.Ordinal){
            ["GITHUB_WORKFLOW_REF"]="Bilalmesk/session-recovery/.github/workflows/windows11-arm-studio-lab.yml@refs/pull/55/merge"
        };
        check(!Allows(wrong),"ARM own-runner sibling workflow denied");
        wrong=new Dictionary<string,string>(expected,StringComparer.Ordinal){["GITHUB_REF"]="refs/pull/55/merge\n"};
        check(!Allows(wrong),"ARM own-runner multiline ref denied");
        wrong=new Dictionary<string,string>(expected,StringComparer.Ordinal){["GITHUB_SHA"]=new string('a',40)+"\n"};
        check(!Allows(wrong),"ARM own-runner multiline SHA denied");
    }
}
