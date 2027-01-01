#if WINDOWS_PROJECTS
using AIUsageMonitor.PlatformImplementations;
using AIUsageMonitor.Services;

namespace AIUsageMonitor;

public partial class MainPage
{
    private async Task<TerminalLaunchOptions?> ChooseTerminalOptionsAsync(TerminalProfile profile,
        TerminalTarget target, ProjectLaunch launch, Func<bool> current)
    {
        using var request = _refresh.Operations.TryBegin();
        if (request == null) return null;
        TerminalLaunchOptions? options = null;
        var provider = target.Provider;
        bool SameSelection() => current() && CaptureTerminalProfile(provider, profile.Id) == profile;
        bool canResume = launch.Id.HasValue || launch.Folders.Length != 0;
        var result = await request.RunAsync(async () =>
        {
            if (!SameSelection()) return new();
            request.Check(provider, target.Account);
            void CheckHome()
            {
                if (profile.Resolve() != target || TerminalSessions.IsHomeBusy(target.Home))
                    throw new CodexCliException("errors.terminal_changed");
            }

            // Quick launches have a unique, previously unused folder. Do not create
            // one just to populate a dialog the user may cancel.
            string WorkingFolder()
            {
                CheckHome();
                if (!canResume) throw new InvalidOperationException();
                var folder = launch.Folders.FirstOrDefault() ??
                    AgentWorkspace.Prepare(AgentWorkspace.Root, target.Owner, launch.Id);
                return DesktopTerminal.Project(folder, launch.Folders.Length == 0);
            }

            // Both fields share one profile. Avoid racing the two CLI processes on
            // its settings, login state and history database.
            using var gate = new SemaphoreSlim(1);
            async Task<T> Scan<T>(Func<Task<T>> read, CancellationToken ct)
            {
                await gate.WaitAsync(ct);
                try { return await Task.Run(read, ct); }
                finally { gate.Release(); }
            }

            string? verifiedAgy = null;
            var apiModels = (target.Account as ApiProjectAccount)?.Snapshot?.OpenAiModels;
            Task<TerminalModel[]> Models(CancellationToken ct) => Scan(async () =>
            {
                CheckHome();
                if (target.CodexProfile is Guid codex)
                    return await _codexCli.ListTerminalModelsAsync(codex, target.Email, ct);
                if (provider == AiProvider.OpenAiApi)
                {
                    var catalog = await _codexCli.ListApiModelsAsync(target.Home, ct);
                    // The HTTP catalog also includes image, audio and embedding models.
                    return apiModels == null ? catalog :
                        catalog.IntersectBy(apiModels, model => model.Id, StringComparer.Ordinal).ToArray();
                }

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                string? output;
                if (provider == AiProvider.GeminiApi)
                {
                    var start = GeminiTerminal.Probe(target.Home, AgyCommand.Models);
                    using var image = WindowsCliPlatform.LockTrustedAgy(start.FileName);
                    output = await AntigravityCliStatus.RunProcessAsync(start, timeout.Token);
                }
                else
                {
                    verifiedAgy = await AntigravityProfiles.Current.VerifyTerminalAsync(profile.Id,
                        target.Home, target.Email, timeout.Token);
                    output = await AntigravityCliStatus.RunAsync(verifiedAgy, target.Home, timeout.Token,
                        AgyCommand.Models, checkAuth: true);
                }
                return TerminalModel.FromAgy(output);
            }, ct);

            Task<TerminalConversation[]> History(CancellationToken ct) => Scan(async () =>
            {
                var folder = WorkingFolder();
                if (target.CodexProfile is Guid codex)
                    return await _codexCli.ListTerminalConversationsAsync(codex, target.Email, folder, ct);
                if (provider == AiProvider.OpenAiApi)
                    return await _codexCli.ListApiConversationsAsync(target.Home, folder, ct);
                if (provider == AiProvider.Antigravity && verifiedAgy == null)
                    throw new CodexCliException("errors.terminal_changed");
                return await AgyConversations.ListAsync(target.Home, verifiedAgy, folder, ct);
            }, ct);

            Task Archive(TerminalConversation selected, CancellationToken ct) =>
                request.ExclusiveAsync(new(provider, profile.Id), target.Account, () =>
                {
                    if (!SameSelection()) throw new CodexCliException("errors.terminal_changed");
                    return Task.Run(async () =>
                    {
                        var folder = WorkingFolder();
                        if (provider == AiProvider.OpenAiApi)
                        {
                            await _codexCli.ArchiveApiConversationAsync(target.Home, folder, selected, ct);
                            return;
                        }
                        if (target.CodexProfile is Guid codex)
                        {
                            await _codexCli.ArchiveTerminalConversationAsync(codex, target.Email, folder, selected, ct);
                            return;
                        }
                        var executable = provider == AiProvider.GeminiApi ? null :
                            await AntigravityProfiles.Current.VerifyTerminalAsync(profile.Id, target.Home, target.Email, ct);
                        async Task CheckBeforeDelete()
                        {
                            if (WorkingFolder() != folder) throw new InvalidDataException();
                            await MainThread.InvokeOnMainThreadAsync(() =>
                            {
                                request.Check(provider, target.Account);
                                if (!SameSelection()) throw new InvalidDataException();
                            });
                        }
                        await AgyConversations.DeleteAsync(target.Home, executable, folder, selected, CheckBeforeDelete, ct);
                    }, ct);
                });

            var card = ReadProviderAccounts().FirstOrDefault(a => a.Provider == provider && a.Id == profile.Id);
            if (card == null) return new();
            var display = IsAnonymousMode ? card.DisplayName : _workspaceHomeViewModel.DisplayName(card);
            string subtitle = target.Account is ApiProjectAccount ? display : $"{provider.Label()} · {display}";
            options = await PickLaunchOptionsAsync(provider, subtitle, canResume, Models, History, Archive, request.Token);
            request.Check(provider, target.Account);
            return new(target.Account);
        }, "errors.terminal_launch");
        if (result?.ErrorKey is { } error && current()) await ShowProjectErrorAsync(error);
        return result?.Account != null && SameSelection() ? options : null;
    }
}
#endif
