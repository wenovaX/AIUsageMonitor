using System.Text.Json;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;

var row = new ExternalConversationRow(new(ExternalConversationSource.CodexCli, Guid.NewGuid(), Guid.NewGuid()),
    DateTimeOffset.UtcNow, null, false)
{
    AccountMismatch = true, ContextAvailable = true, BindingId = Guid.NewGuid(), MatchState = CodexMatchState.Matched
};
var target = new CodexContextTarget(row, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
static void Check(bool pass) { if (!pass) throw new Exception("Context transfer invariant failed"); }
static async Task Reject<T>(Func<Task> call) where T : Exception
{
    try { await call(); }
    catch (T) { return; }
    throw new Exception("Unexpected acceptance");
}
foreach (var invalid in new[] {
    row with { ContextAvailable = false },
    row with { AccountMismatch = false }, row with { IsBusy = true }, row with { BindingId = Guid.Empty },
    row with { MatchState = CodexMatchState.Unknown }, row with { MatchState = CodexMatchState.NeedsConnection },
    row with { Key = row.Key with { Source = ExternalConversationSource.AntigravityCli } }
})
{
    var blocked = new CodexContextTransfer(target with { Row = invalid });
    await Reject<InvalidOperationException>(() => blocked.RunAsync((_, _) => throw new Exception(),
        (_, _) => throw new Exception(), default));
}
Check(!default(CodexContextTarget).IsCandidate && !target.ToString().Contains(row.BindingId.ToString()));
Console.WriteLine("PASS only a unique idle Codex mismatch is a transfer candidate");

static Task<bool> Yes(CodexContextTarget _, CancellationToken token) => Task.FromResult(true);
var declined = new CodexContextTransfer(target);
await declined.RunAsync((_, _) => Task.FromResult(false), (_, _) => throw new Exception(), default);
Check(declined.Phase == CodexContextPhase.Declined);
var fake = new Fake(target);
var attempt = new CodexContextTransfer(target);
var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
var first = attempt.RunAsync((_, _) => answer.Task, fake.ReserveAsync, default);
await Reject<InvalidOperationException>(() => attempt.RunAsync(Yes, fake.ReserveAsync, default));
Check(fake.Trace == "");
answer.SetResult(true);
await first;
Check(fake.Trace == "L?R?C?I?OX" && attempt.Phase == CodexContextPhase.Opened && attempt.Destination == fake.Id);
Console.WriteLine("PASS no read before consent, duplicate click, only a new ID, ordered checks and release");

for (int i = 1; i <= 4; i++)
{
    var stale = new Fake(target) { Invalidate = i };
    var handoff = new CodexContextTransfer(target);
    await Reject<InvalidDataException>(() => handoff.RunAsync(Yes, stale.ReserveAsync, default));
    Check(stale.Trace == new[] { "L?X", "L?R?X", "L?R?C?X", "L?R?C?I?X" }[i - 1]);
}
foreach (var id in new[] { Guid.Empty, row.Key.Id })
{
    var wrong = new Fake(target) { Id = id };
    var handoff = new CodexContextTransfer(target);
    await Reject<InvalidDataException>(() => handoff.RunAsync(Yes, wrong.ReserveAsync, default));
    Check(wrong.Trace == "L?R?CX" && handoff.Destination == null);
}
using (var cancelled = new CancellationTokenSource())
{
    var interrupted = new Fake(target) { Cancel = cancelled };
    var handoff = new CodexContextTransfer(target);
    await Reject<OperationCanceledException>(() => handoff.RunAsync(Yes, interrupted.ReserveAsync, cancelled.Token));
    Check(interrupted.Trace == "L?RX" && handoff.Destination == null);
}
var uncertain = new Fake(target) { LostAck = true };
var pending = new CodexContextTransfer(target);
await Reject<IOException>(() => pending.RunAsync(Yes, uncertain.ReserveAsync, default));
await Reject<InvalidOperationException>(() => pending.RunAsync(Yes, uncertain.ReserveAsync, default));
Check(uncertain.Trace == "L?R?C?IX" && pending.Phase == CodexContextPhase.Injecting &&
    pending.Destination == uncertain.Id);
Console.WriteLine("PASS stale selection, cancelled scan, bad IDs and uncertain write without replay");
var retry = new Fake(target) { Recover = true };
var retryTransfer = new CodexContextTransfer(target);
await retryTransfer.RunAsync(Yes, retry.ReserveAsync, default);
Check(retry.Trace == "L?R??OX" && retryTransfer.Destination == retry.Id);
Console.WriteLine("PASS confirmed prior save only reopens the terminal");

foreach (var invalid in new[] { new CodexExchange("", "a"), new CodexExchange("x", "\ud800"),
    new CodexExchange("x", new string('b', CodexContextLimits.MaxUtf8Bytes)) })
{
    await Reject<InvalidDataException>(() => Task.FromResult(new CodexContextBatch([invalid])));
}
Console.WriteLine("PASS invalid text and over-budget rejection before writing");

sealed class Fake(CodexContextTarget expected) : ICodexContextChannel
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public int Invalidate { get; init; }
    public bool LostAck { get; init; }
    public bool Recover { get; init; }
    public Task<Guid?> RecoverAsync(CodexContextBatch batch, CancellationToken token) =>
        Task.FromResult<Guid?>(Recover ? Id : null);
    public CancellationTokenSource? Cancel { get; init; }
    private int _checks;
    public string Trace { get; private set; } = "";
    public Task<ICodexContextChannel> ReserveAsync(CodexContextTarget t, CancellationToken token)
    {
        if (t != expected) throw new Exception();
        Trace += "L";
        return Task.FromResult<ICodexContextChannel>(this);
    }
    public Task RevalidateAsync(CodexContextTarget t, CancellationToken token)
    {
        Trace += "?";
        if (++_checks == Invalidate || t != expected) throw new InvalidDataException();
        return Task.CompletedTask;
    }
    public Task<CodexContextBatch> ReadAsync(CancellationToken token)
    {
        Trace += "R";
        Cancel?.Cancel();
        return Task.FromResult(new CodexContextBatch([new("한글 \"role\"\n", "reply")]));
    }
    public Task<Guid> StartNewAsync(CancellationToken token) { Trace += "C"; return Task.FromResult(Id); }
    public Task InjectAsync(Guid destination, CodexContextBatch batch, CancellationToken token)
    {
        Trace += "I";
        if (LostAck) throw new IOException();
        using var bytes = new MemoryStream();
        using (var writer = new Utf8JsonWriter(bytes)) batch.WriteParameters(writer, destination);
        using var json = JsonDocument.Parse(bytes.ToArray());
        var args = json.RootElement;
        var items = args.GetProperty("items");
        if (args.GetProperty("threadId").GetGuid() != Id || items.GetArrayLength() != 2 ||
            items[0].GetProperty("role").GetString() != "user" || items[1].GetProperty("role").GetString() != "assistant" ||
            items[0].GetProperty("content")[0].GetProperty("type").GetString() != "input_text" ||
            items[1].GetProperty("content")[0].GetProperty("type").GetString() != "output_text" ||
            items[0].GetProperty("content")[0].GetProperty("text").GetString() != "한글 \"role\"\n") throw new Exception();
        return Task.CompletedTask;
    }
    public Task OpenAsync(Guid id, CancellationToken token)
    {
        if (id != Id) throw new Exception();
        Trace += "O";
        return Task.CompletedTask;
    }
    public ValueTask DisposeAsync() { Trace += "X"; return ValueTask.CompletedTask; }
}
