using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using Microsoft.Extensions.DependencyInjection;

namespace AIUsageMonitor
{
    public partial class App : Application
    {
        private readonly PlatformManager _platformManager;
        private readonly IServiceProvider _services;

        public App(PlatformManager platformManager, NotificationService notificationService, IServiceProvider services)
        {
            _platformManager = platformManager;
            _services = services;
            var notificationSettings = notificationService.Settings;
            string languageCode = LocalizationManager.NormalizePreference(notificationSettings.LanguageCode);
            if (notificationSettings.LanguageCode != languageCode)
                notificationSettings.LanguageCode = languageCode;
#if DOCUMENTATION_PREVIEW
            languageCode = Environment.GetCommandLineArgs().Contains("--ko") ? "ko" : "en";
            notificationSettings.LanguageCode = languageCode;
            notificationSettings.ThemeCode = Environment.GetCommandLineArgs().Contains("--light") ? "light" : "dark";
#endif
            LocalizationManager.Initialize(languageCode);
            InitializeComponent();
            AppPalette.Apply(this, notificationSettings.ThemeCode);
        }


        protected override Window CreateWindow(IActivationState? activationState)
        {
            var shell = _services.GetRequiredService<AppShell>();
            var mainWindow = new Window(shell);
            _platformManager.Current.Initialize(mainWindow);
            return mainWindow;
        }
    }
}
