using Microsoft.Maui.Controls;

namespace AIUsageMonitor.Views;

public abstract class MainPageTabView : ContentView
{
    private MainPage Owner => (MainPage)BindingContext;

    protected void OnOpenSlackApiClicked(object? sender, EventArgs e) => Owner.OnOpenSlackApiClicked(sender, e);
    protected void OnSlackTestClicked(object? sender, EventArgs e) => Owner.OnSlackTestClicked(sender, e);
    protected void OnScheduledTestClicked(object? sender, EventArgs e) => Owner.OnScheduledTestClicked(sender, e);
    protected void OnDecreaseRefreshConcurrencyClicked(object? sender, EventArgs e) => Owner.OnDecreaseRefreshConcurrencyClicked(sender, e);
    protected void OnIncreaseRefreshConcurrencyClicked(object? sender, EventArgs e) => Owner.OnIncreaseRefreshConcurrencyClicked(sender, e);
    protected void OnLanguageSelectionChanged(object? sender, EventArgs e) => Owner.OnLanguageSelectionChanged(sender, e);
    protected void OnOpenCursorStorageFolderClicked(object? sender, EventArgs e) => Owner.OnOpenCursorStorageFolderClicked(sender, e);
    protected void OnOpenCodexSiteClicked(object? sender, TappedEventArgs e) => Owner.OnOpenCodexSiteClicked(sender, e);
    protected void OnOpenGitHubSourceClicked(object? sender, EventArgs e) => Owner.OnOpenGitHubSourceClicked(sender, e);
    protected void OnOpenGitHubReleasesClicked(object? sender, EventArgs e) => Owner.OnOpenGitHubReleasesClicked(sender, e);
}
