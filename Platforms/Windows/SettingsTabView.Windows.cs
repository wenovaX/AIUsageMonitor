using AIUsageMonitor.PlatformAbstractions;

namespace AIUsageMonitor.Views;

public partial class SettingsTabView
{
    private sealed class SettingsViewPlatform(SettingsTabView view) : ISettingsViewPlatform
    {
        public void Configure()
        {
            view.AdditionalSettings.Expanded = true;
            view.TabShown += async (_, _) =>
            {
                view.ApplyTheme();
                if (view.AntigravityCliRow.IsVisible)
                    await view.UpdateAntigravityCliStatusAsync();
            };
        }
    }
}
