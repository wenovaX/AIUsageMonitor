#if MAC_PERSONAL || WINDOWS_PROJECTS
using System.Text.Json;
using AIUsageMonitor.Services;

internal static class CodexConversationTests
{
    private static readonly Guid Older = Guid.Parse("f49ba135-b144-4022-b1ae-cad305fe1c4f");
    private static readonly Guid Newer = Guid.Parse("81037c37-a5a2-4edd-996e-410f1288e585");

    internal static object Reply(JsonElement request)
    {
        string folder = Path.Combine(Directory.GetCurrentDirectory(), "test project");
        var args = request.GetProperty("params");
        var thread = new
        {
            id = Older, source = "cli", cwd = folder, updatedAt = 1700000000L,
            status = new { type = "notLoaded" }, ephemeral = false, parentThreadId = (Guid?)null,
            preview = "private-message", name = "private-title"
        };
        switch (request.GetProperty("method").GetString())
        {
            case "thread/list":
                if (!Path.IsPathFullyQualified(args.GetProperty("cwd").GetString()!) ||
                    args.GetProperty("sourceKinds").EnumerateArray().Single().GetString() != "cli" ||
                    args.GetProperty("archived").GetBoolean() || !args.GetProperty("useStateDbOnly").GetBoolean() ||
                    args.GetProperty("limit").GetInt32() is < 1 or > 100)
                    throw new Exception("Missing thread scope.");
                if (args.TryGetProperty("cursor", out var cursor))
                {
                    if (!cursor.ValueEquals("next")) throw new Exception("Wrong thread cursor.");
                    return new { data = new[] { thread with { id = Newer, updatedAt = 1700000001L }, thread } };
                }
                return new
                {
                    data = new[]
                    {
                        thread,
                        thread with { id = Guid.NewGuid(), cwd = folder + "-other" },
                        thread with { id = Guid.NewGuid(), source = "vscode" },
                        thread with { id = Guid.NewGuid(), parentThreadId = Older },
                        thread with { id = Guid.NewGuid(), ephemeral = true },
                        thread with { id = Guid.NewGuid(), updatedAt = long.MaxValue },
                        thread with { id = Guid.NewGuid(), status = new { type = "active" } }
                    },
                    nextCursor = "next"
                };
            case "thread/read":
                if (args.GetProperty("includeTurns").GetBoolean()) throw new Exception("Loaded history.");
                var selected = args.GetProperty("threadId").GetGuid();
                File.WriteAllText("last-read", selected.ToString());
                // Simulate metadata changing between listing and archiving.
                return new { thread = thread with { id = selected, cwd = selected == Older ? folder + "-other" : folder,
                    updatedAt = selected == Newer ? 1700000001L : 1700000000L } };
            case "thread/archive":
                File.AppendAllText("archived", args.GetProperty("threadId").GetString());
                return new { };
            default: throw new Exception("Unexpected thread command.");
        }
    }

    internal static async Task RunAsync(CodexCliService cli, Guid profile, string email)
    {
        var home = LocalAppData.ProfileDirectory(profile);
        var folder = Directory.CreateDirectory(Path.Combine(home, "test project")).FullName;
        var archived = Path.Combine(home, "archived");
        var read = Path.Combine(home, "last-read");
        var rows = await cli.ListTerminalConversationsAsync(profile, email, folder, default);
        if (!rows.Select(row => row.Id).SequenceEqual([Newer, Older]) ||
            rows[0].UpdatedAt.ToUnixTimeSeconds() != 1700000001L || rows.Any(row => row.ToString().Contains("private")))
            throw new Exception("Conversation scope, dates, order or privacy failed.");
        foreach (var (identity, path, selected) in new[] { ("wrong@example.invalid", folder, rows[0]), (email, home, rows[0]),
            (email, folder, rows[0] with { Id = Guid.NewGuid() }),
            (email, folder, rows[0] with { UpdatedAt = rows[0].UpdatedAt.AddSeconds(-1) }), (email, folder, rows[1]) })
        {
            try
            {
                await cli.ArchiveTerminalConversationAsync(profile, identity, path, selected, default);
                throw new Exception("Archived a mismatched thread.");
            }
            catch (CodexCliException) { }
        }
        if (File.Exists(archived) || File.ReadAllText(read) != Older.ToString())
            throw new Exception("Archive missed the fresh metadata check.");
        await cli.ArchiveTerminalConversationAsync(profile, email, folder, rows[0], default);
        if (File.ReadAllText(archived) != Newer.ToString() || File.ReadAllText(read) != Newer.ToString() ||
            File.ReadAllText(Path.Combine(home, "auth.json")) != "original")
            throw new Exception("Archive selected the wrong thread or changed login.");
        Console.WriteLine("PASS Codex thread listing, exact account/folder, stale archive rejection and metadata-only scope");
    }
}
#endif
