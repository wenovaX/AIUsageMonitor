using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using CommunityToolkit.Maui;
#if WINDOWS
using H.NotifyIcon;
#endif
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.PlatformImplementations;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;

namespace AIUsageMonitor
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .UseMauiCommunityToolkit()
#if WINDOWS
                .UseNotifyIcon()
#endif
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                });

#if WINDOWS
            builder.Services.AddScoped<Microsoft.Maui.Animations.ITicker, WindowAnimationTicker>();
            builder.Services.AddSingleton<IPlatformController, WindowsController>();
#elif MACCATALYST
            builder.ConfigureMauiHandlers(handlers =>
                handlers.AddHandler<WorkspaceNavButton, WorkspaceNavButtonHandler>());
            builder.Services.AddSingleton<IPlatformController, MacCatalystController>();
#endif
            builder.Services.AddSingleton<PlatformManager>();
            builder.Services.AddSingleton<ICliPlatform>(CliPlatform.Current);
            builder.Services.AddSingleton<TokenStorageService>();
            builder.Services.AddSingleton<NotificationService>();
            builder.Services.AddSingleton<AccountDigestCoordinator>();
            builder.Services.AddSingleton<WorkspaceAliases>();
            // Register local observation adapters as IObservedProvider here.
            builder.Services.AddTransient(services => new AccountDirectory(
                services.GetRequiredService<AccountManagerService>().Accounts,
                services.GetRequiredService<CodexAccountManagerService>().Accounts,
#if MACCATALYST || WINDOWS_PROJECTS
                isAgyLinked: AntigravityProfiles.Current.IsLinked,
#endif
#if !MACCATALYST
                projects: services.GetRequiredService<ApiProjectUsageService>().Accounts,
#endif
                observations: services.GetServices<IObservedProvider>()));
            builder.Services.AddSingleton<AccountManagerService>();
            builder.Services.AddSingleton<CodexAccountManagerService>();
            builder.Services.AddSingleton<AccountFileService>();
            builder.Services.AddSingleton<AccountActions>();
            builder.Services.AddSingleton<OpenAIAuthService>();
            builder.Services.AddSingleton<CodexApiService>();
            builder.Services.AddSingleton<CodexCliService>();
            builder.Services.AddSingleton<CodexUsageService>();
            builder.Services.AddSingleton<GoogleApiService>();
            builder.Services.AddSingleton<OAuthService>();
            builder.Services.AddSingleton<GoogleRadarService>();
            builder.Services.AddSingleton<ApiProjectUsageService>();
            builder.Services.AddSingleton<IRefreshProviders, RefreshProviders>();
            builder.Services.AddTransient<AppShell>();
            builder.Services.AddTransient(serviceProvider =>
            {
                var directory = serviceProvider.GetRequiredService<AccountDirectory>();
                return new MainPage(
                    serviceProvider.GetRequiredService<PlatformManager>(),
                    serviceProvider.GetRequiredService<NotificationService>(),
                    serviceProvider.GetRequiredService<AccountDigestCoordinator>(),
                    serviceProvider.GetRequiredService<AccountActions>(),
                    directory,
                    new WorkspaceHomeViewModel(serviceProvider.GetRequiredService<WorkspaceAliases>(), directory.Registry),
                    serviceProvider.GetRequiredService<AccountManagerService>(),
                    serviceProvider.GetRequiredService<CodexAccountManagerService>(),
                    serviceProvider.GetRequiredService<IRefreshProviders>(),
                    serviceProvider.GetRequiredService<CodexCliService>());
            });

#if DEBUG
    		builder.Logging.AddDebug();
#endif

            return builder.Build();
        }

    }
}
