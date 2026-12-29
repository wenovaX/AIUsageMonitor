using CommunityToolkit.Maui;
using Foundation;

namespace AIUsageMonitor
{
    [Register("AppDelegate")]
    public class AppDelegate : MauiUIApplicationDelegate
    {
        protected override MauiApp CreateMauiApp()
        {
#if MAC_PERSONAL
            if (!AIUsageMonitor.Services.StorageManager.Start())
                return MauiApp.CreateBuilder().UseMauiApp<StorageUnavailableApp>().UseMauiCommunityToolkit().Build();
#endif
            return MauiProgram.CreateMauiApp();
        }
    }
}
