namespace AIUsageMonitor.Services;

// Persist only view preferences. Search text and account details stay out of this file.
internal sealed record WorkspaceViewOptions(
    AiProvider? ProviderFilter = null,
    bool AttentionOnly = false,
    bool PaidOnly = false,
    bool GroupByProvider = true,
    int SortIndex = 0);

internal sealed class WorkspaceViewOptionsStore(string path)
{
    internal bool SaveSucceeded { get; private set; } = true;
    internal Task PendingSave { get; private set; } = Task.CompletedTask;

    internal WorkspaceViewOptions Load(ProviderRegistry? registry = null)
    {
        try
        {
            if (!File.Exists(path)) return new();
            var options = JsonFileUtility.Read<WorkspaceViewOptions>(path) ?? new();
            return options with
            {
                ProviderFilter = options.ProviderFilter is { } provider && (registry ?? ProviderRegistry.Default).Supports(provider)
                    ? provider : null,
                SortIndex = options.SortIndex is >= 0 and <= 4 ? options.SortIndex : 0
            };
        }
        catch (Exception ex)
        {
            Log.Error("Could not load workspace view options", ex);
            return new();
        }
    }

    // UI calls arrive in order. Chain atomic writes so a slower save cannot undo a later reset.
    internal void Save(WorkspaceViewOptions options) => PendingSave = WriteAsync(PendingSave, options);

    private async Task WriteAsync(Task previous, WorkspaceViewOptions options)
    {
        try
        {
            await previous.ConfigureAwait(false);
            await JsonFileUtility.WriteAsync(path, options).ConfigureAwait(false);
            SaveSucceeded = true;
        }
        catch (Exception ex)
        {
            SaveSucceeded = false;
            Log.Error("Could not save workspace view options", ex);
        }
    }
}
