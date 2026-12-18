using System.Diagnostics;
using System.IO;

internal static class HostedInstallScope
{
    internal static void RequireHost()
    {
        static string? Get(string name) => Environment.GetEnvironmentVariable(name);
        if (!OperatingSystem.IsWindows() || !Environment.UserInteractive ||
            Get("GITHUB_ACTIONS") != "true" || Get("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Get("RUNNER_OS") != "Windows" || Get("GITHUB_EVENT_NAME") != "pull_request" ||
            (Get("GITHUB_HEAD_REF") != "bilalmesk/native-preview-ci" &&
             !(Get("GITHUB_HEAD_REF") == "codex/native-recovery-integration" &&
             Get("GITHUB_BASE_REF") == "main" && Get("GITHUB_JOB") == "integration" &&
             Get("GITHUB_WORKFLOW_REF") == "Bilalmesk/session-recovery/.github/workflows/native-integration.yml@" + Get("GITHUB_REF"))) ||
            !string.Equals(Get("GITHUB_REPOSITORY"), "Bilalmesk/session-recovery", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Installed smoke requires the exact disposable hosted Windows fixture.");

        using var current = Process.GetCurrentProcess();
        if (current.SessionId == 0)
            throw new InvalidOperationException("The installed preview must run on an interactive desktop.");
    }

    internal static string Require()
    {
        RequireHost();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local) || !Path.IsPathFullyQualified(local))
            throw new InvalidOperationException("Missing disposable local app-data root.");
        var directory = Path.Combine(local, "Bilalmesk", "Session Recovery Preview");
        var app = Path.Combine(directory, "SessionRecovery.Preview.exe");
        foreach (var path in new[] { local, Path.Combine(local, "Bilalmesk"), directory, app, Path.Combine(directory, "Samples") })
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Installed smoke cannot follow a reparse point.");
        var samples = Path.Combine(directory, "Samples");
        string[] exact =
        [
            "session-20261211-080000.json",
            "session-20261212-185000.json",
            "session-20261213-090000.json",
            "session-20261213-161500.json"
        ];
        var actual = Directory.EnumerateFileSystemEntries(samples).Order(StringComparer.Ordinal).ToArray();
        if (!actual.Select(Path.GetFileName).SequenceEqual(exact, StringComparer.Ordinal) || actual.Any(path =>
            (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0))
            throw new InvalidOperationException("The installed smoke requires the four direct synthetic samples.");
        return directory;
    }
}
