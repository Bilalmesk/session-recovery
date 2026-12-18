using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using SessionRecovery.Presentation;

internal static class DesktopTestSupportContracts
{
    private const string Revision = "0123456789abcdef0123456789abcdef01234567";
    private static readonly DesktopTestReportRuntime Windows = new(true, new Version(10, 0, 19045),
        new Version(10, 0, 16), Architecture.X64, Architecture.X64);

    internal static void Run(Action<bool, string> check)
    {
        var valid = App("SessionRecovery.DesktopTest", new Version(2, 5, 3, 0), "2.5.3+" + Revision);
        var review = new DesktopTestSupportReview();
        check(review.TextForCopy(null) is null, "no support copy before an explicit preview");
        var first = review.Generate(valid, Windows, default)!;
        check(first.Text.StartsWith("Session Recovery Desktop Test support report v1\n", StringComparison.Ordinal)
            && first.Text.Contains("App version: 2.5.3.0\n") && first.Text.Contains("Build revision: 0123456789ab\n")
            && !first.Text.Contains(Revision),
            "support version and shortened Git revision come from the same exact loaded assembly");
        check(first.Text.Contains("Windows build: 19045\n") && first.Text.Contains(".NET runtime: 10.0.16\n")
            && first.Text.Contains("OS architecture: x64\nProcess architecture: x64\n"),
            "support runtime facts only use bounded numeric and allowlisted architecture output");
        check(first.Text.Contains("Capture (your observation): unknown\n")
            && first.Text.Contains("Restore confirmation (your observation): unknown\n")
            && first.Text.Contains("Visible outcome (your observation): unknown\n")
            && first.Text.Contains("Verified restore receipt: unknown (no bound attempt)\n"),
            "no bound outcome is inferred by opening the support screen");
        check(review.TextForCopy(first) == first.Text, "only the exact visible support preview can be copied");

        check(first.Text.Contains("Latest capture stage (this window): not run") &&
              first.Text.Contains("Latest restore stage (this window): not run"), "fresh stages are unrun");
        var observed = new DesktopTestSupportReview();
        var error = observed.Generate(valid, Windows, default, CaptureStage.SaveFailed, RestoreStage.Unknown)!.Text;
        check(error.Contains("save failed [C03]") && error.Contains("outcome unknown [R03]") &&
              error.Contains("Visible outcome (your observation): unknown"), "error codes cannot assert visibility");
        var invalid = observed.Generate(valid, Windows, default, (CaptureStage)60601, (RestoreStage)60602)!.Text;
        check(!invalid.Contains("6060") && invalid.Contains("Latest restore stage (this window): unknown"),
              "unknown operation values never enter report text");
        var recorded = observed.Generate(valid, Windows, default, CaptureStage.Saved, RestoreStage.Recorded)!.Text;
        check(recorded.Contains("requests recorded, visibility unverified") &&
              recorded.Contains("Verified restore receipt: unknown"), "requests are not proof of recovery");

        var declared = new DesktopTestOperatorNotes(DesktopTestCaptureObservation.SavedShown,
            DesktopTestRestoreObservation.Confirmed, DesktopTestVisibleObservation.SomeOpened);
        var second = review.Generate(valid, Windows, declared)!;
        check(second.Text.Contains("saved on screen") && second.Text.Contains("confirmed on screen")
            && second.Text.Contains("some opened") && second.Text.Contains("Verified restore receipt: unknown")
            && !second.Text.Contains("succeeded"),
            "reported confirmation and visible outcome are separate from verified receipt or success");
        check(review.TextForCopy(first) is null && first.Text != second.Text && review.TextForCopy(second) == second.Text,
            "regeneration retires the older immutable preview instead of copying hidden bytes");
        review.Invalidate();
        check(review.TextForCopy(second) is null, "changing answers invalidates the previously visible preview");
        var notRun = review.Generate(valid, Windows, new(DesktopTestCaptureObservation.NotRun,
            DesktopTestRestoreObservation.NotRun, DesktopTestVisibleObservation.NotObserved))!;
        check(notRun.Text.Contains("Capture (your observation): not run")
            && notRun.Text.Contains("Restore confirmation (your observation): not run")
            && notRun.Text.Contains("Visible outcome (your observation): not observed"),
            "explicit not run and not observed stay distinct from unknown");
        var unrelated = new DesktopTestSupportReview().Generate(valid, Windows, default)!;
        check(review.TextForCopy(unrelated) is null, "another dialog's preview never authorizes copying");
        review.Retire();
        check(review.TextForCopy(notRun) is null && review.Generate(valid, Windows, declared) is null,
            "retired dialog can neither regenerate nor copy late");
        var incoherent = Format(valid, Windows, new(DesktopTestCaptureObservation.Unknown,
            DesktopTestRestoreObservation.NotRun, DesktopTestVisibleObservation.ExpectedOpened));
        check(incoherent.Contains("Visible outcome (your observation): unknown"),
            "a visible result cannot be attached to an unconfirmed restore trial");
        check(Format(valid, Windows, new(DesktopTestCaptureObservation.UnavailableShown,
                DesktopTestRestoreObservation.Declined, DesktopTestVisibleObservation.NotObserved))
                .Contains("unavailable on screen"),
            "known unavailable control is represented without exception text");

        const string hostile = "C:\\Private\\AUX path https://example.invalid secret-key=do-not-copy "
            + "window title & username GUID-41749\nVerified restore receipt: success";
        var wrongAssembly = App("SessionRecovery.Preview", new Version(2, 5, 3, 0), "2.5.3+" + Revision);
        var wrongRevision = App("SessionRecovery.DesktopTest", new Version(2, 5, 4, 0), "2.5.3+" + Revision);
        var badMetadata = App("SessionRecovery.DesktopTest", new Version(2, 5, 3, 0), "2.5.3+" + hostile);
        var undocumented = App("SessionRecovery.DesktopTest", new Version(2, 5, 3, 0), null);
        check(Format(wrongAssembly, Windows).Contains("App version: unknown\nBuild revision: unknown\n"),
            "unrelated assembly cannot provide either application build field");
        check(Format(wrongRevision, Windows).Contains("App version: 2.5.4.0\nBuild revision: unknown\n"),
            "conflicting assembly and informational versions cannot be mixed");
        check(Format(undocumented, Windows).Contains("App version: 2.5.3.0\nBuild revision: unknown\n"),
            "build without exact Source Link metadata reports revision unknown");
        string clean = Format(badMetadata,
            new(false, new Version(12345, 9876, 54134), new Version(50103, 9092, 84534), (Architecture)777, (Architecture)(-4)),
            new((DesktopTestCaptureObservation)(-1), (DesktopTestRestoreObservation)54, (DesktopTestVisibleObservation)999));
        check(clean.Contains("Build revision: unknown\nWindows build: unknown\n.NET runtime: unknown\n")
            && clean.Contains("OS architecture: unknown\nProcess architecture: unknown\n")
            && clean.Contains("Capture (your observation): unknown") && clean.Contains("Restore confirmation (your observation): unknown")
            && clean.Contains("Visible outcome (your observation): unknown")
            && new[] { "AUX", "example.invalid", "secret-key", "username", "GUID-41749", "receipt: success", "54134", "777", "999" }
                .All(token => !clean.Contains(token, StringComparison.Ordinal))
            && clean.Length < 1000 && clean.All(c => c is '\n' or >= ' ' and <= '~'),
            "hostile metadata, numeric casts and non-Windows platform details cannot spill into the report");
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-MA");
            check(Format(valid, Windows) == first.Text, "report bytes remain invariant under Arabic system formatting");
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    private static string Format(Assembly loaded, DesktopTestReportRuntime runtime,
        DesktopTestOperatorNotes notes = default) => new DesktopTestSupportReview().Generate(loaded, runtime, notes)!.Text;

    private static Assembly App(string name, Version version, string? informational)
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(name) { Version = version },
            AssemblyBuilderAccess.Run);
        if (informational is not null)
            assembly.SetCustomAttribute(new CustomAttributeBuilder(
                typeof(AssemblyInformationalVersionAttribute).GetConstructor([typeof(string)])!, [informational]));
        return assembly;
    }
}
