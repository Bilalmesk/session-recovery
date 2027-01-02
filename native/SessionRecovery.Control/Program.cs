using System.Runtime.InteropServices;
using System.Text;

namespace SessionRecovery.Control;

// The command line the old product shipped as Control-SessionRecovery.ps1, as a program scripts
// and shortcuts can call directly. The pipe name, the request shape and the reply shape are the
// old ones on purpose: other people's scripts already speak them, and a renamed field would reach
// them as an error they cannot explain.
internal static class Program
{
    private const int Ok = 0;
    private const int Failed = 1;
    private const int NoRunningApp = 2;

    private const string PipeName = "SessionRecoveryControl";
    private const int PipeTimeoutMilliseconds = 2500;

    // These reach the running app. Anything else runs locally so a script still works on a clean
    // boot, which is when a person most needs it.
    private static readonly string[] OverPipe =
    [
        "snapshot", "pause", "resume", "restore-latest", "undo-restore",
        "workspace-save", "workspace-restore", "workspace-delete"
    ];

    private static readonly string[] Local =
    [
        "status", "workspaces", "storage-health", "storage-cleanup", "confidence", "drill", "verify"
    ];

    private const uint AttachParentProcess = 0xFFFFFFFF;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint processId);

    private static int Main(string[] args)
    {
        // A Windows-subsystem binary starts with no console. When a script runs us there is a
        // parent console to join, and joining it is what makes the output and the exit code
        // visible to `$status = & SessionRecovery.Control.exe status`. Launched from a shortcut
        // there is no parent console, the call fails harmlessly, and nothing flashes.
        if (AttachConsole(AttachParentProcess))
        {
            var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            Console.SetOut(output);
        }

        if (!TryParse(args, out string command, out string name, out int parseExit))
            return parseExit;

        if (OverPipe.Contains(command))
            return Send(command, name);

        if (Local.Contains(command))
            return RunLocally(command, name);

        Write($"Unknown command: {command}");
        Write("Commands: " + string.Join(", ", OverPipe.Concat(Local)));
        return Failed;
    }

    private static bool TryParse(string[] args, out string command, out string name, out int exit)
    {
        command = string.Empty;
        name = string.Empty;
        exit = Failed;
        for (int index = 0; index < args.Length; index++)
        {
            string argument = args[index];
            if (argument.Equals("-Command", StringComparison.OrdinalIgnoreCase) ||
                argument.Equals("--command", StringComparison.OrdinalIgnoreCase))
            {
                if (index + 1 >= args.Length) { Write("-Command needs a command name."); return false; }
                command = args[++index];
                continue;
            }
            if (argument.Equals("-Name", StringComparison.OrdinalIgnoreCase) ||
                argument.Equals("--name", StringComparison.OrdinalIgnoreCase))
            {
                if (index + 1 >= args.Length) { Write("-Name needs a value."); return false; }
                name = args[++index];
                continue;
            }
            if (command.Length == 0) { command = argument; continue; }
            Write($"Unexpected argument: {argument}");
            return false;
        }
        if (command.Length == 0)
        {
            Write("Usage: SessionRecovery.Control -Command <command> [-Name <workspace>]");
            Write("Commands: " + string.Join(", ", OverPipe.Concat(Local)));
            return false;
        }
        exit = Ok;
        return true;
    }

    private static int Send(string command, string name)
    {
        try
        {
            ControlPipe.Send(command, name, PipeTimeoutMilliseconds);
            Write($"Accepted by the running tray app: {command}");
            return Ok;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or UnauthorizedAccessException)
        {
            Write($"The Session Recovery tray app is not running, so \"{command}\" could not be delivered.");
            Write("Start it with: SessionRecovery.exe --tray");
            return NoRunningApp;
        }
    }

    private static int RunLocally(string command, string name)
    {
        // The seven local commands land in the next slice; the entry point, the argument shape and
        // the exit codes are settled here so a script written against them does not have to change
        // when the bodies arrive. Saying so out loud beats printing a status that is not one.
        Write($"{command} is not built yet. This build answers only the eight commands that reach the running app: {string.Join(", ", OverPipe)}.");
        _ = name;
        return Failed;
    }

    private static void Write(string line)
    {
        try { Console.Out.WriteLine(line); }
        catch (IOException) { }
    }
}
