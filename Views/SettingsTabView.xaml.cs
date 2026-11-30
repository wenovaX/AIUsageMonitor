using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

public partial class SettingsTabView : MainPageTabView
{
    public SettingsTabView()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyTheme();
    }

    private void OnThemeButtonClicked(object? sender, EventArgs e)
    {
        if (BindingContext is MainPage owner)
        {
            owner.OnThemeSelected(sender, e);
            ApplyTheme();
        }
    }

    private void ApplyTheme()
    {
        if (BindingContext is not MainPage owner)
            return;

        string theme = owner.NotificationSettings.ThemeCode;
        foreach (var button in new[] { DarkThemeButton, LightThemeButton })
        {
            bool selected = Equals(button.CommandParameter, theme);
            button.BackgroundColor = selected ? AppPalette.Get("WorkspaceSelection") : Colors.Transparent;
            button.TextColor = AppPalette.Get(selected ? "Accent" : "TextSecondary");
            button.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
            SemanticProperties.SetDescription(button, selected
                ? LocalizationManager.Format("workspace.selected_filter", button.Text)
                : button.Text);
        }
        LanguagePicker.BackgroundColor = AppPalette.Get("SurfaceInset");
    }
}
