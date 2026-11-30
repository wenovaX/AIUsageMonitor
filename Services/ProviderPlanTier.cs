namespace AIUsageMonitor.Services;

internal enum ProviderPlanTier
{
    Unknown,
    Entry,
    Paid,
    Premium,
    Organization
}

internal static class ProviderPlans
{
    internal static ProviderPlanTier Classify(AiProvider provider, string? plan)
    {
        if (string.IsNullOrWhiteSpace(plan))
            return ProviderPlanTier.Unknown;

        var key = string.Concat(plan.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        return (provider, key) switch
        {
            (AiProvider.Codex, "free") => ProviderPlanTier.Entry,
            (AiProvider.Codex, "go" or "plus") => ProviderPlanTier.Paid,
            (AiProvider.Codex, "pro") => ProviderPlanTier.Premium,
            (AiProvider.Codex, "team" or "business" or "enterprise") => ProviderPlanTier.Organization,
            (AiProvider.Antigravity, "free" or "무료" or "starter" or "antigravitystarterquota") => ProviderPlanTier.Entry,
            (AiProvider.Antigravity, "googleaipro" or "pro") => ProviderPlanTier.Paid,
            (AiProvider.Antigravity, "googleaiultra" or "ultra") => ProviderPlanTier.Premium,
            // A quota period or an unrecognized name does not confirm a paid plan.
            _ => ProviderPlanTier.Unknown
        };
    }

    internal static bool IsPaid(ProviderPlanTier tier) =>
        tier is ProviderPlanTier.Paid or ProviderPlanTier.Premium or ProviderPlanTier.Organization;
}
