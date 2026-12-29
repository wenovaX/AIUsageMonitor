using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
#if WINDOWS
using Microsoft.UI.Xaml.Controls;
#endif

namespace AIUsageMonitor;

public partial class MainPage
{
    private async Task ShowApiProjectNoticeAsync(ProviderAccount snapshot)
    {
        string notice = snapshot.Notice ?? "";
#if WINDOWS
        if (_platformWindow?.Content?.XamlRoot is { } root)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = snapshot.Provider.Label(),
                CloseButtonText = LocalizationManager.Text("common.ok"),
                Content = new Microsoft.UI.Xaml.Controls.ScrollViewer
                {
                    MaxHeight = 320,
                    Content = new TextBlock { Text = notice, TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap }
                }
            };
            await dialog.ShowAsync();
            return;
        }
#endif
        await DisplayAlertAsync(snapshot.Provider.Label(), notice, LocalizationManager.Text("common.ok"));
    }

    private async Task ConnectApiProjectAsync(AiProvider provider)
    {
#if WINDOWS
        using var request = _refresh.Operations.TryBegin();
        if (request == null ||
            _platformWindow?.Content?.XamlRoot is not { } root)
            return;
        try
        {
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
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || !request.Ready) return;
            string credential = password.Password.Trim();
            password.Password = "";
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
            if (!_refresh.Stopping)
                await DisplayAlertAsync(provider.Label(), LocalizationManager.Text("api_projects.connect_error"),
                    LocalizationManager.Text("common.ok"));
        }
#else
        await Task.CompletedTask;
#endif
    }
}
