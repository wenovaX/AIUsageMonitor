using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

internal sealed record WorkspaceOverviewRow(
    ProviderAccount Account,
    string Name,
    IReadOnlyList<ProviderQuota> Quotas)
{
    internal bool IsExhausted { get; } =
        !Account.HasError && WorkspaceGaugeTile.IsAccountExhausted(Account, Quotas);
}

internal sealed class WorkspaceHomeViewModel
{
    private readonly WorkspaceAliases _aliases;
    private ProviderAccount[] _accounts = [];

    internal WorkspaceHomeViewModel(WorkspaceAliases aliases) => _aliases = aliases;

    internal IReadOnlyList<ProviderAccount> Accounts => _accounts;
    internal bool IsAnonymous { get; private set; }
    internal AiProvider? ProviderFilter { get; set; }
    internal bool AttentionOnly { get; set; }
    internal bool PaidOnly { get; set; }
    internal bool GroupByProvider { get; set; } = true;
    internal int SortIndex { get; set; }
    internal int DefaultSortIndex => GroupByProvider ? 1 : 0;
    internal int EffectiveSortIndex => SortIndex == 0 ? DefaultSortIndex : SortIndex;

    internal bool UpdateOverview(IReadOnlyList<ProviderAccount> accounts, bool anonymous)
    {
        bool privacyChanged = anonymous != IsAnonymous;
        IsAnonymous = anonymous;
        _accounts = accounts.OrderBy(account => account.Provider)
            .ThenBy(account => account.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(account => account.Id, StringComparer.Ordinal)
            .ToArray();
        return privacyChanged;
    }

    internal ProviderAccount? Find(AiProvider provider, string id) =>
        _accounts.FirstOrDefault(account => account.Provider == provider && account.Id == id);

    internal string DisplayName(ProviderAccount account) =>
        IsAnonymous ? account.DisplayName : _aliases.Read(account) ?? account.DisplayName;

    internal string? ReadAlias(ProviderAccount account) => _aliases.Read(account);

    internal void SaveAlias(ProviderAccount account, string alias) => _aliases.Save(account, alias);

    internal bool UpdateRefreshState(
        AiProvider provider, string id, bool refreshing, bool queued, out ProviderAccount account)
    {
        int index = Array.FindIndex(_accounts, item => item.Provider == provider && item.Id == id);
        if (index < 0)
        {
            account = null!;
            return false;
        }

        account = _accounts[index] with { IsRefreshing = refreshing, IsRefreshQueued = queued };
        _accounts[index] = account;
        return true;
    }

    internal IReadOnlyList<WorkspaceOverviewRow> VisibleRows(string? searchText, DateTimeOffset now)
    {
        string search = searchText?.Trim() ?? "";
        var rows = _accounts
            .Where(account => ProviderFilter is null || account.Provider == ProviderFilter)
            .Where(account => !PaidOnly || ProviderPlans.IsPaid(account.Tier))
            .Select(account => new WorkspaceOverviewRow(account, DisplayName(account), ProviderQuotaSummary.OverviewQuotas(account)))
            .Where(row => !AttentionOnly || row.Account.HasError || row.Account.RequiresSubscription ||
                row.IsExhausted || WorkspaceGaugeTile.HasLowQuota(row.Quotas))
            .Where(row => search.Length == 0 ||
                row.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
                row.Account.Provider.Label().Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (!IsAnonymous && row.Account.DisplayName.Contains(search, StringComparison.CurrentCultureIgnoreCase)));

        var prioritized = rows.OrderBy(row => row.IsExhausted);
        var sorted = EffectiveSortIndex switch
        {
            1 => prioritized.ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => prioritized.ThenBy(MinimumRemaining),
            3 => prioritized.ThenBy(row => NextReset(row, now)),
            4 => prioritized.ThenByDescending(row => row.Account.Tier)
                .ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => prioritized.ThenBy(row => row.Account.Provider)
        };
        return sorted.ThenBy(row => row.Account.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(row => row.Account.Id, StringComparer.Ordinal)
            .ToArray();
    }

    private static double MinimumRemaining(WorkspaceOverviewRow row) =>
        row.Account.HasError ? double.PositiveInfinity : row.Quotas
            .Where(quota => quota.Limit > 0)
            .Select(quota => Math.Clamp((quota.Limit - quota.Used) / quota.Limit, 0, 1))
            .DefaultIfEmpty(double.PositiveInfinity)
            .Min();

    private static DateTimeOffset NextReset(WorkspaceOverviewRow row, DateTimeOffset now) =>
        row.Account.HasError ? DateTimeOffset.MaxValue : row.Quotas
            .Where(quota => quota.ResetsAt > now)
            .Select(quota => quota.ResetsAt!.Value)
            .DefaultIfEmpty(DateTimeOffset.MaxValue)
            .Min();
}
