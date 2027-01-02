using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace SessionRecovery.Control;

// The wire contract is the old client's, not a better one designed today. Send-SRControl in
// src/SessionRecovery.psm1 opens "SessionRecoveryControl", writes one UTF-8 JSON line
// {"command":"...","name":"..."} and reads one line back; the tray app replies {"accepted":true}.
// Scripts and shortcuts already speak that, so this class speaks it too and nothing else.
internal static class ControlPipe
{
    /// <summary>
    /// Sends one command and returns the app's refusal, or null when it was dispatched. The first
    /// field of the reply is the old contract's; the refusal sits beside it so a client that only
    /// knows "accepted" is unaffected and a client that wants the truth can have it.
    /// </summary>
    internal static ControlReply Send(string command, string name, int timeoutMilliseconds)
    {
        using var pipe = new NamedPipeClientStream(".", "SessionRecoveryControl", PipeDirection.InOut);
        pipe.Connect(timeoutMilliseconds);
        string payload = JsonSerializer.Serialize(new Request(command, name));
        byte[] bytes = Encoding.UTF8.GetBytes(payload);
        pipe.Write(bytes, 0, bytes.Length);
        pipe.WriteByte((byte)'\n');
        pipe.Flush();
        pipe.ReadMode = PipeTransmissionMode.Byte;

        using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
        Task<string?> answer = reader.ReadLineAsync();
        if (!answer.Wait(timeoutMilliseconds))
            throw new TimeoutException("The control pipe did not answer in time.");
        string line = answer.Result ?? throw new IOException("The control pipe closed without an answer.");
        using var document = JsonDocument.Parse(line);
        if (!document.RootElement.TryGetProperty("accepted", out JsonElement accepted) ||
            accepted.ValueKind != JsonValueKind.True)
            throw new IOException("The control pipe did not accept the command.");
        if (document.RootElement.TryGetProperty("refused", out JsonElement refused) &&
            refused.ValueKind == JsonValueKind.String)
            return new ControlReply(refused.GetString(), Pending: false);
        bool pending = document.RootElement.TryGetProperty("pending", out JsonElement waiting) &&
            waiting.ValueKind == JsonValueKind.True;
        return new ControlReply(Refused: null, Pending: pending);
    }

    private sealed record Request(string command, string name);
}

/// <summary>What the app said: it refused with a sentence, or it has not decided yet.</summary>
internal sealed record ControlReply(string? Refused, bool Pending)
{
}
