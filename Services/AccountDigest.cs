using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

internal static class AccountDigest
{
    internal static List<AccountDigestEntry> Build(IEnumerable<CodexAccount> codex,
        IEnumerable<CloudAccount> antigravity, DateTimeOffset now)
    {
        var entries = new List<AccountDigestEntry>();
        int index = 0;
        foreach (var account in codex)
        {
            var projected = ProviderAccountCatalog.Project(account, index++, anonymous: true);
            Add(projected, index, account.IsPrimaryWindowExhausted);
        }
        index = 0;
        foreach (var account in antigravity)
        {
            var hidden = account.HiddenModels.Count == 0 ? null
                : account.HiddenModels.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var projected = ProviderAccountCatalog.Project(account, index++, anonymous: true,
                agyLinked: false, at: now, hiddenModels: hidden);
            Add(projected, index, false);
        }
        return entries;

        void Add(ProviderAccount account, int number, bool primaryBlocked)
        {
            if (account.HasError || account.HasCredentialConflict || account.RequiresSubscription ||
                account.IsRefreshing || account.IsRefreshQueued || account.LastUpdated is null) return;

            var windows = ProviderQuotaSummary.OverviewQuotas(account);
            ProviderQuota? limiting = null;
            DateTimeOffset? blockedUntil = null;
            foreach (var quota in windows)
            {
                if (ProviderQuotaSummary.IsDisabledWithExhaustedWeek(quota, windows)) continue;
                if (quota.Disabled || quota.RequiresCredits == true || quota.CachedUntil.HasValue ||
                    quota.ResetsAt <= now || quota.Limit <= 0 || !double.IsFinite(quota.Used) || quota.Used < 0)
                    return;

                // A shorter window cannot restore access while another limit is still blocking.
                if (QuotaPolicy.IsQuotaExhausted(quota) || (primaryBlocked && quota.Scope == "primary"))
                {
                    if (quota.ResetsAt is not { } reset) return;
                    if (!blockedUntil.HasValue || reset > blockedUntil) blockedUntil = reset;
                }
                if (limiting is null || quota.Used > limiting.Used) limiting = quota;
            }
            if (limiting is null) return;
            entries.Add(new AccountDigestEntry(account.Provider.ToString(), number,
                (int)Math.Floor(Math.Min(100, limiting.Used)), blockedUntil is null,
                (blockedUntil ?? limiting.ResetsAt)?.ToUnixTimeSeconds() ?? 0));
        }
    }
}
