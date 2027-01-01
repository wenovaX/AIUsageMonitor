using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
#if WINDOWS
using Microsoft.UI.Xaml.Controls;
using WinXaml = Microsoft.UI.Xaml;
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
            {
                await ShowWindowsNoticeAsync(provider.Label(), LocalizationManager.Text("account.recovery"));
                return;
            }
            bool openAi = provider == AiProvider.OpenAiApi, openAiKey = false;
            var project = new TextBox { Header = LocalizationManager.Text("api_projects.project_id"), MaxLength = 128 };
            var password = new PasswordBox
            {
                Header = LocalizationManager.Text(openAi ? "api_projects.admin_key" : "api_projects.gemini_key"),
                MaxLength = 1024
            };
            var form = new StackPanel { Spacing = 12 };
            var help = new TextBlock
            {
                Text = LocalizationManager.Text(openAi ? "api_projects.openai_help" : "api_projects.gemini_help"),
                TextWrapping = WinXaml.TextWrapping.Wrap
            };
#if WINDOWS_PROJECTS
            if (openAi)
            {
                form.Width = Math.Clamp(root.Size.Width - 112, 240, 390);
                var kind = new ComboBox
                {
                    Header = LocalizationManager.Text("api_projects.key_type"),
                    HorizontalAlignment = WinXaml.HorizontalAlignment.Stretch,
                    Items = { LocalizationManager.Text("api_projects.openai_cli"), LocalizationManager.Text("api_projects.openai_admin") },
                    SelectedIndex = 0
                };
                // Keep the key field and action buttons in place when switching from
                // the CLI explanation to the admin-only project ID field.
                var option = new Microsoft.UI.Xaml.Controls.Grid { MinHeight = 72, Children = { help, project } };
                help.Text = LocalizationManager.Text("api_projects.openai_key_help");
                help.VerticalAlignment = WinXaml.VerticalAlignment.Center;
                void SelectKind()
                {
                    password.Password = "";
                    project.Text = "";
                    openAiKey = kind.SelectedIndex == 0;
                    password.Header = LocalizationManager.Text(openAiKey ? "api_projects.openai_key" : "api_projects.admin_key");
                    help.Visibility = openAiKey ? WinXaml.Visibility.Visible : WinXaml.Visibility.Collapsed;
                    project.Visibility = openAiKey ? WinXaml.Visibility.Collapsed : WinXaml.Visibility.Visible;
                }
                kind.SelectionChanged += (_, _) => SelectKind();
                SelectKind();
                form.Children.Add(kind);
                form.Children.Add(password);
                form.Children.Add(option);
            }
            else
#endif
            {
                form.Children.Add(help);
                if (openAi) form.Children.Add(project);
                form.Children.Add(password);
            }
            var dialog = new ContentDialog
            {
                XamlRoot = root, Title = provider.Label(), Content = form,
                PrimaryButtonText = LocalizationManager.Text("api_projects.connect"),
                CloseButtonText = LocalizationManager.Text("common.cancel")
            };
            Task<AccountResult?> connection;
            try
            {
                if (await WindowsDialogs.TryShowAsync(dialog) != ContentDialogResult.Primary || !request.Ready) return;
                connection = _actions.ConnectProjectAsync(request, provider,
                    openAi && !openAiKey ? project.Text.Trim() : "", password.Password.Trim(), openAiKey);
            }
            finally
            {
                password.Password = "";
                project.Text = "";
            }
            var result = await connection;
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
