using Microsoft.Maui.Controls;

namespace AIUsageMonitor.Views;

public abstract class MainPageTabView : ContentView
{
    protected event EventHandler? TabShown;
    protected event EventHandler? TabHidden;
    private bool _active;

    protected MainPageTabView()
    {
        Loaded += (_, _) => SetActive(IsVisible);
        Unloaded += (_, _) => SetActive(false);
#if MACCATALYST
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(IsVisible)) SetActive(IsLoaded && IsVisible);
        };
#endif
    }

    private void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        if (active) TabShown?.Invoke(this, EventArgs.Empty);
        else TabHidden?.Invoke(this, EventArgs.Empty);
    }

    private MainPage Owner => (MainPage)BindingContext;

    protected void OnOpenSlackApiClicked(object? sender, EventArgs e) => Owner.OnOpenSlackApiClicked(sender, e);
    protected void OnSlackTestClicked(object? sender, EventArgs e) => Owner.OnSlackTestClicked(sender, e);
    protected void OnScheduledTestClicked(object? sender, EventArgs e) => Owner.OnScheduledTestClicked(sender, e);
    protected void OnDecreaseRefreshConcurrencyClicked(object? sender, EventArgs e) => Owner.OnDecreaseRefreshConcurrencyClicked(sender, e);
    protected void OnIncreaseRefreshConcurrencyClicked(object? sender, EventArgs e) => Owner.OnIncreaseRefreshConcurrencyClicked(sender, e);
    protected void OnLanguageSelectionChanged(object? sender, EventArgs e) => Owner.OnLanguageSelectionChanged(sender, e);
    protected void OnOpenCodexSiteClicked(object? sender, TappedEventArgs e) => Owner.OnOpenCodexSiteClicked(sender, e);
    protected void OnOpenGitHubSourceClicked(object? sender, EventArgs e) => Owner.OnOpenGitHubSourceClicked(sender, e);
    protected void OnOpenGitHubReleasesClicked(object? sender, EventArgs e) => Owner.OnOpenGitHubReleasesClicked(sender, e);
}
