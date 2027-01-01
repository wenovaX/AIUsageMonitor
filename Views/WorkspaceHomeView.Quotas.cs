using System.Globalization;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView
{
    private static Grid CreateQuotaRow()
    {
        var row = new Grid { ColumnSpacing = 6, ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        row.Add(new Label { FontAttributes = FontAttributes.Bold }, 0);
        row.Add(new Label { VerticalOptions = LayoutOptions.Center }, 1);
        return row;
    }

    private bool _resetQuotaScroll;

    private void RenderAntigravityDetails(IReadOnlyList<ProviderQuota> quotas)
    {
        var now = DateTimeOffset.Now;
        var identity = WorkspaceProviderIdentity.For(_viewModel.Registry[AiProvider.Antigravity]);
        var culture = CultureInfo.GetCultureInfo(LocalizationManager.ActiveLanguage);
        if (quotas.Count == 0 || !AntigravityDetailsScroll.IsVisible)
            SetDetailContent(0, "workspace.no_snapshot");
        if (quotas.Count == 0) return;
        DetailQuotas.IsVisible = false;
        int index = 0;
        foreach (var group in quotas.GroupBy(q => q.Scope))
        {
            var accent = group.Key == "gemini" ? identity.ShortArc : identity.LongArc;
            var header = DetailRow(index++, static () => new Label());
            header.Text = QuotaDisplay.ScopeLabel(group.First());
            header.FontSize = _detailPlatform.Layout.CaptionSize;
            header.TextColor = accent;
            foreach (var quota in group)
            {
                var row = DetailRow(index++, CreateQuotaRow);
                var caption = (Label)row.Children[0];
                var reset = (Label)row.Children[1];
                caption.FontSize = _detailPlatform.Layout.TimeSize;
                reset.FontSize = _detailPlatform.Layout.DateSize;
                bool due = QuotaDisplay.IsResetDue(quota, now);
                caption.Text = $"{QuotaDisplay.WindowLabel(quota)} {QuotaDisplay.RemainingLabel(quota, now, windows: group)}".Trim();
                if (!due && quota.CachedUntil.HasValue) caption.Text += " · " + LocalizationManager.Text("workspace.quota_cached");
                caption.TextColor = accent;
                reset.Text = due ? LocalizationManager.Text("workspace.reset_due_mac")
                    : quota.Disabled ? QuotaDisplay.DisabledWindowLabel(quota, group, now)
                    : quota.Limit <= 0 ? LocalizationManager.Text("workspace.missing_window_mac")
                    : quota.ResetsAt?.ToLocalTime().ToString("g", culture) ?? "—";
                reset.TextColor = AppPalette.Get("TextSecondary");
            }
            if (group.Key == "non_gemini" && group.Any(q => q.RequiresCredits != false))
            {
                var note = DetailRow(index++, static () => new Label());
                note.Text = LocalizationManager.Text(group.All(q => q.RequiresCredits == true)
                    ? "workspace.external_credits_required" : "workspace.external_access_unknown");
                note.FontSize = _detailPlatform.Layout.DateSize;
                note.TextColor = AppPalette.Get("Warning");
            }
        }
        while (AntigravityDetailsRows.Children.Count > index)
            AntigravityDetailsRows.Children.RemoveAt(AntigravityDetailsRows.Children.Count - 1);
        AntigravityDetailsScroll.HeightRequest = _compactDetailLayout ? _detailPlatform.Layout.CompactQuotaHeight : 114;
        AntigravityDetailsScroll.IsVisible = true;
        // Wait for the first non-empty reading. A refresh of the same account
        // must leave the user's position within the drawer intact.
        if (_resetQuotaScroll)
        {
            _resetQuotaScroll = false;
            if (AntigravityDetailsScroll.ScrollY > 0)
                _ = AntigravityDetailsScroll.ScrollToAsync(0, 0, false);
        }
    }
}
