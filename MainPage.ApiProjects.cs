using System.Globalization;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
#if WINDOWS
using Microsoft.UI.Xaml.Controls;
#endif

namespace AIUsageMonitor;

public partial class MainPage
{
    private bool _isConnectingApiProject;
    private bool _apiProjectsLoaded;

    private IEnumerable<ProviderAccount> ReadApiProjects()
    {
        var culture = CultureInfo.GetCultureInfo(LocalizationManager.ActiveLanguage);
        foreach (var (account, index) in _apiProjects.Accounts.Select((account, index) => (account, index)))
        {
            var snapshot = account.Snapshot;
            bool openAi = account.Provider == AiProvider.OpenAiApi;
            string requests = snapshot?.Requests?.ToString("N0", culture) ?? "—";
            string cost = snapshot?.Cost is { } total ? $"{total.ToString("N2", culture)} {snapshot.Currency}" : "—";
            string updated = account.last_updated?.ToString("g", culture) ?? "—";
            bool geminiKey = account.GeminiKeyFingerprint is not null;
            var metrics = geminiKey
                ? new ApiCardMetrics(LocalizationManager.Text("api_projects.listed_models"),
                    snapshot?.GeminiModels?.Length.ToString("N0", culture) ?? "—",
                    LocalizationManager.Text("api_projects.updated"), updated)
                : openAi
                ? new ApiCardMetrics(LocalizationManager.Text("api_projects.month_cost"), cost,
                    LocalizationManager.Text("api_projects.month_requests"), requests)
                : new ApiCardMetrics(LocalizationManager.Text("api_projects.day_requests"), requests,
                    LocalizationManager.Text("api_projects.updated"), updated);
            yield return new ProviderAccount(account.Provider, account.id,
                IsAnonymousMode ? LocalizationManager.Format("api_projects.anonymous", index + 1) : ApiProjectName(account),
                account.HasError, account.last_updated, [], Email: IsAnonymousMode || geminiKey ? null : account.ProjectId,
                IsRefreshing: account.IsRefreshing, IsRefreshQueued: account.IsRefreshQueued,
                Notice: ApiProjectNotice(account, updated), ApiMetrics: metrics);
        }
    }

    private static string ApiProjectName(ApiProjectAccount account) =>
        account.GeminiKeyFingerprint is null ? account.ProjectId : account.Provider.Label();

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

    private static string ApiProjectNotice(ApiProjectAccount account, string updated)
    {
        var lines = new List<string>();
        if (account.HasError)
            lines.Add(account.LastErrorMessage);
        lines.Add(LocalizationManager.Format("api_projects.updated_at", updated));
        if (account.Snapshot is { Partial: true })
            lines.Add(LocalizationManager.Text("api_projects.partial"));
        if (account.GeminiKeyFingerprint is not null)
        {
            lines.Add(LocalizationManager.Text("api_projects.gemini_metadata_only"));
            if (account.Snapshot?.GeminiModels is { Length: > 0 } names)
            {
                lines.Add("");
                lines.AddRange(names);
            }
        }
        if (account.Snapshot?.Models is { Count: > 0 } models)
        {
            lines.Add("");
            lines.Add(LocalizationManager.Text("api_projects.by_model"));
            var culture = CultureInfo.GetCultureInfo(LocalizationManager.ActiveLanguage);
            lines.AddRange(models.OrderByDescending(model => model.Value)
                .Select(model => $"{model.Key}  {model.Value.ToString("N0", culture)}"));
        }
        return string.Join(Environment.NewLine, lines);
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
            await RefreshStoredAccountAsync(provider, account, RefreshPriority.Manual);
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
        account => account.id, ApiProjectName, _ => string.Empty, provider, async _ =>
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
            }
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
            }
            UpdateWorkspaceOverview();
        }
    }
}
