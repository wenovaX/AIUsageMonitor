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
QuotaDisplayTests.Run();
CardRefreshGestureTests.Run();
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

AccountDirectoryTests.Run();
AntigravityCacheTests.Run();

var mac = new ProviderRegistry(ProviderPlatform.Mac);
var windows = new ProviderRegistry(ProviderPlatform.Windows);
if (!mac.Filters.Select(d => d.Id).SequenceEqual([Antigravity, Codex]) ||
    !mac.AddOptions.Select(d => d.Id).SequenceEqual([Antigravity, Codex]) ||
    !windows.Filters.Select(d => d.Id).SequenceEqual([Antigravity, Codex, OpenAiApi, GeminiApi]) ||
    !windows.AddOptions.Select(d => d.Id).SequenceEqual([Antigravity, GeminiApi, Codex, OpenAiApi]) ||
    windows[GeminiApi].Group != Antigravity || windows[OpenAiApi].Group != Codex ||
    windows[Codex].Heading != "OpenAI" || mac.CanRefresh(GeminiApi) || mac.Supports((AiProvider)2))
    throw new Exception("Platform, section, menu or filter order changed");
foreach (var descriptor in windows.Filters)
    if (descriptor.AddTextKey is { } key && LocalizationManager.Text(key) == key)
        throw new Exception("Missing provider menu translation");
foreach (var invalid in new[]
{
    windows[Codex], windows[Codex] with { Id = (AiProvider)2, Order = 8 },
    windows[Codex] with { Id = (AiProvider)8, Group = (AiProvider)9, Order = 8 },
    windows[Codex] with { Id = (AiProvider)8, Group = GeminiApi, Order = 8 }
})
{
    try { _ = new ProviderRegistry(ProviderPlatform.Windows, invalid); }
    catch (ArgumentException) { continue; }
    throw new Exception("Accepted invalid registration");
}
if (!Enum.GetValues<ProviderPlanTier>().SequenceEqual(
    [Unknown, Free, Go, Plus, ProLite, Pro, ProMax, Ultra, Academic, Team, Business, Enterprise]))
    throw new Exception("Review plan ordering and badge tests for new tiers");
Check((AiProvider)99, "Google AI Pro", Unknown, "Google AI Pro");
Check((AiProvider)99, "Pro", Unknown, "Pro");
Console.WriteLine("PASS provider registration, menu groups, filter order, platform support, plan order and isolation");
