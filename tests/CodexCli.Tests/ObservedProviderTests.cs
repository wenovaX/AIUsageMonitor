using AIUsageMonitor.Services;
using AIUsageMonitor.Views;

internal static class ObservedProviderTests
{
    private const AiProvider Local = (AiProvider)99;
    private static readonly string FileName = AppDataPaths.GetDataFilePath("observation.json");
    private sealed record State(string Id, DateTime? Timestamp, ProviderQuota[] Windows);

    // This adapter lives only in the test assembly and uses the test data folder.
    private sealed class LocalSource : IObservedProvider
    {
        private readonly List<ObservedAccount> _rows = [];
        private Action<ObservedAccount>? _notify;
        public ProviderDescriptor Descriptor { get; } = new(Local, "Offline sample", Local, "◉", "Codex",
            ProviderPlatform.Desktop, ProviderConnection.Observation, 10, "Local");
        public IReadOnlyList<ObservedAccount> Accounts => _rows;

        public async Task StartAsync(Action<ObservedAccount> changed, CancellationToken token)
        {
            _notify = changed;
            if (!File.Exists(FileName)) return;
            var state = await JsonFileUtility.ReadAsync<State>(FileName) ?? throw new InvalidDataException();
            _rows.Add(new(Descriptor, state.Id, "Example") { last_updated = state.Timestamp, Quotas = state.Windows });
        }

        public Task StopAsync() { _notify = null; return Task.CompletedTask; }

        public async Task<ObservedAccount> AddAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var row = new ObservedAccount(Descriptor, Guid.NewGuid().ToString("N"), "Example");
            await JsonFileUtility.WriteAsync(FileName, new State(row.id, null, []));
            _rows.Add(row);
            return row;
        }

        internal async Task ReceiveAsync(ObservedAccount row, DateTime timestamp, params ProviderQuota[] windows)
        {
            if (!_rows.Contains(row) || _notify == null || timestamp <= row.last_updated ||
                windows.Length == 0 || windows.Any(q => !double.IsFinite(q.Used) || q.Used < 0 || q.Used > q.Limit))
                return;
            await JsonFileUtility.WriteAsync(FileName, new State(row.id, timestamp, windows));
            row.last_updated = timestamp;
            row.Quotas = windows;
            _notify(row);
        }

        public Task RemoveAsync(ObservedAccount row, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            File.Delete(FileName);
            _rows.Remove(row);
            return Task.CompletedTask;
        }
    }

    private static Task Done() => Task.CompletedTask;
    private static void Check(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }

    internal static async Task RunAsync(AccountActions actions)
    {
        var transport = new AccountActionTests.TestProviders();
        var now = DateTimeOffset.UtcNow;
        string? id = null;
        for (int boot = 0; boot < 3; boot++)
        {
            var source = new LocalSource();
            var directory = new AccountDirectory([], [], observations: [source]);
            var snapshots = new ProviderSnapshots();
            var model = new WorkspaceHomeViewModel(new(), directory.Registry);
            var session = new RefreshSession(directory, snapshots, transport, 1, menuBar: true);
            int invalidations = 0;
            session.Invalidated += () => invalidations++;
            await session.StartAsync(Done, transport);
            var catalog = directory.Registry;
            Check(catalog.AddOptions.Single(d => d.Id == Local) == source.Descriptor &&
                catalog.Filters.Contains(source.Descriptor) && !catalog.CanRefresh(Local), "Registration lost");
            void Render(bool anonymous = false) => model.UpdateOverview(snapshots.Read(directory, anonymous), anonymous);
            if (boot == 2)
            {
                Render();
                Check(model.Accounts.Count == 0 && !File.Exists(FileName), "Deleted source restored");
                await session.StopAsync(Done, Done);
                break;
            }

            if (boot == 0)
            {
                var result = await session.Operations.TryBegin()!.AddObservedAsync(Local);
                var row = (ObservedAccount)result!.Account!;
                id = row.id;
                Render();
                Check(model.Accounts.Single().Quotas.Count == 0, "Invented initial reading");
                await source.ReceiveAsync(row, now.UtcDateTime,
                    new("short", 32, 100, now.AddHours(1), WindowDurationSeconds: 18000),
                    new("week", 80, 100, now.AddDays(2), WindowDurationSeconds: 604800));
                await source.ReceiveAsync(row, now.UtcDateTime.AddSeconds(1), new ProviderQuota("bad", 101, 100, null));
                await source.ReceiveAsync(row, now.UtcDateTime.AddSeconds(-1), new ProviderQuota("old", 0, 100, null));
                Check(invalidations == 1, "Ignored or stale reading changed the UI");
                model.ProviderFilter = Local;
                model.SaveViewOptions();
                await model.PendingViewSave;
            }
            Render();
            var card = model.VisibleRows("Offline sample", now).Single();
            Check(model.ProviderFilter == Local && card.Account.Id == id && card.Account.Tier == ProviderPlanTier.Unknown &&
                !card.Account.CanRefresh && card.Quotas.Select(q => QuotaDisplay.RemainingLabel(q, now)).SequenceEqual(["68%", "20%"]),
                "Card, saved filter or plan mismatch");
            List<string> lines = [];
            QuotaDisplay.AppendMenuAccount(lines, card.Account, card.Name, null, now);
            Check(lines.Count == 3 && lines[0].StartsWith("#Offline sample") && lines[1].StartsWith("=5h") &&
                lines[1].EndsWith("\t68%") && lines[2].EndsWith("\t20%"), "Menu disagrees with card");
            var live = source.Accounts.Single();
            Check(directory.RefreshBatch(null).Length == 0 && directory.RefreshBatch(DateTime.MaxValue).Length == 0,
                "Observation in polling batch");
            await session.RefreshAllAsync(RefreshPriority.Manual);
            Check(!await session.RefreshAsync(Local, live, RefreshPriority.Manual) && transport.Requests == 0, "Polled a local source");
            if (boot == 0)
            {
                await model.SaveAliasAsync(card.Account, "Alias");
                Render(true);
                Check(model.VisibleRows("Alias", now).Count == 0 && model.Accounts.Single().DisplayName != "Example",
                    "Anonymous card leaked identity");
            }
            else
            {
                Check(card.Name == "Alias", "Lost saved alias");
                await source.ReceiveAsync(live, now.UtcDateTime.AddMinutes(1),
                    new ProviderQuota("week", 95, 100, now.AddDays(1), WindowDurationSeconds: 604800));
                Render();
                Check(model.VisibleRows("", now).Single().Quotas.Count == 1, "Inferred a missing window");
                var removal = await actions.RemoveAsync(session.Operations.TryBegin()!, Local, live, model.RemoveAliasAsync);
                await source.ReceiveAsync(live, now.UtcDateTime.AddMinutes(2), new ProviderQuota("late", 0, 100, null));
                Render();
                Check(removal is { ErrorKey: null } && model.Accounts.Count == 0 &&
                    new WorkspaceAliases().Read(card.Account) == null, "Removal did not survive late observation");
            }
            await session.StopAsync(Done, Done);
        }
        Console.WriteLine("PASS observed provider add, receive, card, menu, privacy, no polling, restart and delete");
    }
}
