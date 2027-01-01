using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

internal static class AntigravityQuotaRules
{
    // A disabled 5h row explains a blocked window. An isolated disabled row
    // must not displace an otherwise usable API snapshot for that family.
    internal static IReadOnlyList<ModelQuotaInfo> UsableWindows(IReadOnlyList<ModelQuotaInfo> rows) =>
        !rows.Any(row => row.Disabled) ? rows :
        rows.Where(row => !row.Disabled || rows.Any(other => !other.Disabled &&
            other.ModelId == row.ModelId && other.WindowDurationSeconds != row.WindowDurationSeconds)).ToArray();

    // Windows can receive a valid Google snapshot even if the independent agy
    // probe failed. A verified Gemini response (including weekly only) replaces
    // the entire previous Gemini set. Otherwise only a unique reset can tie an
    // unlabelled Google balance to a previously verified period.
    internal static bool ApplyQuotas(CloudAccount account, List<ModelQuotaInfo> api,
        IReadOnlyList<ModelQuotaInfo> cli, string plan, DateTimeOffset now)
    {
        static bool SameWindow(ModelQuotaInfo a, ModelQuotaInfo b) =>
            a.WindowDurationSeconds == b.WindowDurationSeconds &&
            IsGemini(a.ModelId, a.display_name) == IsGemini(b.ModelId, b.display_name);

        var windows = UsableWindows(cli);
        if (windows.Count == 0 && account.quotas.Count > 0 &&
            !api.Any(row => row.RemainingPercent > 0 || row.ResetAt > now))
            throw new QuotaUnavailableException("No current quota data. Saved quotas were not replaced.");
        var merged = api.Where(row => !windows.Any(window => SameWindow(row, window))).ToList();
        foreach (var window in windows)
        {
            var matching = api.Where(row => SameWindow(row, window)).ToArray();
            if (matching.Length > 0 && matching.All(q => q.RequiresCredits == true)) window.RequiresCredits = true;
            else if (matching.Length > 0 && matching.All(q => q.RequiresCredits == false)) window.RequiresCredits = false;
            merged.Add(window);
        }
        if (merged.Count == 0) throw new QuotaUnavailableException("No usable quota data.");

        bool cached = false;
        if (!windows.Any(q => q.ModelId == "agy-gemini") && !ChangedPlan(account.plan_type, plan))
        {
            foreach (var old in account.quotas)
            {
                if (old.ModelId != "agy-gemini" || old.Disabled ||
                    old.WindowDurationSeconds is not (QuotaWindows.FiveHourWindow or QuotaWindows.WeeklyWindow) ||
                    merged.Any(q => SameWindow(q, old))) continue;

                if (MatchGeminiReset(old, account, api, now) is { } current)
                {
                    merged.Add(current);
                    continue;
                }

                // Bound both windows by one short period. A repeated failure or
                // restart must never renew the lifetime of an old reading.
                var read = account.last_updated is { } stamp ? new DateTimeOffset(stamp.ToUniversalTime()) : now;
                if (read > now) read = now;
                var until = old.CachedUntil ?? read.AddSeconds(QuotaWindows.FiveHourWindow);
                if (old.ResetAt is { } reset && reset < until) until = reset;
                if (until <= now) continue;
                old.CachedUntil = until;
                merged.Add(old);
                cached = true;
            }
        }
        account.UpdateQuotas(merged);
        return cached;
    }

    private static ModelQuotaInfo? MatchGeminiReset(ModelQuotaInfo old, CloudAccount account,
        List<ModelQuotaInfo> api, DateTimeOffset now)
    {
        // The terminal can hold the CLI profile for hours. Reuse only the period,
        // never the old balance. Matching by time left would confuse 5h and weekly.
        if (old.ResetAt is not { } reset || reset <= now ||
            account.quotas.Any(q => q.ModelId == "agy-gemini" && q.ResetAt == reset &&
                q.WindowDurationSeconds != old.WindowDurationSeconds)) return null;

        ModelQuotaInfo? limiting = null;
        bool? credits = null;
        foreach (var row in api)
        {
            if (row.ResetAt != reset || !IsGemini(row.ModelId, row.display_name)) continue;
            if (row.WindowDurationSeconds.HasValue) return null;
            if (row.Disabled || row.CachedUntil.HasValue || row.RemainingFraction is not (>= 0 and <= 1)) continue;

            // Follow the same limiting-model and credit consensus rules as the card.
            if (limiting == null) credits = row.RequiresCredits;
            else if (credits != row.RequiresCredits) credits = null;
            if (limiting == null || row.IsPreferredTo(limiting)) limiting = row;
        }
        if (limiting == null) return null;
        return new ModelQuotaInfo
        {
            ModelId = old.ModelId, display_name = old.display_name, WindowDurationSeconds = old.WindowDurationSeconds,
            ResetAt = limiting.ResetAt, resetTime = limiting.resetTime, RequiresCredits = credits,
            RemainingFraction = limiting.RemainingFraction, percentage = limiting.percentage
        };
    }

    private static bool ChangedPlan(string previous, string current)
    {
        if (string.IsNullOrWhiteSpace(current) || previous == current) return false;
        var before = ProviderPlans.Classify(AiProvider.Antigravity, previous);
        var after = ProviderPlans.Classify(AiProvider.Antigravity, current);
        return before != ProviderPlanTier.Unknown && after != ProviderPlanTier.Unknown && before != after;
    }

    internal static bool IsGemini(string? id, string name)
    {
        if (id == "agy-external") return false;
        if (id == "agy-gemini") return true;
        var normalized = name.Replace("-", "").Replace("_", "").Replace(" ", "");
        return !normalized.Contains("nongemini", StringComparison.OrdinalIgnoreCase) &&
            (id?.Contains("gemini", StringComparison.OrdinalIgnoreCase) == true ||
             normalized.Contains("gemini", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsInternalModel(string? value)
    {
        var path = value.AsSpan();
        var name = path[(path.LastIndexOf('/') + 1)..];
        return name.StartsWith("chat_", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("tab_", StringComparison.OrdinalIgnoreCase);
    }
}
