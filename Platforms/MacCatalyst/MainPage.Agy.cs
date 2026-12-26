using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;

namespace AIUsageMonitor;

public partial class MainPage
{
    internal async Task ConnectAgyAsync(string? id = null, bool browserConfirmed = false)
    {
        if (!_accountsLoaded || _isBrowserLoginPromptOpen || _isRemovingAccount || _isShuttingDown || _loginCts != null) return;
        var account = Accounts.FirstOrDefault(a => a.id == id);
        if (id != null && account == null) return;
        if (AntigravityCliStatus.FindExecutable() == null)
        {
            if (await DisplayAlertAsync(LocalizationManager.Text("settings.agy_missing"),
                LocalizationManager.Text("errors.agy_install"), LocalizationManager.Text("settings.agy_install_guide"),
                LocalizationManager.Text("common.cancel")))
                await Launcher.Default.OpenAsync(AntigravityCliStatus.InstallGuide);
            return;
        }
        if (!browserConfirmed)
        {
            _isBrowserLoginPromptOpen = true;
            try
            {
                var detail = account == null ? LocalizationManager.Text("login.agy_add")
                    : LocalizationManager.Format("login.agy_detail", IsAnonymousMode ? account.DisplayName : account.email);
                if (!await DisplayAlertAsync(LocalizationManager.Text("workspace.agy_link"), detail,
                    LocalizationManager.Text("login.open_browser"), LocalizationManager.Text("common.cancel"))) return;
            }
            finally { _isBrowserLoginPromptOpen = false; }
        }

        if (_isRemovingAccount || _isShuttingDown || _loginCts != null) return;
        using var login = new CancellationTokenSource();
        _loginCts = login;
        IsLoginWaiting = true;
        bool connected = false;
        try
        {
            await _refreshCoordinator.RunExclusiveAsync(new(AiProvider.Antigravity, id), async () =>
            {
                if (account == null)
                {
                    var identity = await AntigravityProfiles.Current.EnrollAsync(
                        email => Accounts.FirstOrDefault(a => string.Equals(a.email, email, StringComparison.OrdinalIgnoreCase))?.id,
                        login.Token);
                    id = identity.Id;
                    account = Accounts.FirstOrDefault(a => a.id == id);
                    if (account == null)
                    {
                        account = new CloudAccount
                        {
                            id = identity.Id, email = identity.Email, name = identity.Email.Split('@')[0],
                            provider = "google", IsAnonymous = IsAnonymousMode
                        };
                        // A failed first quota request must not lose a verified sign-in.
                        try { await _accountManager.AddCliAccountAsync(account); }
                        catch
                        {
                            if (!Accounts.Contains(account)) AntigravityProfiles.Current.Remove(identity.Id);
                            throw;
                        }
                        UpdateDisplayIndices();
                    }
                }
                else
                {
                    if (!Accounts.Contains(account)) return;
                    await AntigravityProfiles.Current.ConnectAsync(account.id, account.email, login.Token);
                }
                connected = true;
                IsLoginWaiting = false;
                RenderWorkspaceOverview();
                var usage = await AntigravityProfiles.Current.ReadAsync(account.id, account.email, login.Token);
                account.UpdateQuotas(usage.Where(AntigravityCliStatus.IsWindowQuota));
                account.last_updated = DateTime.Now;
                _providerSnapshots.Invalidate(account);
                account.HasError = false;
                account.LastErrorMessage = "";
                await _accountManager.SaveAccountsAsync();
                AntigravityProfiles.Current.RecordStage(account.id, "usage-verified");
            });
            NotifyStatsChanged();
            RenderWorkspaceOverview();
            if (connected) ShowLoginNotice(AiProvider.Antigravity);
        }
        catch (OperationCanceledException) when (login.IsCancellationRequested || _isShuttingDown)
        {
            if (id != null) AntigravityProfiles.Current.RecordStage(id, connected ? "refresh-canceled" : "login-canceled");
        }
        catch (Exception ex)
        {
            IsLoginWaiting = false;
            string message = connected ? "errors.agy_usage_pending" : ex switch
            {
                InvalidDataException => "errors.agy_mismatch",
                UnauthorizedAccessException => "errors.agy_not_saved",
                OperationCanceledException => "errors.agy_timeout",
                IOException => "errors.agy_storage",
                _ => "errors.agy_failed"
            };
            if (id != null) AntigravityProfiles.Current.RecordStage(id, message);
            Log.Error($"agy connection: {message} ({ex.GetType().Name})");
            if (!_isShuttingDown)
                await DisplayAlertAsync(LocalizationManager.Text("workspace.agy_link"),
                    LocalizationManager.Text(message),
                    LocalizationManager.Text("common.ok"));
        }
        finally
        {
            _loginCts = null;
            IsLoginWaiting = false;
        }
    }

    internal async Task ConnectGoogleMetadataAsync(string id)
    {
        var account = Accounts.FirstOrDefault(a => a.id == id);
        if (account == null || _isRemovingAccount || !await ConfirmBrowserLoginAsync("Google") ||
            _isRemovingAccount || _isShuttingDown || _loginCts != null || !Accounts.Contains(account)) return;

        using var login = new CancellationTokenSource();
        _loginCts = login;
        IsLoginWaiting = true;
        try
        {
            var tokens = await _googleRadar.AuthorizeAsync(login.Token);
            var info = await _googleRadar.GetUserInfoAsync(tokens.access_token);
            login.Token.ThrowIfCancellationRequested();
            if (!string.Equals(info.email, account.email, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();

            await _refreshCoordinator.RunExclusiveAsync(new(AiProvider.Antigravity, id), async () =>
            {
                login.Token.ThrowIfCancellationRequested();
                if (!Accounts.Contains(account)) return;
                account.access_token = tokens.access_token;
                if (!string.IsNullOrWhiteSpace(tokens.refresh_token)) account.refresh_token = tokens.refresh_token;
                if (!string.IsNullOrWhiteSpace(info.name)) account.name = info.name;
                account.avatar_url = info.picture ?? "";
                await _accountManager.SaveAccountsAsync();
                await _googleRadar.UpdateMetadataAsync(account, login.Token);
                _providerSnapshots.Invalidate(account);
                await _accountManager.SaveAccountsAsync();
            });
            RenderWorkspaceOverview();
            IsLoginWaiting = false;
            if (Accounts.Contains(account)) ShowLoginNotice(AiProvider.Antigravity);
        }
        catch (OperationCanceledException) when (login.IsCancellationRequested || _isShuttingDown) { }
        catch (Exception ex)
        {
            IsLoginWaiting = false;
            if (!_isShuttingDown)
                await DisplayAlertAsync(LocalizationManager.Text("workspace.agy_metadata"),
                    LocalizationManager.Text(ex is InvalidDataException ? "errors.agy_mismatch" : "errors.agy_metadata"),
                    LocalizationManager.Text("common.ok"));
        }
        finally
        {
            _loginCts = null;
            IsLoginWaiting = false;
        }
    }
}
