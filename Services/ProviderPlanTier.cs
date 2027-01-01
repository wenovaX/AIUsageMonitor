using AIUsageMonitor.Localization;

namespace AIUsageMonitor.Services;

// Ordered for the workspace's descending plan sort. Never infer a subscription
// from the number of quota windows, exhaustion, or a billing period.
internal enum ProviderPlanTier
{
    Unknown, Free, Go, Plus, ProLite, Pro, ProMax, Ultra, Academic, Team, Business, Enterprise
}

internal readonly record struct ProviderPlan(ProviderPlanTier Tier, string Display);

internal static class ProviderPlans
{
    // The app-server can use compact names where the ID token uses snake_case.
    // Keep punctuation such as '+' and never equate different plans in the same tier.
    private static string Identifier(string raw) =>
        string.Concat(raw.Where(c => !char.IsWhiteSpace(c) && c is not '_' and not '-')).ToLowerInvariant();

    internal static bool SameCodexPlan(string plan, string? claim) =>
        !string.IsNullOrWhiteSpace(claim) && (plan.Equals(claim, StringComparison.OrdinalIgnoreCase) ||
            Identifier(plan) == Identifier(claim));

    internal static ProviderPlan Resolve(AiProvider provider, string? plan)
    {
        var raw = plan?.Trim() ?? "";
        var key = Identifier(raw);
        if (provider == AiProvider.Codex)
        {
            // Codex app-server PlanType. Preserve the variant rather than guessing
            // a local price or multiplier from a generic "pro" response.
            return key switch
            {
                "free" => new(ProviderPlanTier.Free, "Free"),
                "go" => new(ProviderPlanTier.Go, "Go"),
                "plus" => new(ProviderPlanTier.Plus, "Plus"),
                "prolite" => new(ProviderPlanTier.ProLite, "Pro Lite"),
                "pro" or "pro(more)" => new(ProviderPlanTier.Pro, "Pro"),
                "promax" or "pro(max)" => new(ProviderPlanTier.ProMax, "Pro Max"),
                "pro100" => new(ProviderPlanTier.ProLite, "Pro 100"),
                "pro200" => new(ProviderPlanTier.Pro, "Pro 200"),
                "pro500" => new(ProviderPlanTier.ProMax, "Pro 500"),
                "team" => new(ProviderPlanTier.Team, "Team"),
                "business" => new(ProviderPlanTier.Business, "Business"),
                "selfservebusinessprolite" => new(ProviderPlanTier.Business, "Business Pro Lite"),
                "selfservebusinessusagebased" => new(ProviderPlanTier.Business, "Business Usage Based"),
                "enterprise" or "ent26" or "hc" or "hcconsumption" or "law" or "finserv" =>
                    new(ProviderPlanTier.Enterprise, "Enterprise"),
                "enterprisecbpautomation" => new(ProviderPlanTier.Enterprise, "Enterprise Automation"),
                "enterprisecbpusagebased" => new(ProviderPlanTier.Enterprise, "Enterprise Usage Based"),
                "education" or "edu" => new(ProviderPlanTier.Academic, "Edu"),
                "eduplus" => new(ProviderPlanTier.Academic, "Edu Plus"),
                "edupro" => new(ProviderPlanTier.Academic, "Edu Pro"),
                "sci" => new(ProviderPlanTier.Academic, "Research"),
                "sciplus" => new(ProviderPlanTier.Academic, "Research Plus"),
                _ => new(ProviderPlanTier.Unknown, raw.Length == 0 ? "—" : raw)
            };
        }

        if (provider != AiProvider.Antigravity) return new(ProviderPlanTier.Unknown, raw);
        return key switch
        {
            "free" or "무료" or "starter" or "freetier" or "googleaifree" or "antigravitystarterquota" or "antigravityfree" =>
                new(ProviderPlanTier.Free, LocalizationManager.Text("workspace.plan_free")),
            "googleaiplus" or "googleaiplusplan" => new(ProviderPlanTier.Plus, "Google AI Plus"),
            "pro" or "googleaipro" or "googleaiproplan" or "antigravitypro" or "antigravityproquota" =>
                new(ProviderPlanTier.Pro, "Google AI Pro"),
            "ultra" or "googleaiultra" or "googleaiultraplan" or "antigravityultra" or "antigravityultraquota" =>
                new(ProviderPlanTier.Ultra, "Google AI Ultra"),
            "googleaiultra5x" or "googleaiultra(5x)" or "ultra5x" => new(ProviderPlanTier.Ultra, "Google AI Ultra 5x"),
            "googleaiultra20x" or "googleaiultra(20x)" or "ultra20x" => new(ProviderPlanTier.Ultra, "Google AI Ultra 20x"),
            "geminienterprise" or "enterprise" => new(ProviderPlanTier.Enterprise, "Gemini Enterprise"),
            _ => new(ProviderPlanTier.Unknown, raw.Length == 0 || key == "unknown"
                ? LocalizationManager.Text("workspace.plan_unknown") : raw)
        };
    }

    internal static string Badge(AiProvider provider, string? display) => (provider, display) switch
    {
        (AiProvider.Antigravity, "Google AI Plus" or "Google AI Pro" or "Google AI Ultra" or "Google AI Ultra 5x" or "Google AI Ultra 20x")
            => display["Google AI ".Length..],
        (AiProvider.Antigravity, "Gemini Enterprise") => "Enterprise",
        (AiProvider.Codex, "Business Pro Lite") => "Biz Pro Lite",
        (AiProvider.Codex, "Business Usage Based") => "Biz Usage",
        (AiProvider.Codex, "Enterprise Automation") => "Ent. Auto",
        (AiProvider.Codex, "Enterprise Usage Based") => "Ent. Usage",
        (AiProvider.Codex, "Research Plus") => "Research+",
        _ => display ?? ""
    };

    internal static ProviderPlanTier Classify(AiProvider provider, string? plan) => Resolve(provider, plan).Tier;

    internal static bool IsPaid(ProviderPlanTier tier) =>
        tier is not (ProviderPlanTier.Unknown or ProviderPlanTier.Free);
}
