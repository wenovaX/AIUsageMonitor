using AIUsageMonitor.Localization;
using AIUsageMonitor.Models;
using AIUsageMonitor.Services;
using static AIUsageMonitor.Services.AiProvider;

internal static class AccountDirectoryTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void Run()
    {
        LocalizationManager.Initialize("en");
        var cutoff = DateTime.Today;
        var cloud = new CloudAccount { id = "same", name = "Cloud Name", email = "cloud@example.invalid" };
        var cli = new CodexAccount { id = "same", name = "CLI Name", email = "cli@example.invalid",
            last_updated = cutoff, PrimaryWindowSeconds = 18000, primaryUsedPercent = 25 };
        var google = new List<CloudAccount> { cloud };
        var codex = new List<CodexAccount> { cli };
        ApiProjectAccount[] api =
        [
            new() { Provider = GeminiApi, id = "same", ProjectId = "demo-gemini", last_updated = cutoff.AddTicks(1) },
            new() { Provider = OpenAiApi, id = "same", ProjectId = "demo-openai" }
        ];
        var directory = new AccountDirectory(google, codex, api);
        var cache = new ProviderSnapshots();
        IReadOnlyList<ProviderAccount> Read(bool anonymous = false) => cache.Read(directory, anonymous);
        Check(directory.Find(Antigravity, "same") == cloud && directory.Find(Codex, "same") == cli &&
            directory.Find(GeminiApi, "same") == api[0] && directory.Find(OpenAiApi, "same") == api[1] &&
            directory.Find((AiProvider)2, "same") is null && directory.Find(Codex, "missing") is null, "Mixed identities");
        var manual = directory.RefreshBatch(null);
        Check(manual.Select(x => x.Provider).SequenceEqual([Antigravity, Codex, GeminiApi, OpenAiApi]), "Store order");
        Array.Reverse(manual);
        Check(directory[0] == cloud && directory.RefreshBatch(cutoff).Select(x => x.Account)
            .SequenceEqual([cloud, cli, api[1]]), "Stale filter or live store changed");
        var original = Read();
        Check(ReferenceEquals(original, Read()), "Unchanged read performed work");
        cli.IsRefreshing = true;
        var busy = Read();
        Check(busy[1].IsRefreshing && !original[1].IsRefreshing && ReferenceEquals(original[1].Quotas, busy[1].Quotas)
            && ReferenceEquals(original[0], busy[0]), "Phase update recreated quotas or mutated a reader");
        cloud.access_token = "test-only";
        var connected = Read();
        Check(connected[0].HasGoogleLogin && !connected[0].AgyLinked && !original[0].HasGoogleLogin &&
            ReferenceEquals(connected[1], busy[1]), "Metadata-only connection lost");
        cloud.AgyLinked = true;
        var verified = Read();
        Check(verified[0].AgyLinked && verified[0].HasGoogleLogin && !connected[0].AgyLinked, "CLI link not invalidated");
        cloud.AgyNeedsRelink = true;
        cache.Invalidate(cloud);
        var repair = Read();
        Check(repair[0].AgyNeedsRelink && !verified[0].AgyNeedsRelink && repair[0].HasGoogleLogin &&
            ReferenceEquals(verified[1], repair[1]), "CLI repair changed another snapshot or removed Google login");
        Check(!System.Text.Json.JsonSerializer.Serialize(cloud).Contains(nameof(cloud.AgyNeedsRelink)),
            "Transient CLI repair state persisted");
        cloud.AgyNeedsRelink = false;
        cache.Invalidate(cloud);
        verified = Read();
        Check(!verified[0].AgyNeedsRelink && verified[0].AgyLinked, "Relink did not restore launch");
        cli.primaryUsedPercent = 90;
        cache.Invalidate(cli);
        var changed = Read();
        Check(changed[1].Quotas.Single().Used == 90 && busy[1].Quotas.Single().Used == 25 &&
            ReferenceEquals(verified[0], changed[0]), "Invalidated wrong row");
        cli.plan_type = "pro_lite";
        cli.SubscriptionUntil = DateTimeOffset.UtcNow.AddDays(5);
        var relinked = Read();
        Check(relinked[1].SubscriptionUntil == cli.SubscriptionUntil && relinked[1].Tier == ProviderPlanTier.ProLite &&
            ReferenceEquals(changed[0], relinked[0]) && ReferenceEquals(relinked, Read()),
            "A login date change without a new usage timestamp did not update its own card");
        cli.SubscriptionUntil = null;
        Check(Read()[1].SubscriptionUntil is null, "A cleared subscription stayed in the projection");
        (api[0], api[1]) = (api[1], api[0]);
        Check(Read()[2].Provider == OpenAiApi && Read()[3].Provider == GeminiApi, "Same-size reorder lost");
        codex[0] = new() { id = cli.id, name = "Replacement" };
        Check(Read()[1].DisplayName == "Replacement" && directory.Find(Codex, cli.id) == codex[0], "Replacement lost");
        var hidden = Read(true);
        Check(hidden.All(x => x.Email is null) && hidden[0].DisplayName != cloud.name &&
            hidden[1].DisplayName != codex[0].name &&
            hidden[2].DisplayName == LocalizationManager.Format("api_projects.anonymous", 1) &&
            hidden[3].DisplayName == LocalizationManager.Format("api_projects.anonymous", 2), "Identity leaked or wrong index");
        LocalizationManager.Initialize("ko");
        Check(Read(true)[2].DisplayName == LocalizationManager.Format("api_projects.anonymous", 1) &&
            !ReferenceEquals(Read(true), hidden), "Language change lost");
        Check(Read(true)[0].AgyLinked && !System.Text.Json.JsonSerializer.Serialize(cloud).Contains(nameof(cloud.AgyLinked)),
            "Display state lost on privacy change or persisted to disk");
        google[0] = new CloudAccount { id = cloud.id };
        Check(!Read()[0].AgyLinked, "Replacement inherited a stale link");
        google.Clear();
        Check(Read().Count == 3 && directory.Find(Antigravity, cloud.id) is null && Read()[0].Provider == Codex,
            "Removed account still present");
        var empty = new AccountDirectory([], []);
        Check(empty.RefreshBatch(null).Length == 0 && cache.Read(empty, false).Count == 0, "Empty list not cleared");
        var keys = new List<ApiProjectAccount>();
        foreach (var provider in new[] { OpenAiApi, GeminiApi })
            for (int i = 0; i < 2; i++)
                keys.Add(new ApiProjectAccount { Provider = provider, ProtectedCredential = "secret",
                    Snapshot = new(null, null, null, GeminiModels: ["custom-model"], OpenAiModels: ["custom-model"]),
                    OpenAiKeyFingerprint = provider == OpenAiApi ? $"private-openai-{i}" : null,
                    GeminiKeyFingerprint = provider == GeminiApi ? $"private-google-{i}" : null });
        var keyDirectory = new AccountDirectory([], [], keys);
        var keyCache = new ProviderSnapshots();
        foreach (bool anonymous in new[] { false, true })
        {
            var cards = keyCache.Read(keyDirectory, anonymous);
            Check(cards.All(card => card.ApiMetrics?.Value == "1" &&
                card.Notice?.Contains("custom-model") == !anonymous), "Model names exposed in anonymous mode");
            var admin = new ApiProjectAccount { Provider = OpenAiApi, ProjectId = "proj_test",
                Snapshot = new(null, null, 7, new() { ["custom-model"] = 7 }) };
            Check(ProviderAccountCatalog.Project(admin, 0, anonymous).Notice?.Contains("custom-model") == !anonymous,
                "Model request breakdown exposed in anonymous mode");
            Check(cards.Select(x => x.DisplayName).Distinct().Count() == 4, "Indistinguishable billing keys");
            for (int i = 0; i < cards.Count; i++)
                Check(cards[i].Email == null && cards[i].DisplayName == (anonymous
                    ? LocalizationManager.Format("api_projects.anonymous", i + 1)
                    : $"{keys[i].Provider.Label()} #{i + 1}"), "Unstable or identifying API key label");
        }
        Console.WriteLine("PASS distinct API labels, anonymous numbering and no raw key identifiers");
        Console.WriteLine("PASS directory, provider isolation, shared API indices, snapshots, reconnect, stale filter and privacy");
    }
}
