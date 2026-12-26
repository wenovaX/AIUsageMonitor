using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;
using static AIUsageMonitor.Services.AiProvider;
using static AIUsageMonitor.Services.ProviderPlanTier;

static void Check(AiProvider provider, string raw, ProviderPlanTier expected, string? badge = null)
{
    var plan = ProviderPlans.Resolve(provider, raw);
    if (plan.Tier != expected || (badge != null && ProviderPlans.Badge(provider, plan.Display) != badge))
        throw new Exception($"{provider} {raw}: {plan}");
    if (ProviderPlans.IsPaid(plan.Tier) != (expected != Unknown && expected != Free))
        throw new Exception($"Incorrect paid filter: {raw}");
}

LocalizationManager.Initialize("en");
Check(Codex, "free", Free, "Free");
Check(Codex, "go", Go, "Go");
Check(Codex, "PLUS", Plus, "Plus");
foreach (var raw in new[] { "prolite", "Pro Lite", "pro_lite", " PRO-LITE " })
    Check(Codex, raw, ProLite, "Pro Lite");
Check(Codex, "pro", Pro, "Pro");
Check(Codex, "promax", ProMax, "Pro Max");
Check(Codex, "team", Team, "Team");
foreach (var raw in new[] { "business", "self_serve_business_prolite", "self_serve_business_usage_based" })
    Check(Codex, raw, Business);
foreach (var raw in new[] { "ent26", "hc_consumption", "law", "finserv", "enterprise_cbp_automation", "enterprise_cbp_usage_based", "enterprise" })
    Check(Codex, raw, Enterprise);
foreach (var raw in new[] { "edu", "edu_plus", "edu_pro", "sci", "sci_plus" })
    Check(Codex, raw, Academic);
Check(Antigravity, "Antigravity Starter Quota", Free, "Free");
Check(Antigravity, "Google AI Plus", Plus, "Plus");
Check(Antigravity, "Google AI Pro", Pro, "Pro");
Check(Antigravity, "Google AI Ultra (20x)", Ultra, "Ultra 20x");
Check(Antigravity, "Gemini Enterprise", Enterprise, "Enterprise");
Check(Antigravity, "prolite", Unknown);
Check(Codex, "Google AI Pro", Unknown);
Check(GeminiApi, "Monthly", Unknown);
if ((int)OpenAiApi != 3 || (int)GeminiApi != 4 || ProviderAvailability.Supports((AiProvider)2))
    throw new InvalidOperationException("Persisted provider IDs changed or a retired ID is active.");
foreach (var raw in new[] { "", "unknown", "Professional", "Not Free", "pro+", "Pro Lite Trial", "ultramarine" })
{
    Check(Antigravity, raw, Unknown);
    Check(Codex, raw, Unknown);
}
LocalizationManager.Initialize("ko");
Check(Antigravity, "Antigravity Starter Quota", Free, "무료");
if (new CodexAccount { plan_type = "prolite" }.PlanDisplay != "Pro Lite" ||
    new CloudAccount { plan_type = "Pro Trial" }.PlanDisplay != "Pro Trial")
    throw new Exception("Account model display disagrees with badge rules");
Console.WriteLine("PASS provider plans, CLI identifiers, display names, localization, paid filter and unknown plans");
