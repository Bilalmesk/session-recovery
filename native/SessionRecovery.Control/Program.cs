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
        // Console subsystem, so stdout and the exit code are the ordinary things a script expects.
        // The attach call below stays for the one case the console does not cover: a process started
        // from a shortcut or another GUI program has no console of its own, and joining the parent's
        // keeps the output where the caller can see it instead of nowhere.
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

    // The one flag that changes what a command does rather than what it says. Named so that reading
    // the command line out loud is enough to know it removes something.
    private static bool _apply;

    // The second: a restore that does not wait for a person to confirm. Named after what it skips,
    // so a script that has it in it says so out loud.
    private static bool _unattended;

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
            if (argument.Equals("-Apply", StringComparison.OrdinalIgnoreCase) ||
                argument.Equals("--apply", StringComparison.OrdinalIgnoreCase))
            {
                _apply = true;
                continue;
            }
            if (argument.Equals("-Unattended", StringComparison.OrdinalIgnoreCase) ||
                argument.Equals("--unattended", StringComparison.OrdinalIgnoreCase))
            {
                _unattended = true;
                continue;
            }
            if (command.Length == 0) { command = argument; continue; }
            Write($"Unexpected argument: {argument}");
            return false;
        }
        if (command.Length == 0)
        {
            Write("Usage: SessionRecovery.Control -Command <command> [-Name <workspace>] [-Apply] [-Unattended]");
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
            ControlReply reply = ControlPipe.Send(command, name, _unattended, PipeTimeoutMilliseconds);
            Write($"Accepted by the running tray app: {command}");
            if (reply.Refused is { } refused)
            {
                // Accepted and refused at once: the app took the command and could not run it. A
                // script that only reads the exit code must not see success for that.
                Write($"Refused: {refused}");
                return Failed;
            }
            if (reply.Pending)
                Write("Pending: the app had not decided within a second. The Studio's status line will say what happened; run status to check rather than assuming.");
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
        // These open the capture profile directly rather than asking the running app, because the
        // case they exist for is the app not running: at boot, or after something has gone wrong.
        _ = name;
        return LocalReports.Run(command, Write, _apply);
    }

    private static void Write(string line)
    {
        try { Console.Out.WriteLine(line); }
        catch (IOException) { }
    }
}
