using System.ComponentModel;
using AIUsageMonitor.Localization;

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView
{
    private void AddSectionJumpButton(string title, string mark, string accentKey, VisualElement section)
    {
        var description = LocalizationManager.Format("workspace.jump_to_section", title);
        var button = new Button
        {
            Style = (Style)Application.Current!.Resources["WorkspaceToolbarButtonStyle"],
            Text = mark,
            FontAttributes = FontAttributes.Bold,
            WidthRequest = 30,
            HeightRequest = 32,
            MinimumWidthRequest = 30,
            Padding = 0
        };
        button.SetDynamicResource(Button.TextColorProperty, accentKey);
        SemanticProperties.SetDescription(button, description);
        ToolTipProperties.SetText(button, description);
        button.Clicked += async (_, _) => await AccountScroll.ScrollToAsync(section, ScrollToPosition.Start, animated: true);
        ServiceJumpButtons.Children.Add(button);
    }

    private void OnAccountViewportChanged(object? sender, EventArgs e) => UpdateServiceJumpRail();

    private void OnAccountScrollPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScrollView.ContentSize))
            UpdateServiceJumpRail();
    }

    private void UpdateServiceJumpRail()
    {
        if (ServiceJumpRail is null)
            return;

        bool hasDestinations = ServiceJumpButtons.Children.Count > 1;
        // Reserve the gutter while groups are present so showing the rail never rewraps the gauges.
        var gutterWidth = new GridLength(hasDestinations ? 42 : 0);
        if (ServiceJumpGutter.Width != gutterWidth)
            ServiceJumpGutter.Width = gutterWidth;

        var viewport = AccountScroll.Height;
        var overflow = AccountScroll.ContentSize.Height - viewport;
        if (!OperatingSystem.IsMacCatalyst()) overflow -= _detailScrollInset;
        ServiceJumpRail.IsVisible = hasDestinations && viewport > 0 && overflow >= Math.Max(88, viewport * 0.15);
    }
}
