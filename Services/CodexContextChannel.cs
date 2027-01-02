#if WINDOWS_PROJECTS || MAC_PERSONAL
using System.Security.Cryptography;
using System.Text;

namespace AIUsageMonitor.Services;

// A crash after sending a write must not cause another injection on the next
// click. The receipt contains only the new ID, never text or login material.
internal sealed class CodexContextReceipt
{
    private readonly string _path;
    private readonly Guid _profile;
    private readonly string _home;

    internal CodexContextReceipt(CodexContextTarget target, CodexHistoryVersion version)
    {
        _profile = target.Profile;
        _home = LocalAppData.CheckedProfileDirectory(_profile);
        string key = $"{target.Project:N}/{target.LocalAccount:N}/{target.Row.Key.Id:N}/{version.Revision:N}";
        _path = Path.Combine(_home, ".aideck-context-" + Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(key))));
    }

    private void CheckPath()
    {
        StorageLocation.RequireActiveStore();
        if (LocalAppData.CheckedProfileDirectory(_profile) != _home || new FileInfo(_path).LinkTarget != null ||
            Directory.Exists(_path)) throw new InvalidDataException();
    }

    internal FileStream Begin()
    {
        CheckPath();
        return new FileStream(_path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16, FileOptions.WriteThrough);
    }

    internal Guid? Read()
    {
        CheckPath();
        try
        {
            using var file = File.Open(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length != 16) throw Pending();
            Span<byte> bytes = stackalloc byte[16];
            file.ReadExactly(bytes);
            var id = new Guid(bytes);
            return id != Guid.Empty ? id : throw Pending();
        }
        catch (FileNotFoundException) { return null; }
    }

    internal static CodexCliException Pending() => new("external_chats.context_pending");

    internal void Complete(Guid destination)
    {
        if (Read() != destination) throw Pending();
        File.Delete(_path);
    }
}

internal sealed class CodexContextChannel(
    CodexContextTarget target, ExternalConversationSession.ContextLease source, CodexCliService cli,
    string folder, string email, string home, Action<TerminalRun> started) : ICodexContextChannel
{
    private CodexCliService.ContextWriter? _writer;
    private CodexContextReceipt? _receipt;
    private IndexedConversation? _verified;
    private (long Length, DateTime Modified) _stamp;
    private FileStream? _pending;

    public Task RevalidateAsync(CodexContextTarget expected, CancellationToken token)
    {
        if (target != expected || LocalAppData.CheckedProfileDirectory(target.Profile) != home)
            throw new InvalidDataException();
        return source.CheckAsync(token);
    }

    public Task<CodexContextBatch> ReadAsync(CancellationToken token) => Task.FromResult(source.Read(token));

    public async Task<Guid?> RecoverAsync(CodexContextBatch batch, CancellationToken token)
    {
        _receipt = new(target, source.Version);
        if (_receipt.Read() is not Guid id) return null;
        try
        {
            await VerifyAsync(id, batch, token).ConfigureAwait(false);
            return id;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { throw CodexContextReceipt.Pending(); }
    }

    private async Task VerifyAsync(Guid id, CodexContextBatch batch, CancellationToken token)
    {
        if (id == target.Row.Key.Id || id == Guid.Empty) throw new InvalidDataException();
        var row = WorkspaceIndexReader.ReadContextDestination(home, folder, id, token);
        if (row.Source != "vscode" || row.Rollout == null ||
            !ExternalConversationSession.RolloutNameMatches(Path.GetFileName(row.Rollout), id) ||
            (_writer != null && !WorkspaceDiscovery.Paths.Equals(row.Rollout, _writer.Rollout)))
            throw new InvalidDataException();
        if (row.CreatorUser != null || row.CreatorAccount != null)
        {
            if (ExternalLogin.TryCodexProfile(target.Profile, email)?.Matches(row) != true)
                throw new InvalidDataException();
        }
        if (_writer == null) // FinishAsync already checked a freshly written rollout.
            await CodexCliService.ContextWriter.VerifyExistingAsync(home, folder, id, row.Rollout, batch, token)
                .ConfigureAwait(false);
        _stamp = Stamp(row.Rollout);
        _verified = row;
    }

    private static (long, DateTime) Stamp(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget != null || file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            file.DirectoryName == null || !WorkspaceDiscovery.LocalDirectory(file.DirectoryName))
            throw new InvalidDataException();
        return (file.Length, file.LastWriteTimeUtc);
    }

    public async Task<Guid> StartNewAsync(CancellationToken token)
    {
        if (_receipt == null || _verified != null || _writer != null) throw new InvalidOperationException();
        _writer = await cli.StartContextAsync(target.Profile, email, folder, target.Row.Key.Id, token,
            async ct =>
            {
                await source.CheckAsync(ct).ConfigureAwait(false);
                _pending = _receipt.Begin();
            }).ConfigureAwait(false);
        if (_pending == null || !WorkspaceDiscovery.Paths.Equals(_writer.Executable, source.Executable))
            throw new InvalidDataException();
        _pending.Write(_writer.Id.ToByteArray());
        _pending.Flush(flushToDisk: true);
        _pending.Dispose();
        _pending = null;
        return _writer.Id;
    }

    public async Task InjectAsync(Guid destination, CodexContextBatch batch, CancellationToken token)
    {
        if (_writer == null || _writer.Id != destination || _receipt?.Read() != destination)
            throw new InvalidDataException();
        await _writer.InjectAsync(batch, token, ct => source.CheckAsync(ct)).ConfigureAwait(false);
        await _writer.FinishAsync(token).ConfigureAwait(false);
        await VerifyAsync(destination, batch, token).ConfigureAwait(false);
    }

    public async Task OpenAsync(Guid destination, CancellationToken token)
    {
        if (_verified is not { } expected || expected.Id != destination || _receipt == null || _receipt.Read() != destination)
            throw new InvalidDataException();
        async Task CheckAsync()
        {
            await source.CheckAsync(token, launching: true).ConfigureAwait(false);
            if (WorkspaceIndexReader.ReadContextDestination(home, folder, destination, token) != expected ||
                Stamp(expected.Rollout!) != _stamp || ExternalConversationSession.WriterBusy(home, destination))
                throw new InvalidDataException();
        }
        var run = await DesktopTerminal.StartAsync(AiProvider.Codex, source.Executable, home, [folder], false,
            CheckAsync, token,
            new TerminalLaunchOptions(Conversation: destination) { WithContext = true })
            .ConfigureAwait(false);
        started(new TerminalRun(ObserveAsync(run, _receipt, destination)));
    }

    private static async Task<bool> ObserveAsync(TerminalRun run, CodexContextReceipt receipt, Guid id)
    {
        if (await run.Failed.ConfigureAwait(false)) return true;
        try { receipt.Complete(id); }
        catch (Exception ex) { Log.Error($"Context receipt cleanup failed ({ex.GetType().Name})"); }
        return false;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            _pending?.Dispose();
            if (_writer != null) await _writer.DisposeAsync().ConfigureAwait(false);
        }
        finally { source.Dispose(); }
    }
}
#endif
