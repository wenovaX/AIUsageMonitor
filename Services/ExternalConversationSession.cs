#if WINDOWS_PROJECTS || MAC_PERSONAL
using System.Text.Json;
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.Views;

namespace AIUsageMonitor.Services;

// One picker owns its scope handles. They are never persisted, passed to a CLI
// or interpreted as AI Deck account IDs. No external entry can reach archive/delete.
internal sealed partial class ExternalConversationSession(ExternalConversationTerminal terminal,
    Func<CancellationToken, Task<CodexRegistration[]?>>? registrations = null)
{
    internal ExternalConversationSession() : this(new ExternalConversationTerminal()) { }

    private sealed record Scope(Guid Id, string Folder, WorkspaceIndexLocation Index,
        string Executable, ExternalLogin? Login,
        IReadOnlyDictionary<ExternalConversationProfiles.Binding, Guid>? Bindings = null);

    private readonly Dictionary<WorkspaceIndexKind, Scope> _scopes = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal async Task<ExternalConversationRow[]> ListAsync(string folder, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var indexes = Locations(folder, token);
            var result = new List<ExternalConversationRow>();
            var next = new Dictionary<WorkspaceIndexKind, Scope>();
            bool unavailable = false;
            foreach (var index in indexes)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var candidates = WorkspaceIndexReader.ReadConversations(index.File, index.Kind, folder, token);
                    if (candidates.Length == 0) continue;
                    var executable = Resolve(index);
                    var state = await InspectAsync(index, executable, token).ConfigureAwait(false);
                    var scope = _scopes.GetValueOrDefault(index.Kind);
                    if (scope == null || scope.Folder != folder || scope.Index != index ||
                        scope.Executable != executable || scope.Login != state.Login)
                        scope = new(Guid.NewGuid(), folder, index, executable, state.Login);
                    var profiles = await ReadProfilesAsync(scope, token).ConfigureAwait(false);
                    var rows = ProjectRows(index, scope.Id, state, candidates, checkLease: true, token, profiles);
                    next.Add(index.Kind, scope with { Bindings = profiles?.Bindings });
                    result.AddRange(rows);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { unavailable = true; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                    or FormatException or ArgumentException or JsonException or InvalidOperationException
                    or System.ComponentModel.Win32Exception)
                {
                    // A missing CLI or expired login cannot hide another provider.
                    unavailable = true;
                }
            }
            token.ThrowIfCancellationRequested();
            // An agy scan may have taken several seconds. Do not publish titles
            // authorized by a login that changed while another provider ran.
            if (next.TryGetValue(WorkspaceIndexKind.Codex, out var codex) &&
                codex.Login != ExternalLogin.TryCodex(codex.Index.Home))
            {
                next.Remove(WorkspaceIndexKind.Codex);
                result.RemoveAll(row => row.Key.ScopeId == codex.Id);
                unavailable = true;
            }
            _scopes.Clear();
            foreach (var (kind, scope) in next) _scopes.Add(kind, scope);
            if (unavailable && result.Count == 0) throw new InvalidDataException();
            return result.ToArray();
        }
        finally { _gate.Release(); }
    }

    private WorkspaceIndexLocation[] Locations(string folder, CancellationToken token)
    {
        var indexes = terminal.Discover().Indexes(token, out var restricted);
        if (!WorkspaceDiscovery.LocalDirectory(folder) || !ProjectFolderPolicy.Outside(folder, restricted) ||
            DesktopTerminal.Project(folder) != folder) throw new InvalidDataException();
        return indexes.Where(AllowedIndex).ToArray();
    }

    internal static bool AllowedIndex(WorkspaceIndexLocation index)
    {
        if (index.Kind is not (WorkspaceIndexKind.Codex or WorkspaceIndexKind.AntigravityCli) ||
            !WorkspaceDiscovery.LocalDirectory(index.Home) || !WorkspaceDiscovery.LocalDirectory(index.DatabaseHome) ||
            !ProjectFolderPolicy.Outside(index.DatabaseHome, AppDataPaths.UserDataDirectory)) return false;
        // agy resolves its own keyring and data root. A custom discovery-only
        // index is not evidence that launching the local CLI would select it.
        return index.Kind == WorkspaceIndexKind.AntigravityCli
            ? WorkspaceDiscovery.Paths.Equals(Path.TrimEndingDirectorySeparator(index.DatabaseHome),
                Path.Combine(index.Home, ".gemini", "antigravity-cli"))
            : ProjectFolderPolicy.Outside(index.Home, AppDataPaths.UserDataDirectory);
    }

    private string Resolve(WorkspaceIndexLocation index)
    {
        var tool = index.Kind == WorkspaceIndexKind.Codex ? CliTool.Codex : CliTool.Antigravity;
        var executable = terminal.FindExecutable(tool);
        return executable != null && Path.IsPathFullyQualified(executable) && File.Exists(executable)
            ? executable : throw new InvalidDataException();
    }

    private async Task<ExternalState> InspectAsync(WorkspaceIndexLocation index, string executable,
        CancellationToken token)
    {
        using var image = terminal.LockImage(index.Kind, executable);
        if (index.Kind == WorkspaceIndexKind.Codex)
            return new(ExternalLogin.TryCodex(index.Home), null);
        return await ExternalConversationTerminal.ReadAgyAsync(index, executable, token).ConfigureAwait(false);
    }

    private async Task<ExternalConversationProfiles?> ReadProfilesAsync(Scope scope, CancellationToken token)
    {
        if (scope.Index.Kind != WorkspaceIndexKind.Codex) return null;
        var accounts = registrations == null ? null : await registrations(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return new(accounts, scope.Bindings, token);
    }

    internal static ExternalConversationRow[] ProjectRows(WorkspaceIndexLocation index, Guid scope,
        ExternalState state, IndexedConversation[] candidates, bool checkLease, CancellationToken token,
        ExternalConversationProfiles? profiles = null)
    {
        var result = new List<ExternalConversationRow>();
        var versions = profiles != null && state.Login != null && index.Kind == WorkspaceIndexKind.Codex
            ? WorkspaceIndexReader.ContextVersions(index.DatabaseHome, candidates.Where(c =>
                c.Paginated && !state.Login.Matches(c) && profiles.HasMatch(c)).Select(c => c.Id), token)
            : null;
        foreach (var row in candidates)
        {
            token.ThrowIfCancellationRequested();
            ExternalConversationSource source;
            bool busy = row.IsBusy;
            bool accountMismatch = false;
            if (index.Kind == WorkspaceIndexKind.Codex && row.Source is "cli" or "vscode")
            {
                // No owner in the index is not evidence of a different account.
                if (string.IsNullOrWhiteSpace(row.CreatorAccount) || string.IsNullOrWhiteSpace(row.CreatorUser) ||
                    !ValidRollout(index.Home, row, out bool writer)) continue;
                accountMismatch = state.Login?.Matches(row) != true;
                busy |= writer || WriterBusy(index.Home, row.Id);
                source = row.Source == "cli" ? ExternalConversationSource.CodexCli : ExternalConversationSource.CodexAppOrIde;
            }
            else if (index.Kind == WorkspaceIndexKind.AntigravityCli && row.Source == "antigravity-cli")
            {
                // An absent or active ID must never be offered as resumable.
                if (state.Visible == null || !state.Visible.TryGetValue(row.Id, out bool idle)) continue;
                busy |= !idle;
                source = ExternalConversationSource.AntigravityCli;
            }
            else continue;
            if (checkLease) busy |= ExternalConversationTerminal.IsBusy(row.Id);
            var view = new ExternalConversationRow(new(source, scope, row.Id), row.UpdatedAt,
                accountMismatch ? null : ExternalConversationRow.SafeLabel(row.Title), busy)
            {
                AccountMismatch = accountMismatch
            };
            result.Add(profiles != null && index.Kind == WorkspaceIndexKind.Codex
                ? profiles.Attach(row, view, versions?.GetValueOrDefault(row.Id) ?? default, checkLease) : view);
        }
        return result.ToArray();
    }

    // Check the local rollout without reading any turns. Reject links, copied
    // indexes pointing outside this profile, and filenames for a different ID.
    private static bool ValidRollout(string home, IndexedConversation row, out bool busy)
    {
        busy = false;
        if (row.Rollout is not { } path || !WorkspaceIndexReader.LocalPath(path)) return false;
        var root = Path.Combine(Path.TrimEndingDirectorySeparator(Path.GetFullPath(home)), "sessions") + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(path).StartsWith(root, OperatingSystem.IsWindows() ?
            StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return false;
        var file = new FileInfo(path);
        if (!RolloutNameMatches(file.Name, row.Id) ||
            file.DirectoryName == null || !WorkspaceDiscovery.LocalDirectory(file.DirectoryName) ||
            !file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.LinkTarget != null) return false;
        try
        {
            using var probe = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return true;
        }
        catch (IOException ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xffff) is 32 or 33)
        {
            busy = true;
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return false; }
    }

    // Codex also writes rollout-<timestamp>-<thread>_<segment>.jsonl.
    // Only the thread position can identify a conversation, never the segment.
    internal static bool RolloutNameMatches(string name, Guid id)
    {
        if (!name.StartsWith("rollout-", StringComparison.Ordinal) ||
            !name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) return false;
        var stem = name.AsSpan(8, name.Length - 14);
        int split = stem.IndexOf('_');
        if (split >= 0)
        {
            if (!Guid.TryParseExact(stem[(split + 1)..], "D", out var segment) || segment == Guid.Empty)
                return false;
            stem = stem[..split];
        }
        return stem.Length > 37 && stem[^37] == '-' &&
            Guid.TryParseExact(stem[^36..], "D", out var thread) && thread == id && id != Guid.Empty;
    }

    internal async Task<TerminalRun> ResumeAsync(string folder, ExternalConversationRow selected,
        Func<Task> current, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var scope = _scopes.Values.SingleOrDefault(s => s.Id == selected.Key.ScopeId);
            if (scope?.Login == null || scope.Folder != folder || !selected.CanResume || selected.Key.Id == Guid.Empty)
                throw new InvalidDataException();
            await current().ConfigureAwait(false);
            async Task RecheckAsync()
            {
                token.ThrowIfCancellationRequested();
                // Complete potentially slow probes before the last selection
                // check. Re-read the original index and login under the lease.
                var profiles = await ReadProfilesAsync(scope, token).ConfigureAwait(false);
                var state = scope.Index.Kind == WorkspaceIndexKind.AntigravityCli
                    ? await InspectAsync(scope.Index, scope.Executable, token).ConfigureAwait(false) : null;
                await current().ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (!Locations(folder, token).Contains(scope.Index) || Resolve(scope.Index) != scope.Executable)
                    throw new InvalidDataException();
                var candidates = WorkspaceIndexReader.ReadConversations(scope.Index.File, scope.Index.Kind, folder, token);
                var matches = candidates.Where(x => x.Id == selected.Key.Id).ToArray();
                state ??= await InspectAsync(scope.Index, scope.Executable, token).ConfigureAwait(false);
                if (state.Login != scope.Login) throw new InvalidDataException();
                var rows = ProjectRows(scope.Index, scope.Id, state, matches, checkLease: false, token, profiles);
                if (rows is not [var live] || !live.CanResume || live != selected) throw new InvalidDataException();
                token.ThrowIfCancellationRequested();
            }

            return await terminal.StartAsync(scope.Index, scope.Executable, folder,
                selected.Key.Id, RecheckAsync, token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}

internal sealed record ExternalState(ExternalLogin? Login, IReadOnlyDictionary<Guid, bool>? Visible);
#endif
