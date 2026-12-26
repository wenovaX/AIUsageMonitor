using System.Globalization;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView
{
    private void RenderAntigravityDetails(IReadOnlyList<ProviderQuota> quotas)
    {
        SetDetailContent(0, "workspace.no_snapshot");
        if (quotas.Count == 0) return;
        DetailQuotas.IsVisible = false;
        var groups = DetailRow(0, static () => new Grid
        {
            ColumnDefinitions = { new(GridLength.Star), new(1), new(GridLength.Star) },
            ColumnSpacing = 14
        });
        if (groups.Children.Count == 0)
        {
            groups.Add(new QuotaGroup(), 0);
            groups.Add(new BoxView { Margin = new Thickness(0, 5) }, 1);
            groups.Add(new QuotaGroup(), 2);
        }
        var identity = WorkspaceProviderIdentity.For(AiProvider.Antigravity);
        var gemini = (QuotaGroup)groups.Children[0];
        var divider = (BoxView)groups.Children[1];
        var external = (QuotaGroup)groups.Children[2];
        gemini.Bind(quotas.Where(q => q.Scope == "gemini").ToArray(), identity.ShortArc);
        external.Bind(quotas.Where(q => q.Scope == "non_gemini").ToArray(), identity.LongArc);
        divider.Color = AppPalette.Get("Outline");
        divider.IsVisible = gemini.IsVisible && external.IsVisible;
        Grid.SetColumnSpan(gemini, divider.IsVisible ? 1 : 3);
        Grid.SetColumn(external, divider.IsVisible ? 2 : 0);
        Grid.SetColumnSpan(external, divider.IsVisible ? 1 : 3);
        AntigravityDetailsScroll.IsVisible = true;
    }

    private sealed class QuotaGroup : VerticalStackLayout
    {
        private readonly Label _title = Caption(15, true);
        private readonly Label _note = Caption(11);

        internal QuotaGroup()
        {
            var header = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 6 };
            _note.HorizontalTextAlignment = TextAlignment.End;
            header.Add(_title);
            header.Add(_note, 1);
            Children.Add(header);
        }

        private static Label Caption(int size, bool bold = false) => new()
        {
            FontSize = size, FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None,
            VerticalOptions = LayoutOptions.Center, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation
        };

        private static Grid CreateRow()
        {
            var row = new Grid
            {
                HeightRequest = 44, ColumnSpacing = 6,
                ColumnDefinitions = { new(49), new(GridLength.Star), new(GridLength.Auto) }
            };
            row.Add(Caption(13, true));
            row.Add(Caption(19, true), 1);
            var reset = new VerticalStackLayout { VerticalOptions = LayoutOptions.Center };
            reset.Children.Add(Caption(13, true));
            reset.Children.Add(Caption(11));
            row.Add(reset, 2);
            return row;
        }

        internal void Bind(ProviderQuota[] windows, Color accent)
        {
            IsVisible = windows.Length > 0;
            if (!IsVisible) return;
            _title.Text = WorkspaceGaugeTile.ScopeLabel(windows[0]);
            _title.TextColor = accent;
            _note.IsVisible = windows[0].Scope == "non_gemini" && windows.Any(q => q.RequiresCredits != false);
            _note.Text = LocalizationManager.Text(windows.All(q => q.RequiresCredits == true)
                ? "workspace.external_credits_required" : "workspace.external_access_unknown");
            _note.TextColor = AppPalette.Get("Warning");
            var culture = CultureInfo.GetCultureInfo(LocalizationManager.ActiveLanguage);
            while (Children.Count > windows.Length + 1) Children.RemoveAt(Children.Count - 1);
            for (int i = 0; i < windows.Length; i++)
            {
                var q = windows[i];
                if (Children.Count == i + 1) Children.Add(CreateRow());
                var row = (Grid)Children[i + 1];
                var period = (Label)row.Children[0];
                var value = (Label)row.Children[1];
                var stamp = (VerticalStackLayout)row.Children[2];
                var time = (Label)stamp.Children[0];
                var date = (Label)stamp.Children[1];
                period.Text = q.WindowDurationSeconds.HasValue ? WorkspaceGaugeTile.WindowLabel(q)
                    : LocalizationManager.Text("workspace.remaining_mac");
                period.TextColor = AppPalette.Get("TextSecondary");
                value.Text = q.Disabled ? WorkspaceGaugeTile.DisabledWindowLabel(q, windows)
                    : WorkspaceGaugeTile.RemainingLabel(q);
                value.FontSize = q.Disabled ? 13 : 19;
                value.TextColor = q.Disabled ? AppPalette.Get("TextMuted") : WorkspaceGaugeDrawable.QuotaColor(q, accent);
                var local = q.ResetsAt?.ToLocalTime();
                stamp.IsVisible = !q.Disabled && local.HasValue;
                time.HorizontalTextAlignment = date.HorizontalTextAlignment = TextAlignment.End;
                time.Text = local?.ToString("t", culture);
                time.TextColor = AppPalette.Get("TextStrong");
                date.Text = local.HasValue ? LocalizationManager.Format("workspace.reset_at", local.Value.ToString("M", culture)) : "";
                date.TextColor = AppPalette.Get("TextSecondary");
            }
        }
    }
}
