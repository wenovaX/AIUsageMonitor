using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using CommunityToolkit.Maui;
#if WINDOWS
using H.NotifyIcon;
#endif
using AIUsageMonitor.PlatformAbstractions;
#if WINDOWS || MACCATALYST
using AIUsageMonitor.PlatformImplementations;
#endif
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
            builder.Services.AddSingleton<TokenStorageService>();
            builder.Services.AddSingleton<NotificationService>();
            builder.Services.AddSingleton<AccountDigestCoordinator>();
            builder.Services.AddSingleton<WorkspaceAliases>();
            builder.Services.AddTransient<WorkspaceHomeViewModel>(services =>
                new WorkspaceHomeViewModel(services.GetRequiredService<WorkspaceAliases>()));
            builder.Services.AddSingleton<AccountManagerService>();
            builder.Services.AddSingleton<CodexAccountManagerService>();
            builder.Services.AddSingleton<AccountFileService>();
            builder.Services.AddSingleton<OpenAIAuthService>();
            builder.Services.AddSingleton<CodexApiService>();
            builder.Services.AddSingleton<CodexCliService>();
            builder.Services.AddSingleton<GoogleApiService>();
            builder.Services.AddSingleton<OAuthService>();
            builder.Services.AddSingleton<GoogleRadarService>();
            builder.Services.AddSingleton<ApiProjectUsageService>();
            builder.Services.AddTransient<AppShell>();
            builder.Services.AddTransient(serviceProvider => new MainPage(
                serviceProvider.GetRequiredService<PlatformManager>(),
                serviceProvider.GetRequiredService<TokenStorageService>(),
                serviceProvider.GetRequiredService<NotificationService>(),
                serviceProvider.GetRequiredService<AccountDigestCoordinator>(),
                serviceProvider.GetRequiredService<AccountFileService>(),
                serviceProvider.GetRequiredService<WorkspaceHomeViewModel>(),
                serviceProvider.GetRequiredService<AccountManagerService>(),
                serviceProvider.GetRequiredService<CodexAccountManagerService>(),
                serviceProvider.GetRequiredService<OpenAIAuthService>(),
                serviceProvider.GetRequiredService<CodexApiService>(),
                serviceProvider.GetRequiredService<CodexCliService>(),
                serviceProvider.GetRequiredService<GoogleRadarService>(),
                serviceProvider.GetRequiredService<ApiProjectUsageService>()));

#if DEBUG
    		builder.Logging.AddDebug();
#endif

            return builder.Build();
        }

    }
}
