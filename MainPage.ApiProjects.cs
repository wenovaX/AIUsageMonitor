using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
#if WINDOWS
using Microsoft.UI.Xaml.Controls;
#endif

namespace AIUsageMonitor;

public partial class MainPage
{
    private Task ShowApiProjectNoticeAsync(ProviderAccount snapshot)
    {
        string notice = snapshot.Notice ?? "";
#if WINDOWS
        return ShowWindowsNoticeAsync(snapshot.Provider.Label(), notice);
#else
        return DisplayAlertAsync(snapshot.Provider.Label(), notice, LocalizationManager.Text("common.ok"));
#endif
    }

    private async Task ConnectApiProjectAsync(AiProvider provider)
    {
#if WINDOWS
        using var request = _refresh.Operations.TryBegin();
        if (request == null) return;
        try
        {
            if (_platformWindow?.Content?.XamlRoot is not { } root) return;
            if (!_refresh.ProjectsLoaded)
                throw new InvalidDataException();
            bool openAi = provider == AiProvider.OpenAiApi;
            var project = new TextBox { Header = LocalizationManager.Text("api_projects.project_id"), MaxLength = 128 };
            var password = new PasswordBox
            {
                Header = LocalizationManager.Text(openAi ? "api_projects.admin_key" : "api_projects.gemini_key"),
                MaxLength = 1024
            };
            var form = new StackPanel { Spacing = 12 };
            form.Children.Add(new TextBlock
            {
                Text = LocalizationManager.Text(openAi ? "api_projects.openai_help" : "api_projects.gemini_help"),
                TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap
            });
            if (openAi)
                form.Children.Add(project);
            form.Children.Add(password);
            var dialog = new ContentDialog
            {
                XamlRoot = root, Title = provider.Label(), Content = form,
                PrimaryButtonText = LocalizationManager.Text("api_projects.connect"),
                CloseButtonText = LocalizationManager.Text("common.cancel")
            };
            string credential;
            try
            {
                if (await WindowsDialogs.TryShowAsync(dialog) != ContentDialogResult.Primary || !request.Ready) return;
                credential = password.Password.Trim();
            }
            finally { password.Password = ""; }
            var result = await _actions.ConnectProjectAsync(request, provider, openAi ? project.Text.Trim() : "", credential);
            if (result == null || _refresh.Stopping) return;
            if (result.Account is { } account)
            {
                _providerSnapshots.Invalidate(account);
                RenderWorkspaceOverview();
                QueueInitialRefresh(provider, account);
            }
            await ShowOperationErrorAsync(result, provider.Label());
        }
        catch (Exception)
        {
            await ShowWindowsNoticeAsync(provider.Label(), LocalizationManager.Text("api_projects.connect_error"));
        }
#else
        await Task.CompletedTask;
#endif
    }
}
