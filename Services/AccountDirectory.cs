using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

// A live, UI-thread view of the stores. Project indices are relative to their
// own store, including the shared OpenAI/Gemini API project list.
internal sealed class AccountDirectory
{
    private readonly IReadOnlyList<IRefreshableAccount>[] _stores;
    private readonly Func<string, bool>? _isAgyLinked;
    private readonly IObservedProvider[] _sources;
    private CancellationTokenSource? _starting;
    internal ProviderRegistry Registry { get; }

    internal AccountDirectory(IReadOnlyList<CloudAccount> google, IReadOnlyList<CodexAccount> codex,
        IReadOnlyList<ApiProjectAccount>? projects = null, Func<string, bool>? isAgyLinked = null,
        IEnumerable<IObservedProvider>? observations = null)
    {
        _stores = projects is null ? [google, codex] : [google, codex, projects];
        _isAgyLinked = isAgyLinked;
        var sources = observations?.ToArray() ?? [];
        Registry = sources.Length == 0 ? ProviderRegistry.Default :
            new(ProviderRegistry.Platform, sources.Select(s => s.Descriptor).ToArray());
        _sources = sources.Where(s => Registry.Supports(s.Descriptor.Id)).ToArray();
        foreach (var source in _sources)
        {
            if (source.Descriptor.Connection != ProviderConnection.Observation)
                throw new ArgumentException("Observation sources cannot register polling providers.");
            _stores = [.. _stores, source.Accounts];
        }
    }

    internal IObservedProvider Source(AiProvider id) => _sources.Single(s => s.Descriptor.Id == id);

    internal async Task StartSourcesAsync(Action<ObservedAccount> changed)
    {
        if (_sources.Length == 0) return;
        using var starting = _starting = new();
        try
        {
            foreach (var source in _sources)
            {
                if (starting.IsCancellationRequested) break;
                try
                {
                    await source.StartAsync(account =>
                    {
                        if (account.Descriptor == source.Descriptor &&
                            ReferenceEquals(Find(source.Descriptor.Id, account.id), account))
                            changed(account);
                    }, starting.Token);
                }
                catch (OperationCanceledException) when (starting.IsCancellationRequested) { break; }
                catch (Exception ex) { Log.Error($"Observation startup failed ({ex.GetType().Name})"); }
            }
        }
        finally { _starting = null; }
    }

    internal void CancelSourceStartup() => _starting?.Cancel();

    internal async Task StopSourcesAsync()
    {
        foreach (var source in _sources)
        {
            try { await source.StopAsync(); }
            catch (Exception ex) { Log.Error($"Observation shutdown failed ({ex.GetType().Name})"); }
        }
    }

    internal int Count
    {
        get
        {
            int count = 0;
            foreach (var store in _stores) count += store.Count;
            return count;
        }
    }

    internal IRefreshableAccount this[int index] => Resolve(index, out _);

    private IRefreshableAccount Resolve(int index, out int localIndex)
    {
        foreach (var store in _stores)
        {
            if (index < store.Count)
            {
                localIndex = index;
                return store[index];
            }
            index -= store.Count;
        }
        throw new ArgumentOutOfRangeException(nameof(index));
    }

    private static AiProvider ProviderOf(IRefreshableAccount source) => source switch
    {
        ObservedAccount observed => observed.Descriptor.Id,
        CloudAccount => AiProvider.Antigravity,
        CodexAccount => AiProvider.Codex,
        ApiProjectAccount project => project.Provider,
        _ => throw new ArgumentOutOfRangeException(nameof(source))
    };

    internal IRefreshableAccount? Find(AiProvider provider, string id)
    {
        foreach (var store in _stores)
            for (int i = 0; i < store.Count; i++)
            {
                var source = store[i];
                if (source.id == id && ProviderOf(source) == provider) return source;
            }
        return null;
    }

    internal IEnumerable<(AiProvider Provider, IRefreshableAccount Account)> RefreshableAccounts()
    {
        foreach (var store in _stores)
            for (int i = 0; i < store.Count; i++)
            {
                var account = store[i];
                var provider = ProviderOf(account);
                if (!account.HasCredentialConflict && Registry.CanRefresh(provider)) yield return (provider, account);
            }
    }

    // Materialize before enqueueing. The coordinator can reorder this array
    // without affecting a store or a snapshot currently being enumerated.
    internal (AiProvider Provider, IRefreshableAccount Account)[] RefreshBatch(DateTime? staleBefore,
        Func<IRefreshableAccount, DateTime?>? lastPoll = null)
    {
        (AiProvider, IRefreshableAccount)[]? batch = null;
        int size = 0;
        foreach (var row in RefreshableAccounts())
        {
            if (staleBefore is { } cutoff && (lastPoll?.Invoke(row.Account) ?? row.Account.last_updated) > cutoff) continue;
            batch ??= new (AiProvider, IRefreshableAccount)[Count];
            batch[size++] = row;
        }
        if (batch is null) return [];
        return size == batch.Length ? batch : batch[..size];
    }

    internal ProviderAccount Project(int index, bool anonymous, DateTimeOffset? at = null) => Resolve(index, out int localIndex) switch
    {
        ObservedAccount observed => observed.Project(localIndex, anonymous),
        CloudAccount account => ProviderAccountCatalog.Project(account, localIndex, anonymous, _isAgyLinked?.Invoke(account.id) == true, at),
        CodexAccount account => ProviderAccountCatalog.Project(account, localIndex, anonymous),
        ApiProjectAccount project => ProviderAccountCatalog.Project(project, localIndex, anonymous),
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };
}
