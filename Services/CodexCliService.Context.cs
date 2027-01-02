#if WINDOWS_PROJECTS || MAC_PERSONAL
using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIUsageMonitor.Services;

internal sealed partial class CodexCliService
{
    // The reservation owner keeps this gate through the handoff. Entering it
    // also evicts a cached quota server before the private writer is started.
    internal Task WithContextProfileAsync(Guid profile, Func<Task> work, CancellationToken token)
    {
        if (profile == Guid.Empty) throw new InvalidDataException();
        return WithProfileLockAsync(profile, async () =>
        {
            token.ThrowIfCancellationRequested();
            await work().ConfigureAwait(false);
            return true;
        }, token);
    }

    internal Task<ContextWriter> StartContextAsync(Guid profile, string email, string folder,
        Guid sourceThread, CancellationToken token, Func<CancellationToken, Task>? beforeStart = null) =>
        WithTerminalTimeoutAsync(ct => ContextWriter.StartAsync(this, profile, email, folder, sourceThread, ct, beforeStart), token);

    internal sealed class ContextWriter : IAsyncDisposable
    {
        private const string ThreadSource = "ai_deck_context";
        private readonly Server _server;
        private readonly string _home, _folder, _email;
        private readonly ArrayBufferWriter<byte> _packet = new();
        private int _attempted;
        private int _injected;

        internal Guid Id { get; }
        internal string Executable { get; }
        internal string Rollout { get; }

        private ContextWriter(Server server, string executable, string home, string folder, string email,
            Guid id, string rollout)
        {
            _server = server;
            _home = home;
            _folder = folder;
            _email = email;
            Executable = executable;
            Id = id;
            Rollout = rollout;
        }

        internal static async Task<ContextWriter> StartAsync(CodexCliService cli, Guid profile, string email,
            string folder, Guid sourceThread, CancellationToken token, Func<CancellationToken, Task>? beforeStart)
        {
            if (profile == Guid.Empty || sourceThread == Guid.Empty || string.IsNullOrWhiteSpace(email) ||
                !WorkspaceDiscovery.LocalDirectory(folder) ||
                !ProjectFolderPolicy.Outside(folder, AppDataPaths.UserDataDirectory)) throw new InvalidDataException();
            var home = LocalAppData.CheckedProfileDirectory(profile);
            var auth = new FileInfo(Path.Combine(home, "auth.json"));
            if (!WorkspaceDiscovery.LocalDirectory(home) || !auth.Exists || auth.LinkTarget != null ||
                auth.Length == 0 || auth.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                new DirectoryInfo(Path.Combine(home, "sessions")).LinkTarget != null)
                throw new CodexCliAuthenticationException("errors.codex_cli_signed_out");

            token.ThrowIfCancellationRequested();
            var process = cli.Start(profile, CodexCommand.AppServer, privateServer: true);
            var server = new Server(process) { Token = token };
            try
            {
                await server.InitializeAsync(experimental: true);
                RequireEmail(await ReadIdentityAsync(server), email);
                token.ThrowIfCancellationRequested();
                if (beforeStart != null) await beforeStart(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var result = await server.RequestAsync("thread/start", new JsonObject
                {
                    ["cwd"] = folder, ["ephemeral"] = false, ["threadSource"] = ThreadSource
                });
                var thread = Property(result, "thread");
                if (!Guid.TryParseExact(String(thread, "id"), "D", out var id) || id == Guid.Empty ||
                    id == sourceThread || !WorkspaceDiscovery.Paths.Equals(String(thread, "cwd"), folder) ||
                    String(thread, "source") != "vscode" || String(thread, "threadSource") != ThreadSource ||
                    Property(thread, "ephemeral").ValueKind != JsonValueKind.False ||
                    Property(thread, "archived").ValueKind is not (JsonValueKind.False or JsonValueKind.Undefined) ||
                    String(Property(thread, "status"), "type") != "idle" ||
                    Property(thread, "turns") is not { ValueKind: JsonValueKind.Array } turns ||
                    turns.GetArrayLength() != 0 ||
                    String(thread, "path") is not { Length: > 0 } path) throw new InvalidDataException();
                foreach (var field in new[] { "parentThreadId", "forkedFromId", "attachedToThreadId" })
                    if (Property(thread, field).ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                        throw new InvalidDataException();
                var writer = new ContextWriter(server, process.StartInfo.FileName, home, folder, email, id, path);
                CheckDestination(home, folder, id, path, saved: false);
                token.ThrowIfCancellationRequested();
                return writer;
            }
            catch
            {
                await server.DisposeAsync();
                throw;
            }
        }

        // The CLI returns a future path. No pre-existing rollout, link or
        // redirect is permitted, including one installed after thread/start.
        private static void CheckDestination(string home, string folder, Guid id, string rollout, bool saved)
        {
            var root = Path.Combine(home, "sessions");
            if (id == Guid.Empty || !Guid.TryParseExact(Path.GetFileName(home), "N", out var profile) ||
                profile == Guid.Empty || !WorkspaceDiscovery.Paths.Equals(home, LocalAppData.CheckedProfileDirectory(profile)) ||
                !WorkspaceIndexReader.LocalPath(rollout) || !WorkspaceDiscovery.LocalDirectory(home) ||
                !WorkspaceDiscovery.LocalDirectory(folder) || !ProjectFolderPolicy.Outside(folder, AppDataPaths.UserDataDirectory) ||
                !rollout.StartsWith(root + Path.DirectorySeparatorChar, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new InvalidDataException();
            var file = new FileInfo(rollout);
            var dir = home;
            foreach (var segment in Path.GetRelativePath(home, file.DirectoryName!).Split(Path.DirectorySeparatorChar))
            {
                dir = Path.Combine(dir, segment);
                var part = new DirectoryInfo(dir);
                if (part.LinkTarget != null || (part.Exists && part.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                    throw new InvalidDataException();
            }
            if (!file.Name.StartsWith("rollout-", StringComparison.Ordinal) || file.Name.Contains('_') ||
                !file.Name.EndsWith($"-{id:D}.jsonl", StringComparison.Ordinal) ||
                file.Exists != saved || file.LinkTarget != null || Directory.Exists(rollout) ||
                saved && file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
        }

        internal Task InjectAsync(CodexContextBatch batch, CancellationToken token,
            Func<CancellationToken, Task>? beforeWrite = null) =>
            WithTerminalTimeoutAsync(async ct =>
            {
                // A missing reply can still mean a committed write. Never replay.
                if (Interlocked.Exchange(ref _attempted, 1) != 0) throw new InvalidOperationException();
                _server.Token = ct;
                RequireEmail(await ReadIdentityAsync(_server), _email);
                if (beforeWrite != null) await beforeWrite(ct).ConfigureAwait(false);
                CheckDestination(_home, _folder, Id, Rollout, saved: false);
                ct.ThrowIfCancellationRequested();
                await _server.InjectItemsAsync(batch, Id, _packet);
                Interlocked.Exchange(ref _injected, 1);
                return true;
            }, token, seconds: 18); // Initial persistence can outlast the normal read timeout.

        internal Task FinishAsync(CancellationToken token) =>
            WithTerminalTimeoutAsync(async ct =>
            {
                if (Interlocked.Exchange(ref _injected, 0) != 1) throw new InvalidOperationException();
                await _server.CloseInputAsync(ct);
                using var packet = JsonDocument.Parse(_packet.WrittenMemory);
                await VerifySavedAsync(_home, _folder, Id, Rollout, packet.RootElement.GetProperty("params"), ct);
                return true;
            }, token);

        internal static async Task VerifyExistingAsync(string home, string folder, Guid id, string rollout,
            CodexContextBatch batch, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var buffer = new ArrayBufferWriter<byte>();
            try
            {
                using (var writer = new Utf8JsonWriter(buffer)) batch.WriteParameters(writer, id);
                using var parameters = JsonDocument.Parse(buffer.WrittenMemory);
                await VerifySavedAsync(home, folder, id, rollout, parameters.RootElement, token);
            }
            finally { buffer.Clear(); }
        }

        private static async Task VerifySavedAsync(string home, string folder, Guid id, string rollout,
            JsonElement parameters, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            CheckDestination(home, folder, id, rollout, saved: true);
            using var stream = new FileStream(rollout, FileMode.Open, FileAccess.Read, FileShare.Read,
                4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length is <= 0 or > 8 * 1024 * 1024) throw new InvalidDataException();
            using var reader = new StreamReader(stream);
            using var first = JsonDocument.Parse(await reader.ReadLineAsync(token) ?? throw new InvalidDataException());
            var meta = Property(first.RootElement, "payload");
            if (String(first.RootElement, "type") != "session_meta" || String(meta, "id") != id.ToString("D") ||
                !WorkspaceDiscovery.Paths.Equals(String(meta, "cwd"), folder) ||
                String(meta, "thread_source") != ThreadSource) throw new InvalidDataException();

            // Codex writes its own instructions and environment before our
            // messages. Require the complete ordered batch at the end.
            var expected = parameters.GetProperty("items");
            int matched = 0;
            while (await reader.ReadLineAsync(token) is { } line)
            {
                token.ThrowIfCancellationRequested();
                using var row = JsonDocument.Parse(line);
                if (String(row.RootElement, "type") != "response_item") continue;
                var item = Property(row.RootElement, "payload");
                if (matched < expected.GetArrayLength() && String(item, "type") == "message" &&
                    String(item, "role") == String(expected[matched], "role") &&
                    JsonElement.DeepEquals(Property(item, "content"), Property(expected[matched], "content")))
                    matched++;
                else if (matched != 0 || String(item, "role") == "assistant") throw new InvalidDataException();
            }
            if (matched != expected.GetArrayLength()) throw new InvalidDataException();
        }

        public async ValueTask DisposeAsync()
        {
            _packet.Clear();
            await _server.DisposeAsync();
        }
    }

    private sealed partial class Server
    {
        internal async Task InjectItemsAsync(CodexContextBatch batch, Guid destination, ArrayBufferWriter<byte> packet)
        {
            int request = ++_requestId;
            using (var writer = new Utf8JsonWriter(packet))
            {
                writer.WriteStartObject();
                writer.WriteNumber("id", request);
                writer.WriteString("method", "thread/inject_items");
                writer.WritePropertyName("params");
                batch.WriteParameters(writer, destination);
                writer.WriteEndObject();
            }
            packet.GetSpan(1)[0] = (byte)'\n';
            packet.Advance(1);
            var input = process.StandardInput.BaseStream;
            await input.WriteAsync(packet.WrittenMemory, Token);
            await input.FlushAsync(Token);
            await ReadResultAsync(request);
        }

        internal async Task CloseInputAsync(CancellationToken token)
        {
            process.StandardInput.Close();
            await Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, token),
                process.WaitForExitAsync(token));
            if (process.ExitCode != 0) throw new CodexCliException("errors.codex_cli_command");
        }
    }
}
#endif
