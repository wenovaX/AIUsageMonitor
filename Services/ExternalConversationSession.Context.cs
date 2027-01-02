#if WINDOWS_PROJECTS || MAC_PERSONAL
using AIUsageMonitor.Views;

namespace AIUsageMonitor.Services;

internal sealed partial class ExternalConversationSession
{
    internal static bool WriterBusy(string home, Guid thread)
    {
        string root = Path.Combine(home, "thread-writer-locks");
        string path = Path.Combine(root, $"{thread:D}.lock");
        try
        {
            if (new DirectoryInfo(root).LinkTarget != null || new FileInfo(path).LinkTarget != null) return true;
#if WINDOWS_PROJECTS
            using var check = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return false;
#else
            return TerminalSessions.IsMarkerBusy(path);
#endif
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    private (Scope Scope, ExternalConversationProfiles.Binding Binding) ResolveContext(ExternalConversationRow row)
    {
        if (!row.CanTransfer || !_scopes.TryGetValue(WorkspaceIndexKind.Codex, out var scope) ||
            scope.Login == null || scope.Id != row.Key.ScopeId || scope.Bindings == null)
            throw new InvalidDataException();
        var binding = scope.Bindings.SingleOrDefault(p => p.Value == row.BindingId).Key;
        if (binding.Kind != CodexProfileMatchKind.Unique || binding.Profile == null ||
            binding.Thread != row.Key.Id || binding.Nickname != row.RegisteredNickname || row.Title != null ||
            binding.Source != row.Key.Source || binding.Updated != row.UpdatedAt ||
            binding.Author == scope.Login || binding.Modified <= 0 || binding.Version.Bytes <= 0)
            throw new InvalidDataException();
        return (scope, binding);
    }

    internal CodexContextTarget ContextTarget(Guid project, ExternalConversationRow row)
    {
        if (!_gate.Wait(0)) throw new InvalidDataException();
        try
        {
            var (_, binding) = ResolveContext(row);
            var target = new CodexContextTarget(row, project, binding.LocalAccount, binding.Profile!.Value);
            return target.IsCandidate ? target : throw new InvalidDataException();
        }
        finally { _gate.Release(); }
    }

    internal async Task<ContextLease> ReserveContextAsync(string folder, CodexContextTarget target,
        Func<Task> current, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        IDisposable? marker = null;
        IDisposable? file = null;
        try
        {
            var (scope, binding) = ResolveContext(target.Row);
            if (!target.IsCandidate || scope.Folder != folder || binding.LocalAccount != target.LocalAccount ||
                binding.Profile != target.Profile) throw new InvalidDataException();

            string home = LocalAppData.CheckedProfileDirectory(target.Profile);
            async Task CheckAsync(CancellationToken ct, bool launching)
            {
                ct.ThrowIfCancellationRequested();
                var profiles = await ReadProfilesAsync(scope, ct).ConfigureAwait(false);
                await current().ConfigureAwait(false);
                if (!Locations(folder, ct).Contains(scope.Index) || Resolve(scope.Index) != scope.Executable)
                    throw new InvalidDataException();
                var candidates = WorkspaceIndexReader.ReadConversations(scope.Index.File, WorkspaceIndexKind.Codex, folder, ct);
                var state = await InspectAsync(scope.Index, scope.Executable, ct).ConfigureAwait(false);
                if (state.Login != scope.Login || state.Login == null) throw new InvalidDataException();
                var rows = ProjectRows(scope.Index, scope.Id, state,
                    candidates.Where(c => c.Id == binding.Thread).ToArray(), checkLease: false, ct, profiles);
                if (rows is not [var live] || live != target.Row || !live.CanTransfer) throw new InvalidDataException();
                // The native launch handshake holds its own terminal marker.
                if (!launching && TerminalSessions.IsBusy(target.Profile)) throw new TerminalBusyException();
                if (ExternalLogin.TryCodexProfile(target.Profile, profiles!.Email(target.Profile)) != binding.Author)
                    throw new InvalidDataException();
                CheckContextStore(home, folder);
                ct.ThrowIfCancellationRequested();
            }

            marker = ExternalConversationTerminal.Reserve(binding.Thread);
            await CheckAsync(token, false).ConfigureAwait(false);
            file = File.OpenHandle(binding.Rollout, FileMode.Open, FileAccess.Read, FileShare.Read);
            return new ContextLease(_gate, marker, file, scope.Executable, binding.Version, CheckAsync,
                ct => WorkspaceIndexReader.ReadContext(scope.Index.DatabaseHome, binding.Thread, binding.Version, ct));
        }
        catch
        {
            file?.Dispose();
            marker?.Dispose();
            _gate.Release();
            throw;
        }
    }

    // The terminal starts in the project, so "." would mean the wrong store.
    // Decline custom DB routing without putting a private home path on argv.
    internal static void CheckContextStore(string home, string folder)
    {
        static void CheckConfig(string directory)
        {
            var dir = new DirectoryInfo(directory);
            if (dir.LinkTarget != null || dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException();
            var file = new FileInfo(Path.Combine(directory, "config.toml"));
            if (file.LinkTarget != null) throw new InvalidDataException();
            if (!file.Exists) return;
            if (file.Length > 1024 * 1024 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException();
            var text = File.ReadAllText(file.FullName);
            // Treat escaped TOML keys conservatively as well.
            foreach (var line in text.AsSpan().EnumerateLines())
            {
                int separator = line.IndexOf('=');
                if (separator < 0 || line.TrimStart().StartsWith("#")) continue;
                var key = line[..separator];
                if (key.Contains("sqlite_home", StringComparison.OrdinalIgnoreCase) ||
                    key.Contains(@"\u00", StringComparison.OrdinalIgnoreCase) ||
                    key.Contains(@"\x", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            }
        }
        CheckConfig(home);
        for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
            CheckConfig(Path.Combine(dir.FullName, ".codex"));
    }

    internal sealed class ContextLease(SemaphoreSlim gate, IDisposable marker, IDisposable file,
        string executable, CodexHistoryVersion version, Func<CancellationToken, bool, Task> check,
        Func<CancellationToken, CodexContextBatch> read) : IDisposable
    {
        private int _disposed;
        internal string Executable => executable;
        internal CodexHistoryVersion Version => version;
        internal Task CheckAsync(CancellationToken token, bool launching = false)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            return check(token, launching);
        }
        internal CodexContextBatch Read(CancellationToken token)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            return read(token);
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { file.Dispose(); }
            finally
            {
                try { marker.Dispose(); }
                finally { gate.Release(); }
            }
        }
    }
}
#endif
