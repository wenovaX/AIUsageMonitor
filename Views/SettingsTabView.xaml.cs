using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

public partial class SettingsTabView : MainPageTabView
{
    public SettingsTabView()
    {
        InitializeComponent();
        AntigravityCliRow.IsVisible = OperatingSystem.IsWindows();
        Loaded += async (_, _) =>
        {
            ApplyTheme();
            if (AntigravityCliRow.IsVisible)
                await UpdateAntigravityCliStatusAsync();
        };
    }

    private async void OnAntigravityCliCheckClicked(object? sender, EventArgs e) => await UpdateAntigravityCliStatusAsync();

    private async Task UpdateAntigravityCliStatusAsync()
    {
        if (!AntigravityCliCheckButton.IsEnabled)
            return;

        AntigravityCliCheckButton.IsEnabled = false;
        AntigravityCliGuideButton.IsVisible = false;
        AntigravityCliStatusLabel.Text = LocalizationManager.Text("settings.agy_checking");
        try
        {
            var status = DocumentationPreview.Enabled ? new AntigravityCliStatus.Result(false, null)
                : await AntigravityCliStatus.CheckAsync();
            AntigravityCliStatusLabel.Text = status.Version is { } version
                ? LocalizationManager.Format("settings.agy_installed", version)
                : LocalizationManager.Text(status.Found ? "settings.agy_version_unavailable" : "settings.agy_missing");
            AntigravityCliGuideButton.IsVisible = !status.Found;
        }
        finally
        {
            AntigravityCliCheckButton.IsEnabled = true;
        }
    }

    private async void OnAntigravityCliGuideClicked(object? sender, EventArgs e) =>
        await Launcher.Default.OpenAsync("https://antigravity.google/docs/getting-started/?tab=cli#download-and-install");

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
