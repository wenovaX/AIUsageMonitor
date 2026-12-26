using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
#if WINDOWS
using Microsoft.UI.Xaml.Controls;
#endif

namespace AIUsageMonitor;

public partial class MainPage
{
#if WINDOWS
    private bool _isConnectingApiProject;
    private bool _apiProjectsLoaded;
#endif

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
        if (_isConnectingApiProject || _isShuttingDown || !_accountsLoaded ||
            _platformWindow?.Content?.XamlRoot is not { } root)
            return;
        _isConnectingApiProject = true;
        try
        {
            if (!_apiProjectsLoaded)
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
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;

            string projectId = openAi ? project.Text.Trim() : "";
            if (openAi && !System.Text.RegularExpressions.Regex.IsMatch(projectId, @"^proj_[A-Za-z0-9_-]+$"))
                throw new FormatException();

            string credential = password.Password.Trim();
            password.Password = "";
            if (string.IsNullOrWhiteSpace(credential) || credential.Any(char.IsWhiteSpace))
                throw new FormatException();

            string? fingerprint = openAi ? null : ApiProjectUsageService.FingerprintGeminiKey(credential);
            string protectedCredential = await ApiProjectUsageService.ProtectCredentialAsync(credential);
            var existing = _apiProjects.Accounts.FirstOrDefault(account =>
                account.Provider == provider && account.ProjectId == projectId && account.GeminiKeyFingerprint == fingerprint);
            var account = existing ?? new ApiProjectAccount
            {
                Provider = provider, ProjectId = projectId, GeminiKeyFingerprint = fingerprint
            };
            await _refreshCoordinator.RunExclusiveAsync(new(provider, account.id), async () =>
            {
                string previous = account.ProtectedCredential;
                account.ProtectedCredential = protectedCredential;
                if (existing is null)
                    _apiProjects.Accounts.Add(account);
                try { await _apiProjects.SaveAsync(); }
                catch
                {
                    account.ProtectedCredential = previous;
                    if (existing is null)
                        _apiProjects.Accounts.Remove(account);
                    throw;
                }
            });
            RenderWorkspaceOverview();
            QueueInitialRefresh(provider, account);
        }
        catch (OperationCanceledException) when (_isShuttingDown)
        {
        }
        catch (Exception)
        {
            if (!_isShuttingDown)
                await DisplayAlertAsync(provider.Label(), LocalizationManager.Text("api_projects.connect_error"),
                    LocalizationManager.Text("common.ok"));
        }
        finally
        {
            _isConnectingApiProject = false;
        }
#else
        await Task.CompletedTask;
#endif
    }

    private Task RemoveApiProjectAsync(AiProvider provider, string id) => RemoveAccountWithConfirmationAsync(
        id, _apiProjects.Accounts.Where(account => account.Provider == provider),
        account => account.id, account =>
        {
            int index = _apiProjects.Accounts.IndexOf(account);
            var snapshot = ProviderAccountCatalog.Project(account, index, IsAnonymousMode);
            if (IsAnonymousMode) return snapshot.DisplayName;
            return _workspaceHomeViewModel.ReadAlias(snapshot) ??
                (account.GeminiKeyFingerprint is null ? snapshot.DisplayName : $"{snapshot.DisplayName} #{index + 1}");
        }, _ => string.Empty, provider, async _ =>
        {
            if (_apiProjects.Accounts.FirstOrDefault(account => account.id == id && account.Provider == provider) is not { } account)
                return;
            int index = _apiProjects.Accounts.IndexOf(account);
            _apiProjects.Accounts.RemoveAt(index);
            try { await _apiProjects.SaveAsync(); }
            catch
            {
                _apiProjects.Accounts.Insert(index, account);
                await DisplayAlertAsync(provider.Label(), LocalizationManager.Text("api_projects.save_error"),
                    LocalizationManager.Text("common.ok"));
                return;
            }
            try { _workspaceHomeViewModel.RemoveAlias(provider, id); }
            catch (Exception ex) { Log.Error($"API alias cleanup failed ({ex.GetType().Name})"); }
        });

    private async Task SaveApiProjectsAsync()
    {
        try { await _apiProjects.SaveAsync(); }
        catch (Exception ex)
        {
            Log.Error("Unable to save API projects", ex);
            foreach (var account in _apiProjects.Accounts.Where(account => !account.HasError))
            {
                account.HasError = true;
                account.LastErrorMessage = LocalizationManager.Text("api_projects.save_error");
                _providerSnapshots.Invalidate(account);
            }
            UpdateWorkspaceOverview();
        }
    }
}
