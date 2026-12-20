using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using CommunityToolkit.Maui;
using H.NotifyIcon;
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
                .UseNotifyIcon()
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                });

            builder.Services.AddSingleton<IPlatformController, WindowsController>();
            builder.Services.AddSingleton<PlatformManager>();
            builder.Services.AddSingleton<TokenStorageService>();
            builder.Services.AddSingleton<NotificationService>();
            builder.Services.AddSingleton<AccountDigestCoordinator>();
            builder.Services.AddSingleton<WorkspaceAliases>();
            builder.Services.AddTransient<WorkspaceHomeViewModel>(services =>
                new WorkspaceHomeViewModel(services.GetRequiredService<WorkspaceAliases>()));
            builder.Services.AddSingleton<AccountManagerService>();
            builder.Services.AddSingleton<CodexAccountManagerService>();
            builder.Services.AddSingleton<CursorAccountManagerService>();
            builder.Services.AddSingleton<AccountFileService>();
            builder.Services.AddSingleton<CursorDbTokenService>();
            builder.Services.AddSingleton<OpenAIAuthService>();
            builder.Services.AddSingleton<CodexApiService>();
            builder.Services.AddSingleton<CodexCliService>();
            builder.Services.AddSingleton<CursorApiService>();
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
                serviceProvider.GetRequiredService<CursorAccountManagerService>(),
                serviceProvider.GetRequiredService<CursorDbTokenService>(),
                serviceProvider.GetRequiredService<OpenAIAuthService>(),
                serviceProvider.GetRequiredService<CodexApiService>(),
                serviceProvider.GetRequiredService<CodexCliService>(),
                serviceProvider.GetRequiredService<CursorApiService>(),
                serviceProvider.GetRequiredService<GoogleRadarService>(),
                serviceProvider.GetRequiredService<ApiProjectUsageService>()));

#if DEBUG
    		builder.Logging.AddDebug();
#endif

            return builder.Build();
        }

    }
}
