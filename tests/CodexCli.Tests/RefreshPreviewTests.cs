using AIUsageMonitor.Services;
using AIUsageMonitor.Views;

internal static class RefreshPreviewTests
{
    internal static void Run()
    {
        const AiProvider provider = AiProvider.Codex;
        var model = new WorkspaceHomeViewModel(new(), new AccountDirectory([], []).Registry);
        var row = new ProviderAccount(provider, "one", "Fixture", false, null, []);
        var other = row with { Id = "two" };
        model.UpdateOverview([row, other], false);
        var pending = model.BeginRefreshPreview(provider, row.Id);
        if (pending == null || !model.HasRefreshPreview || !model.Find(provider, row.Id)!.IsRefreshQueued ||
            model.BeginRefreshPreview(provider, row.Id) != null || model.Find(provider, other.Id)!.IsRefreshQueued ||
            model.Accounts[0].IsRefreshQueued)
            throw new Exception("An input preview duplicated work or escaped into the source snapshot.");

        // A concurrent render can reorder rows and switch to anonymous labels.
        model.UpdateOverview([other, row with { DisplayName = "Account 2" }], true);
        if (model.Find(provider, row.Id) is not { DisplayName: "Account 2", IsRefreshQueued: true } ||
            !model.EndRefreshPreview(pending) || model.HasRefreshPreview || model.Find(provider, row.Id)!.IsRefreshQueued)
            throw new Exception("A rejected terminal probe left stale feedback or a private name.");

        var accepted = model.BeginRefreshPreview(provider, row.Id)!;
        if (!model.UpdateRefreshState(provider, row.Id, false, true, out _) || model.HasRefreshPreview ||
            model.BeginRefreshPreview(provider, row.Id) != null ||
            !model.UpdateRefreshState(provider, row.Id, true, false, out _) ||
            model.EndRefreshPreview(accepted) || !model.Find(provider, row.Id)!.IsRefreshing)
            throw new Exception("Preview cleanup overwrote an active job.");
        model.UpdateRefreshState(provider, row.Id, false, false, out _);
        var next = model.BeginRefreshPreview(provider, row.Id);
        if (next == null || model.EndRefreshPreview(accepted) || !model.EndRefreshPreview(next))
            throw new Exception("A late completion released a different input.");
        model.UpdateOverview([row with { HasCredentialConflict = true }], false);
        if (model.BeginRefreshPreview(provider, row.Id) != null || model.BeginRefreshPreview(provider, other.Id) != null)
            throw new Exception("A protected or removed account accepted a refresh.");
        Console.WriteLine("PASS immediate account feedback, duplicate input, anonymity, busy rollback and queue handoff");
    }
}
