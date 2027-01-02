#if WINDOWS_PROJECTS || MAC_PERSONAL
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;
#if WINDOWS_PROJECTS
using WinControls = Microsoft.UI.Xaml.Controls;
#endif

namespace AIUsageMonitor;

public partial class MainPage
{
    internal ExternalConversationSession CreateExternalSession() =>
        new(new ExternalConversationTerminal(), token =>
            MainThread.InvokeOnMainThreadAsync<CodexRegistration[]?>(() =>
            {
                token.ThrowIfCancellationRequested();
                if (IsAnonymousMode || _refresh.Stopping || !IsLoaded) throw new InvalidDataException();
                if (_codexAccountManager.LoadFailed || _codexAccountManager.IsReadOnly) return null;
                var snapshot = new List<CodexRegistration>(CodexAccounts.Count);
                foreach (var row in CodexAccounts)
                {
                    if (row.HasCredentialConflict || row.CliProfileId is not Guid profile ||
                        ProjectOwner.ForAccount(AiProvider.Codex, row.id) is not { } owner) return null;
                    snapshot.Add(new(owner.AccountId, profile, row.name, row.email));
                }
                return snapshot.ToArray();
            }));

    internal async Task<bool> ResumeExternalAsync(ProjectsTabView source, Project project,
        ExternalConversationSession session, ExternalConversationRow selected, CancellationToken dismissed)
    {
        int visit = ProjectVisit;
        bool Current() => IsProjectVisit(source, visit) && !IsAnonymousMode &&
            source.IsExternalSelection(session, selected);
        if (DocumentationPreview.Enabled || project.RootPath is not { } folder || !Current()) return false;
        using var request = _refresh.Operations.TryBegin();
        if (request == null) return false;
        TerminalRun? run = null;
        TerminalTarget? managed = null;
        var result = await request.RunAsync(async () =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(request.Token, dismissed);
            var token = linked.Token;
            async Task CheckAsync()
            {
                token.ThrowIfCancellationRequested();
                var catalog = await new ProjectStore().ReadAsync().ConfigureAwait(false);
                if (!catalog.Projects.Any(item => item.Id == project.Id && item.RootPath == folder))
                    throw new InvalidDataException();
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    if (!Current()) throw new InvalidDataException();
                });
            }
            try
            {
                if (selected.CanTransfer)
                {
                    var target = session.ContextTarget(project.Id, selected);
                    var account = CodexAccounts.SingleOrDefault(a => a.CliProfileId == target.Profile);
                    if (account == null || CaptureTerminalProfile(AiProvider.Codex, account.id) is not { } expected ||
                        expected.Owner.AccountId != target.LocalAccount || expected.CodexProfile != target.Profile ||
                        !ReferenceEquals(expected.Account, account)) throw new InvalidDataException();
                    var prompt = CodexContextPresenter.Describe(selected.RegisteredNickname, IsAnonymousMode,
                        ExternalConversationRow.SafeLabel, LocalizationManager.Text);
                    if (prompt == null || !await ConfirmContextAsync(prompt.Value, token)) return new();
                    token.ThrowIfCancellationRequested();
                    if (!Current()) throw new InvalidDataException();

                    async Task TransferAsync()
                    {
                        var destination = expected.Resolve() ?? throw new InvalidDataException();
                        async Task StillSelectedAsync()
                        {
                            await CheckAsync().ConfigureAwait(false);
                            if (expected.Resolve() != destination) throw new InvalidDataException();
                            await MainThread.InvokeOnMainThreadAsync(() =>
                            {
                                request.Check(AiProvider.Codex, account);
                                if (!Current() || CaptureTerminalProfile(AiProvider.Codex, expected.Id) != expected)
                                    throw new InvalidDataException();
                            });
                        }

                        // One confirmation for this exact row and account generation.
                        var transfer = new CodexContextTransfer(target);
                        await transfer.RunAsync((intent, ct) => Task.FromResult(intent == target && !ct.IsCancellationRequested),
                            async (intent, ct) =>
                            {
                                var sourceLease = await session.ReserveContextAsync(folder, intent, StillSelectedAsync, ct);
                                return new CodexContextChannel(intent, sourceLease, _codexCli, folder, expected.Email,
                                    destination.Home, terminal => { managed = destination; run = terminal; });
                            }, token);
                    }
                    await WithFeedbackAsync(request.ExclusiveAsync(new(AiProvider.Codex, expected.Id), account,
                        () => Task.Run(() => _codexCli.WithContextProfileAsync(target.Profile, TransferAsync, token),
                            token)), "progress.terminal");
                    return new(account);
                }
                run = await WithFeedbackAsync(Task.Run(() => session.ResumeAsync(folder, selected, CheckAsync, token),
                    token), "progress.terminal");
                return new();
            }
            catch (OperationCanceledException) when (dismissed.IsCancellationRequested) { return new(); }
            catch (InvalidDataException) { return new(ErrorKey: "external_chats.changed"); }
            catch (CodexCliException ex) { return new(ErrorKey: ex.MessageKey); }
        }, "external_chats.open_error");
        if (run != null)
        {
            // Only a new chat in a managed home belongs to a registered account.
            _ = managed == null ? ObserveExternalAsync(run) : WatchTerminalAsync(managed, run);
            return true;
        }
        if (Current() && result?.ErrorKey is { } error) await ShowProjectErrorAsync(error);
        return false;
    }

    private async Task<bool> ConfirmContextAsync(CodexContextPrompt prompt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
#if WINDOWS_PROJECTS
        if (_platformWindow?.Content?.XamlRoot is not { } root) return false;
        var dialog = new WinControls.ContentDialog
        {
            XamlRoot = root, Title = prompt.Title, Content = prompt.Body,
            PrimaryButtonText = prompt.Accept, CloseButtonText = prompt.Cancel,
            DefaultButton = WinControls.ContentDialogButton.Close
        };
        using var stop = token.Register(() => MainThread.BeginInvokeOnMainThread(dialog.Hide));
        return await dialog.ShowAsync() == WinControls.ContentDialogResult.Primary && !token.IsCancellationRequested;
#else
        return await DisplayAlertAsync(prompt.Title, prompt.Body, prompt.Accept, prompt.Cancel) &&
            !token.IsCancellationRequested;
#endif
    }

    private async Task ObserveExternalAsync(TerminalRun run)
    {
        try
        {
            if (await run.Failed && !_refresh.Stopping && IsLoaded)
                await ShowProjectErrorAsync("external_chats.open_error");
        }
        catch (Exception ex) { Log.Error($"External terminal watcher failed ({ex.GetType().Name})"); }
    }
}
#endif
