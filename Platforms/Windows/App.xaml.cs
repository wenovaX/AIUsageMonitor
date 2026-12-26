using Microsoft.UI.Xaml;
using AIUsageMonitor.Services;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace AIUsageMonitor.WinUI
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    public partial class App : MauiWinUIApplication
    {
        /// <summary>
        /// Initializes the singleton application object.  This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        public App()
        {
            if (!SingleInstance.TryStart(AppDataPaths.UserDataDirectory))
                Environment.Exit(0);

            try { SessionLog.Start(AppDataPaths.UserDataDirectory); }
            catch { /* App-local storage may be unavailable during startup. */ }
            UnhandledException += (_, args) => SessionLog.Record(SessionEvent.WinUiUnhandled, args.Exception);
            try { InitializeComponent(); }
            catch (Exception error)
            {
                SessionLog.Record(SessionEvent.StartupFailed, error);
                throw;
            }
        }

        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }

}
