#if MAC_PERSONAL
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor;

// Never construct the normal service graph against an absent or mismatched drive.
internal sealed class StorageUnavailableApp : Application
{
    public StorageUnavailableApp() => LocalizationManager.Initialize("system");

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var close = new Button { Text = LocalizationManager.Text("tray.exit_app") };
        close.Clicked += (_, _) => Quit();
        return new Window(new ContentPage
        {
            Content = new VerticalStackLayout
            {
                Padding = 32, Spacing = 20, MaximumWidthRequest = 470,
                HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center,
                Children =
                {
                    new Label { Text = AppBrand.Name, FontSize = 21, FontAttributes = FontAttributes.Bold },
                    new Label { Text = LocalizationManager.Text("settings.storage_unavailable"), FontSize = 15 },
                    close
                }
            }
        }) { Title = AppBrand.Name, Width = 520, Height = 320 };
    }
}
#endif
