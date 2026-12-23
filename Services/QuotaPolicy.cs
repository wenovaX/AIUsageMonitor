using AIUsageMonitor.Localization;

namespace AIUsageMonitor.Services;

// The caller supplies the visible windows. External quotas must not affect Gemini priority.
internal static class QuotaPolicy
{
    internal static bool IsQuotaExhausted(ProviderQuota quota) => quota.Limit > 0 && quota.Used >= quota.Limit;

    internal static bool IsWeeklyQuota(ProviderQuota quota) =>
        quota.WindowDurationSeconds == QuotaWindows.WeeklyWindow ||
        (quota.WindowDurationSeconds == null &&
         (string.Equals(quota.Label, "Weekly", StringComparison.OrdinalIgnoreCase) ||
          string.Equals(quota.Label, LocalizationManager.Text("codex.weekly"), StringComparison.OrdinalIgnoreCase)));

    internal static bool HasLowQuota(IReadOnlyList<ProviderQuota> quotas)
    {
        for (int i = 0; i < quotas.Count; i++)
            if (quotas[i] is { Limit: > 0 } q && q.Used / q.Limit >= .8) return true;
        return false;
    }

    internal static bool IsAccountExhausted(ProviderAccount account, IReadOnlyList<ProviderQuota> quotas)
    {
        bool any = false, remaining = false;
        for (int i = 0; i < quotas.Count; i++)
        {
            var q = quotas[i];
            if (q.Limit <= 0) continue;
            any = true;
            if (!IsQuotaExhausted(q)) remaining = true;
            else if ((account.Provider is AiProvider.Codex or AiProvider.Antigravity) && IsWeeklyQuota(q))
                return true;
        }
        return any && !remaining;
    }
}
