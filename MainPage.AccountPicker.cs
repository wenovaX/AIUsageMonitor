#if MAC_PERSONAL || WINDOWS_PROJECTS
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;

namespace AIUsageMonitor;

// The UI only sees display data. The index refers to this invocation's immutable account order.
internal sealed record PickerMeter(string Period, string Time, string Remaining, double Fraction, string Ink);
internal sealed record PickerAccount(string Provider, string Name, string Email, string Plan,
    string PlanSurface, string PlanText, string Status, bool Busy, PickerMeter[] Meters,
    bool LinkOnRun = false, bool NeedsRepair = false);

public partial class MainPage
{
    private sealed record AgentChoice(ProviderAccount Account, TerminalProfile Profile, TerminalTarget? Target, bool Busy);

    private PickerAccount PickerRow(AgentChoice choice, bool anonymous, DateTimeOffset now)
    {
        var (account, _, target, busy) = choice;
        var windows = ProviderQuotaSummary.OverviewQuotas(account);
        var tier = account.Tier;
        string color(string role) => AppPalette.Get(role).ToArgbHex();
        var meters = windows.Take(2).Select((q, index) =>
        {
            bool due = QuotaDisplay.IsResetDue(q, now);
            string ink = due ? "CodexAccent" : WorkspaceGaugeDrawable.Band(q) switch
            {
                WorkspaceGaugeDrawable.QuotaBand.Exhausted => "Danger",
                WorkspaceGaugeDrawable.QuotaBand.Warning => "GaugeFillWarning",
                WorkspaceGaugeDrawable.QuotaBand.Medium => "GaugeFillMedium",
                _ => (ProviderPlans.IsPaid(tier) ? $"Plan{tier}" : "GaugeFill") + (index == 0 ? "Short" : "Long")
            };
            return new PickerMeter(QuotaDisplay.Period(q), QuotaDisplay.Countdown(account, windows, q, now),
                QuotaDisplay.RemainingLabel(q, now, account.HasError, windows),
                due || account.HasError || q.Disabled || q.Limit <= 0 ? -1 : Math.Clamp(1 - q.Used / q.Limit, 0, 1), color(ink));
        }).ToArray();
        bool repair = OperatingSystem.IsWindows() && account.AgyNeedsRelink;
        bool linkOnRun = account.Provider == AiProvider.Antigravity && target == null && !repair;
        string status = busy ? LocalizationManager.Text("picker.busy") :
            repair ? LocalizationManager.Text("workspace.agy_relink") :
            linkOnRun ? LocalizationManager.Text("picker.link_on_run") :
            account.HasError ? LocalizationManager.Text("picker.unavailable") :
            account.Provider is AiProvider.GeminiApi or AiProvider.OpenAiApi ? LocalizationManager.Text("launch_options.api_charges") :
            meters.Length == 0 ? LocalizationManager.Text("workspace.quota_pending") : "";
        return new(account.Provider.Label(), anonymous ? account.DisplayName : _workspaceHomeViewModel.DisplayName(account),
            anonymous ? "" : account.Email ?? "", ProviderPlans.Badge(account.Provider, account.PlanDisplay),
            color($"Plan{tier}Surface"), color($"Plan{tier}Text"), status, busy, meters, linkOnRun, repair);
    }
}
#endif
