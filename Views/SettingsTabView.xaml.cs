using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

public partial class SettingsTabView : MainPageTabView
{
    public SettingsTabView()
    {
        InitializeComponent();
#if MACCATALYST
        ConfigureMacSettings();
#else
        AdditionalSettings.Expanded = true;
#endif
        AntigravityCliRow.IsVisible = OperatingSystem.IsWindows() || OperatingSystem.IsMacCatalyst();
        TabShown += async (_, _) =>
        {
            ApplyTheme();
            if (AntigravityCliRow.IsVisible)
                await UpdateAntigravityCliStatusAsync();
        };
    }

    private async void OnAntigravityCliCheckClicked(object? sender, EventArgs e) => await UpdateAntigravityCliStatusAsync(refreshMatched: true);

    private async Task UpdateAntigravityCliStatusAsync(bool refreshMatched = false)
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
#if MACCATALYST
            if (status.Version != null && BindingContext is MainPage owner)
            {
                var accounts = owner.ReadProviderAccounts().Where(a => a.Provider == AiProvider.Antigravity).ToArray();
                int linked = accounts.Count(a => a.AgyLinked);
                AntigravityCliStatusLabel.Text += "\n" + LocalizationManager.Format("settings.agy_profiles", linked, accounts.Length);
                if (refreshMatched)
                    await Task.WhenAll(accounts.Select(a => owner.RefreshWorkspaceAccountAsync(a.Provider, a.Id)));
            }
#endif
            AntigravityCliGuideButton.IsVisible = !status.Found;
        }
        finally
        {
            AntigravityCliCheckButton.IsEnabled = true;
        }
    }

    private async void OnAntigravityCliGuideClicked(object? sender, EventArgs e) =>
        await Launcher.Default.OpenAsync(AntigravityCliStatus.InstallGuide);

    private void OnThemeButtonClicked(object? sender, EventArgs e)
    {
        if (BindingContext is MainPage owner)
        {
            owner.OnThemeSelected(sender, e);
            ApplyTheme();
        }
    }

    private async void OnOpenDataClicked(object? sender, EventArgs e)
    {
#if MACCATALYST
        try { await LocalAppData.ShowInFinderAsync(); }
        catch (Exception ex)
        {
            Log.Error("Unable to open app data", ex);
            if (BindingContext is MainPage owner)
                await owner.DisplayAlertAsync(LocalizationManager.Text("errors.open_folder_failed_title"),
                    AppDataPaths.DataDirectory, LocalizationManager.Text("common.ok"));
        }
#else
        await Task.CompletedTask;
#endif
    }

    private async void OnResetDataClicked(object? sender, EventArgs e)
    {
#if MACCATALYST
        if (BindingContext is MainPage owner) await owner.ResetLocalDataAsync();
#else
        await Task.CompletedTask;
#endif
    }

    private void ApplyTheme()
    {
        if (BindingContext is not MainPage owner)
            return;

        ThemeDetail.Text = LocalizationManager.Text(AppPalette.OverrideFailed ? "settings.theme_invalid" :
            AppPalette.HasOverrides ? "settings.theme_custom" : "settings.theme_detail");
        ThemeDetail.TextColor = AppPalette.Get(AppPalette.OverrideFailed ? "Warning" : "TextSecondary");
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
    }
}
