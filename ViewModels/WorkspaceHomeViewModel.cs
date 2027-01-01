using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

internal sealed record WorkspaceOverviewRow(
    ProviderAccount Account,
    string Name,
    IReadOnlyList<ProviderQuota> Quotas)
{
    internal bool IsExhausted { get; } =
        !Account.HasError && QuotaPolicy.IsAccountExhausted(Account, Quotas);
}

internal sealed class WorkspaceHomeViewModel
{
    private readonly WorkspaceAliases _aliases;
    private ProviderAccount[] _accounts = [];
    private readonly Dictionary<(AiProvider Provider, string Id), int> _positions = [];
    // A user request can spend a frame and a terminal check outside the queue.
    // Only the view sees this preview. Never change a provider or a saved snapshot.
    private readonly Dictionary<(AiProvider Provider, string Id), ProviderAccount> _starting = [];
    private WorkspaceOverviewRow?[] _rowCache = [];

    private readonly WorkspaceViewOptionsStore? _options;

    internal ProviderRegistry Registry { get; }

    internal WorkspaceHomeViewModel(WorkspaceAliases aliases, ProviderRegistry registry)
    {
        Registry = registry;
        _aliases = aliases;
        if (DocumentationPreview.Enabled) return;
        _options = new(Path.Combine(AppDataPaths.DataDirectory, "workspace_view.json"));
        var saved = _options.Load(registry);
        ProviderFilter = saved.ProviderFilter;
        AttentionOnly = saved.AttentionOnly;
        PaidOnly = saved.PaidOnly;
        GroupByProvider = saved.GroupByProvider;
        SortIndex = saved.SortIndex;
    }

    internal void SaveViewOptions() =>
        _options?.Save(new(ProviderFilter, AttentionOnly, PaidOnly, GroupByProvider, SortIndex));

    internal bool ViewSaveSucceeded => _options?.SaveSucceeded ?? true;
    internal Task PendingViewSave => _options?.PendingSave ?? Task.CompletedTask;

    internal IReadOnlyList<ProviderAccount> Accounts => _accounts;
    internal bool IsAnonymous { get; private set; }
    internal AiProvider? ProviderFilter { get; set; }
    internal bool AttentionOnly { get; set; }
    internal bool PaidOnly { get; set; }
    internal bool GroupByProvider { get; set; } = true;
    internal int SortIndex { get; set; }
    internal DateTimeOffset NextSortAt { get; private set; } = DateTimeOffset.MaxValue;
    internal DateTimeOffset NextCacheExpiry { get; private set; } = DateTimeOffset.MaxValue;
    internal int DefaultSortIndex => GroupByProvider ? 1 : 0;
    internal int EffectiveSortIndex => SortIndex == 0 ? DefaultSortIndex : SortIndex;

    internal bool UpdateOverview(IReadOnlyList<ProviderAccount> accounts, bool anonymous)
    {
        bool privacyChanged = anonymous != IsAnonymous;
        IsAnonymous = anonymous;
        // The catalog reuses unchanged account objects. Keep their row, alias
        // and quota summary even when a different account finishes refreshing.
        if (accounts.Count != _accounts.Length)
        {
            _accounts = new ProviderAccount[accounts.Count];
            _rowCache = new WorkspaceOverviewRow?[accounts.Count];
        }
        _positions.Clear();
        NextCacheExpiry = DateTimeOffset.MaxValue;
        for (int i = 0; i < accounts.Count; i++)
        {
            var account = accounts[i];
            if (account.CacheExpiresAt < NextCacheExpiry) NextCacheExpiry = account.CacheExpiresAt;
            if (privacyChanged || !ReferenceEquals(_accounts[i], account)) _rowCache[i] = null;
            _accounts[i] = account;
            _positions[(account.Provider, account.Id)] = i;
        }
        return privacyChanged;
    }

    private int FindIndex(AiProvider provider, string id) => _positions.GetValueOrDefault((provider, id), -1);

    private WorkspaceOverviewRow RowFor(ProviderAccount account)
    {
        int i = FindIndex(account.Provider, account.Id);
        return _rowCache[i] ??= new WorkspaceOverviewRow(account, DisplayName(account),
            ProviderQuotaSummary.OverviewQuotas(account));
    }

    private void InvalidateAlias(AiProvider provider, string id)
    {
        int index = FindIndex(provider, id);
        if (index >= 0) _rowCache[index] = null;
    }

    internal ProviderAccount? Find(AiProvider provider, string id)
    {
        int index = FindIndex(provider, id);
        if (index < 0) return null;
        var account = _accounts[index];
        return _starting.Count > 0 && !account.IsRefreshing && !account.IsRefreshQueued &&
            _starting.ContainsKey((provider, id)) ? account with { IsRefreshQueued = true } : account;
    }

    internal bool HasRefreshPreview => _starting.Count > 0;

    internal ProviderAccount? BeginRefreshPreview(AiProvider provider, string id)
    {
        if (Find(provider, id) is not { CanRefresh: true, IsRefreshing: false, IsRefreshQueued: false } account)
            return null;
        var preview = account with { IsRefreshQueued = true };
        _starting.Add((provider, id), preview);
        return preview;
    }

    internal bool EndRefreshPreview(ProviderAccount preview)
    {
        var key = (preview.Provider, preview.Id);
        return ReferenceEquals(_starting.GetValueOrDefault(key), preview) && _starting.Remove(key);
    }

    internal string DisplayName(ProviderAccount account) =>
        IsAnonymous ? account.DisplayName : _aliases.Read(account) ?? account.DisplayName;

    internal string? ReadAlias(ProviderAccount account) => _aliases.Read(account);

    internal async Task RemoveAliasAsync(AiProvider provider, string id)
    {
        await _aliases.RemoveAsync(provider, id);
        InvalidateAlias(provider, id);
    }

    internal async Task SaveAliasAsync(ProviderAccount account, string alias)
    {
        await _aliases.SaveAsync(account, alias);
        InvalidateAlias(account.Provider, account.Id);
    }

    internal bool UpdateRefreshState(
        AiProvider provider, string id, bool refreshing, bool queued, out ProviderAccount account)
    {
        _starting.Remove((provider, id));
        int index = FindIndex(provider, id);
        if (index < 0)
        {
            account = null!;
            return false;
        }

        account = _accounts[index] with { IsRefreshing = refreshing, IsRefreshQueued = queued };
        _accounts[index] = account;
        _rowCache[index] = null;
        return true;
    }

    internal IReadOnlyList<WorkspaceOverviewRow> VisibleRows(string? searchText, DateTimeOffset now)
    {
        string search = searchText?.Trim() ?? "";
        var rows = _accounts
            .Where(account => ProviderFilter is null || account.Provider == ProviderFilter)
            .Where(account => !PaidOnly || ProviderPlans.IsPaid(account.Tier))
            .Select(RowFor)
            .Where(row => !AttentionOnly || row.Account.HasError || row.Account.RequiresSubscription ||
                row.IsExhausted || QuotaPolicy.HasLowQuota(row.Quotas))
            .Where(row => search.Length == 0 ||
                row.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
                row.Account.Descriptor.Label.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (!IsAnonymous && row.Account.DisplayName.Contains(search, StringComparison.CurrentCultureIgnoreCase)));

        var prioritized = rows.OrderBy(row => row.IsExhausted);
        NextSortAt = DateTimeOffset.MaxValue;
        var sorted = EffectiveSortIndex switch
        {
            1 => prioritized.ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => prioritized.ThenBy(MinimumRemaining),
            3 => prioritized.ThenBy(row => NextReset(row, now)),
            4 => prioritized.ThenByDescending(row => row.Account.Tier)
                .ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => prioritized.ThenBy(row => row.Account.Descriptor.Order)
        };
        return sorted.ThenBy(row => row.Account.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(row => row.Account.Id, StringComparer.Ordinal)
            .ThenBy(row => row.Account.Descriptor.Order)
            .ToArray();
    }

    private static double MinimumRemaining(WorkspaceOverviewRow row)
    {
        double minimum = double.PositiveInfinity;
        if (row.Account.HasError) return minimum;
        for (int i = 0; i < row.Quotas.Count; i++)
        {
            var quota = row.Quotas[i];
            if (quota.Limit > 0)
                minimum = Math.Min(minimum, Math.Clamp((quota.Limit - quota.Used) / quota.Limit, 0, 1));
        }
        return minimum;
    }

    private DateTimeOffset NextReset(WorkspaceOverviewRow row, DateTimeOffset now)
    {
        if (row.Account.HasError) return DateTimeOffset.MaxValue;
        var next = ProviderQuotaSummary.NextReset(row.Quotas, now) ?? DateTimeOffset.MaxValue;
        if (next < NextSortAt) NextSortAt = next;
        return next;
    }
}
