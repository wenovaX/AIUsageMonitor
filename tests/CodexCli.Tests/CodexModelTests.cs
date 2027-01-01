#if MAC_PERSONAL || WINDOWS_PROJECTS
using System.Text.Json;
using AIUsageMonitor.Services;

internal static class CodexModelTests
{
    internal static object Reply(JsonElement parameters)
    {
        if (parameters.GetProperty("includeHidden").GetBoolean() ||
            parameters.GetProperty("limit").GetInt32() is < 1 or > 100)
            throw new Exception("Unbounded or hidden model request.");
        File.AppendAllText("model-pages", "+");
        if (!parameters.TryGetProperty("cursor", out var cursor))
            return new
            {
                data = new object[]
                {
                    new { id = "picker-id", model = "test-one", inputModalities = new[] { "text", "image" } },
                    new { model = "hidden", hidden = true },
                    new { model = "image-only", inputModalities = new[] { "image" } },
                    new { model = "--unexpected-option" },
                    new { model = "test\nvalue" },
                    new { model = "test-one" }
                },
                nextCursor = "page-two"
            };
        if (!cursor.ValueEquals("page-two")) throw new Exception("Wrong cursor.");
        return new { data = new[] { new { id = "test-two", hidden = false } }, nextCursor = "page-two" };
    }

    internal static async Task RunAsync(CodexCliService cli, Guid profile, string email)
    {
        var home = LocalAppData.ProfileDirectory(profile);
        var pages = Path.Combine(home, "model-pages");
        try
        {
            await cli.ListTerminalModelsAsync(profile, "wrong@example.invalid", default);
            throw new Exception("Listed models under a mismatched login.");
        }
        catch (CodexCliAuthenticationException) { }
        try
        {
            await cli.ListTerminalModelsAsync(profile, email, new CancellationToken(true));
            throw new Exception("Canceled model request was accepted.");
        }
        catch (OperationCanceledException) { }
        if (File.Exists(pages)) throw new Exception("Queried a rejected profile.");
        var models = await cli.ListTerminalModelsAsync(profile, email, default);
        if (!models.SequenceEqual(["test-one", "test-two"]) || File.ReadAllText(pages) != "++" ||
            File.ReadAllText(Path.Combine(home, "auth.json")) != "original")
            throw new Exception("Visible models, bounded pagination or login preservation failed.");
        Console.WriteLine("PASS profile-scoped model/list, visibility, pagination, cancellation and identity");
    }
}
#endif
