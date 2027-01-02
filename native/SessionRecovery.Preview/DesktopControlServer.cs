#if SESSION_RECOVERY_DESKTOP_TEST
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Dispatching;

namespace SessionRecovery.Preview;

// The app side of the control pipe. The wire is the old tray app's, unchanged: one pipe instance
// named SessionRecoveryControl, one UTF-8 JSON line in, one line out, and the answer is sent as soon
// as the command is queued - not when it has run - because that is what the old server did and what
// a script's timing is built around.
//
// A command is acted on through the dispatcher, so it runs where a click runs. Reaching into the
// capture surface from a background thread would work until the first time it touched the UI.
internal sealed class DesktopControlServer
{
    internal const string PipeName = "SessionRecoveryControl";
    private const int ReadTimeoutMilliseconds = 10000;

    private readonly DispatcherQueue _queue;
    // Returns null when the command ran, or the sentence saying why it did not. The sentence is
    // both written into the app's status line and carried back on the wire.
    private readonly Func<string, string, bool, string?> _act;
    private Thread? _worker;
    private volatile bool _stopping;
    private NamedPipeServerStream? _active;

    internal DesktopControlServer(DispatcherQueue queue, Func<string, string, bool, string?> act)
    {
        _queue = queue;
        _act = act;
    }

    internal void Start()
    {
        if (_worker is not null) return;
        _stopping = false;
        _worker = new Thread(Run) { IsBackground = true, Name = "SessionRecoveryControl" };
        _worker.Start();
    }

    internal void Stop()
    {
        _stopping = true;
        try { _active?.Dispose(); } catch (Exception exception) when (exception is IOException or ObjectDisposedException) { }
        _active = null;
        _worker = null;
    }

    private void Run()
    {
        while (!_stopping)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.None);
                _active = pipe;
                pipe.WaitForConnection();
                if (_stopping) return;
                string? line = null;
                using (var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true))
                {
                    // A client that connects and never sends must not park the only instance, and
                    // with a single instance that would be the whole control API.
                    Task<string?> read = reader.ReadLineAsync();
                    if (read.Wait(ReadTimeoutMilliseconds)) line = read.Result;
                }
                if (!string.IsNullOrWhiteSpace(line))
                {
                    byte[] ack = Encoding.UTF8.GetBytes(Accept(line) + "\n");
                    pipe.Write(ack, 0, ack.Length);
                    pipe.Flush();
                }
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException
                or UnauthorizedAccessException or InvalidOperationException)
            {
                // A failed connection must not kill the thread, and a pipe another instance holds
                // is a normal thing to find.
            }
            finally
            {
                if (ReferenceEquals(_active, pipe)) _active = null;
                try { pipe?.Dispose(); } catch (Exception exception) when (exception is IOException or ObjectDisposedException) { }
            }
        }
    }

    // The old client parses the reply with ConvertFrom-Json and reads no field, so the first field
    // stays exactly as it was and a refusal is added beside it: a client that only knows "accepted"
    // is unaffected, and one that wants to know whether the command actually ran can tell.
    //
    // The dispatch is waited on for a bounded second. The old server answered before the action ran
    // and this one answers once it knows, when it can - and falls back to the old answer when the
    // UI thread does not answer within the bound, so a busy app still gets a reply in time.
    private string Accept(string line)
    {
        string command = string.Empty;
        string name = string.Empty;
        bool unattended = false;
        try
        {
            using var document = JsonDocument.Parse(line);
            if (document.RootElement.TryGetProperty("command", out JsonElement commandElement))
                command = commandElement.GetString() ?? string.Empty;
            if (document.RootElement.TryGetProperty("name", out JsonElement nameElement))
                name = nameElement.GetString() ?? string.Empty;
            // Optional, and absent from every client that predates it: the old script sends two
            // fields and this one sends the same two unless the caller asked for -Unattended.
            if (document.RootElement.TryGetProperty("unattended", out JsonElement unattendedElement) &&
                unattendedElement.ValueKind == JsonValueKind.True)
                unattended = true;
        }
        catch (JsonException) { return "{\"accepted\":true}"; }
        if (command.Length == 0) return "{\"accepted\":true}";
        string? refusal = null;
        using var decided = new ManualResetEventSlim(false);
        bool queued = _queue.TryEnqueue(() =>
        {
            try { refusal = _act(command, name, unattended); }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            { refusal = exception.Message; }
            finally { decided.Set(); }
        });
        if (!queued) return Refused("the app window is not available");
        // Neither ran nor refused yet: dispatched, undecided. Saying "accepted" alone would leave a
        // script guessing between the two, and the honest answer is that the app has not said.
        if (!decided.Wait(DecisionTimeoutMilliseconds)) return "{\"accepted\":true,\"pending\":true}";
        return refusal is null ? "{\"accepted\":true}" : Refused(refusal);
    }

    private const int DecisionTimeoutMilliseconds = 1000;

    private static string Refused(string reason) =>
        "{\"accepted\":true,\"refused\":" + JsonSerializer.Serialize(reason) + "}";
}
#endif
