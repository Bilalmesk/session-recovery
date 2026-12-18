namespace SessionRecovery.Presentation;

// Cancellation and retirement can arrive on different threads. Own the
// linked source until async callbacks settle; never dispose it during Cancel.
internal sealed class ReviewAttempt
{
    private readonly object ownership = new();
    private readonly CancellationTokenSource source = new();
    private readonly CancellationToken caller;
    private readonly CancellationTokenRegistration callerRegistration;
    private bool retired;
    private Task? cancellation;
    internal CancellationToken Token { get; }
    // The caller flag changes before its callbacks run. A different caller
    // callback can delay our relay without delaying the cancellation itself.
    internal bool IsCancellationRequested => caller.IsCancellationRequested || Token.IsCancellationRequested;

    internal ReviewAttempt(CancellationToken token)
    {
        caller = token;
        Token = source.Token;
        callerRegistration = token.UnsafeRegister(static attempt => ((ReviewAttempt)attempt!).Cancel(), this);
    }

    internal void Cancel()
    {
        lock (ownership)
            if (!retired) cancellation ??= source.CancelAsync();
    }

    internal void Retire()
    {
        Task? pending;
        lock (ownership)
        {
            retired = true;
            pending = cancellation;
        }
        _ = callerRegistration.Unregister();
        if (pending is null) source.Dispose();
        else _ = DisposeAfterCancellationAsync(pending);
    }

    private async Task DisposeAfterCancellationAsync(Task pending)
    {
        try { await pending.ConfigureAwait(false); }
        catch (Exception) { /* A failed callback cannot restore an invalidated request. */ }
        finally { source.Dispose(); }
    }
}
