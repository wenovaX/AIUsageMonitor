using AIUsageMonitor.Localization;
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

public partial class SettingsTabView : MainPageTabView
{
    private readonly ISettingsViewPlatform _platform;
    private AntigravityCliStatus.Result? _installedCli;
    private long _cliValidUntil;

    public SettingsTabView()
    {
        InitializeComponent();
        _platform = new SettingsViewPlatform(this);
        _platform.Configure();
    }

    private async void OnAntigravityCliCheckClicked(object? sender, EventArgs e) =>
        await UpdateAntigravityCliStatusAsync(manual: true);

    private async Task UpdateAntigravityCliStatusAsync(bool manual = false)
    {
        if (!AntigravityCliCheckButton.IsEnabled) return;
        AntigravityCliCheckButton.IsEnabled = false;
        var context = BindingContext;
        bool StillVisible() => context is MainPage { CurrentTab: "Settings" } &&
            BindingContext == context && IsLoaded && IsVisible;
        try
        {
            // Only a successful version check is cached. Account links may change on every visit.
            AntigravityCliStatus.Result status;
            if (!manual && _installedCli is { } cached && Environment.TickCount64 < _cliValidUntil)
                status = cached;
            else
            {
                AntigravityCliGuideButton.IsVisible = false;
                AntigravityCliStatusLabel.Text = LocalizationManager.Text("settings.agy_checking");
                if (manual)
                {
                    await InputFeedback.AfterFrameAsync(this);
                    if (!StillVisible()) return;
                }
                status = DocumentationPreview.Enabled
                    ? new AntigravityCliStatus.Result(false, null)
                    : await AntigravityCliStatus.CheckAsync();
                _installedCli = status.Version == null ? null : status;
                _cliValidUntil = Environment.TickCount64 + 300_000;
            }
            if (manual && !StillVisible()) return;
            if (status.Version == null || BindingContext is not MainPage owner)
            {
                ShowCliStatus(status);
                return;
            }
            if (manual && !DocumentationPreview.Enabled)
            {
                await owner.RefreshAntigravityAsync();
                if (!StillVisible()) return;
            }
            var accounts = owner.ReadProviderAccounts().Where(a => a.Provider == AiProvider.Antigravity).ToArray();
            int linked = accounts.Count(a => a.AgyLinked && !a.AgyNeedsRelink);
            ShowCliStatus(status, LocalizationManager.Format(OperatingSystem.IsMacCatalyst()
                ? "settings.agy_profiles" : "settings.agy_profiles_windows", linked, accounts.Length));
        }
        catch (Exception ex)
        {
            Log.Error($"CLI check failed ({ex.GetType().Name})");
            if (!manual || StillVisible())
                AntigravityCliStatusLabel.Text = LocalizationManager.Text("settings.agy_version_unavailable");
        }
        finally { AntigravityCliCheckButton.IsEnabled = true; }
    }

#if DOCUMENTATION_PREVIEW && WINDOWS
    internal async Task CheckCliViewAsync()
    {
        _installedCli = new AntigravityCliStatus.Result(true, "Preview");
        _cliValidUntil = Environment.TickCount64 + 300_000;
        await UpdateAntigravityCliStatusAsync();
        if (!AntigravityCliStatusLabel.Text.Contains("Preview") || !AntigravityCliStatusLabel.Text.Contains('/'))
            throw new InvalidOperationException("Missing CLI version or linked account count.");
        await UpdateAntigravityCliStatusAsync(manual: true);
        if (_installedCli != null || !AntigravityCliGuideButton.IsVisible || !AntigravityCliCheckButton.IsEnabled)
            throw new InvalidOperationException("Manual CLI recheck reused an expired status.");
        await Task.Delay(200);
    }
#endif

    private void ShowCliStatus(AntigravityCliStatus.Result status, string? profiles = null)
    {
        var text = status.Version is { } version
            ? LocalizationManager.Format("settings.agy_installed", version)
            : LocalizationManager.Text(status.Found ? "settings.agy_version_unavailable" : "settings.agy_missing");
        AntigravityCliStatusLabel.Text = profiles == null ? text : text + "\n" + profiles;
        AntigravityCliGuideButton.IsVisible = !status.Found;
    }

    private async void OnAntigravityCliGuideClicked(object? sender, EventArgs e)
    {
        if (BindingContext is MainPage page) await page.OpenLinkAsync(AntigravityCliStatus.InstallGuide);
    }

    private void OnThemeButtonClicked(object? sender, EventArgs e)
    {
        if (BindingContext is MainPage owner)
        {
            owner.OnThemeSelected(sender, e);
            ApplyTheme();
        }
    }

    private async void OnOpenDataClicked(object? sender, EventArgs e) => await _platform.OpenDataAsync();

    private async void OnResetDataClicked(object? sender, EventArgs e) => await _platform.ResetDataAsync();

    private void ApplyTheme()
    {
        if (BindingContext is not MainPage owner)
            return;

        ThemeDetail.Text = LocalizationManager.Text(AppPalette.OverrideFailed ? "settings.theme_invalid" :
            AppPalette.HasOverrides ? "settings.theme_custom" : "settings.theme_detail");
        ThemeDetail.TextColor = AppPalette.Get(AppPalette.OverrideFailed ? "Warning" : "TextSecondary");
        string theme = owner.NotificationSettings.ThemeCode;
        ApplySelection(DarkThemeButton, Equals(DarkThemeButton.CommandParameter, theme));
        ApplySelection(LightThemeButton, Equals(LightThemeButton.CommandParameter, theme));
        _platform.ApplyTheme();
    }

    private static void ApplySelection(Button button, bool selected)
    {
        button.BackgroundColor = selected ? AppPalette.Get("WorkspaceSelection") : Colors.Transparent;
        button.TextColor = AppPalette.Get(selected ? "Accent" : "TextSecondary");
        button.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
        SemanticProperties.SetDescription(button, selected
            ? LocalizationManager.Format("workspace.selected_filter", button.Text)
            : button.Text);
    }
}
