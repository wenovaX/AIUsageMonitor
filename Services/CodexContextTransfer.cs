#if WINDOWS_PROJECTS || MAC_PERSONAL
using AIUsageMonitor.Views;

namespace AIUsageMonitor.Services;

// Matching is a display hint. The host must resolve the picker binding to one
// live user/workspace pair and a managed profile before offering a transfer.
internal readonly record struct CodexContextTarget(ExternalConversationRow Row, Guid Project,
    Guid LocalAccount, Guid Profile)
{
    internal bool IsCandidate => Project != Guid.Empty && LocalAccount != Guid.Empty && Profile != Guid.Empty &&
        Row is { CanTransfer: true } &&
        Row.Key.Id != Guid.Empty && Row.Key.ScopeId != Guid.Empty && Row.BindingId != Guid.Empty &&
        Row.UpdatedAt > DateTimeOffset.UnixEpoch;

    public override string ToString() => nameof(CodexContextTarget);
}

// A channel belongs to a single target. Its host holds the source and profile
// reservations from the first check to terminal handoff. The original home
// is read only. Start, inject and open are confined to the managed home.
internal interface ICodexContextChannel : IAsyncDisposable
{
    Task RevalidateAsync(CodexContextTarget target, CancellationToken token);
    Task<CodexContextBatch> ReadAsync(CancellationToken token);
    Task<Guid?> RecoverAsync(CodexContextBatch batch, CancellationToken token) => Task.FromResult<Guid?>(null);
    Task<Guid> StartNewAsync(CancellationToken token);
    Task InjectAsync(Guid destination, CodexContextBatch batch, CancellationToken token);
    Task OpenAsync(Guid destination, CancellationToken token);
}

internal enum CodexContextPhase
{
    Ready, Confirming, Declined, Reading, Creating, Created, Injecting, Injected, Opening, Opened
}

// One intent per confirmation. A failed RPC can already have committed.
// Keep the last attempted phase and never replay creation or injection.
internal sealed class CodexContextTransfer(CodexContextTarget target)
{
    private int _used;
    internal CodexContextPhase Phase { get; private set; }
    internal Guid? Destination { get; private set; }

    internal async Task RunAsync(Func<CodexContextTarget, CancellationToken, Task<bool>> confirm,
        Func<CodexContextTarget, CancellationToken, Task<ICodexContextChannel>> reserve,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!target.IsCandidate || Interlocked.Exchange(ref _used, 1) != 0) throw new InvalidOperationException();
        Phase = CodexContextPhase.Confirming;
        if (!await confirm(target, token).ConfigureAwait(false))
        {
            Phase = CodexContextPhase.Declined;
            return;
        }
        token.ThrowIfCancellationRequested();
        await using var channel = await reserve(target, token).ConfigureAwait(false);
        async Task CheckAsync()
        {
            token.ThrowIfCancellationRequested();
            await channel.RevalidateAsync(target, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }

        await CheckAsync().ConfigureAwait(false);
        Phase = CodexContextPhase.Reading;
        var batch = await channel.ReadAsync(token).ConfigureAwait(false) ?? throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        var prior = await channel.RecoverAsync(batch, token).ConfigureAwait(false);
        await CheckAsync().ConfigureAwait(false);
        Phase = CodexContextPhase.Creating;
        var id = prior ?? await channel.StartNewAsync(token).ConfigureAwait(false);
        if (id == Guid.Empty || id == target.Row.Key.Id) throw new InvalidDataException();
        Destination = id;
        if (!prior.HasValue)
        {
            Phase = CodexContextPhase.Created;
            await CheckAsync().ConfigureAwait(false);
            Phase = CodexContextPhase.Injecting;
            await channel.InjectAsync(id, batch, token).ConfigureAwait(false);
        }
        Phase = CodexContextPhase.Injected;
        await CheckAsync().ConfigureAwait(false);
        Phase = CodexContextPhase.Opening;
        await channel.OpenAsync(id, token).ConfigureAwait(false);
        Phase = CodexContextPhase.Opened;
    }
}
#endif
