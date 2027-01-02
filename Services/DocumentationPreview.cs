using AIUsageMonitor.Localization;

namespace AIUsageMonitor.Services;

internal static class DocumentationPreview
{
#if DOCUMENTATION_PREVIEW
    public static bool Enabled => true;
    private static readonly Lazy<IReadOnlyList<ProviderAccount>> Samples = new(CreateAccounts);
    public static IReadOnlyList<ProviderAccount> Accounts => Samples.Value;

#if WINDOWS
    internal static async Task CaptureAsync(Microsoft.UI.Xaml.FrameworkElement root, string name)
    {
        try
        {
            // Render the real preview tree at twice its layout size for readable documentation.
            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
            await bitmap.RenderAsync(root, (int)Math.Ceiling(root.ActualWidth * 2), (int)Math.Ceiling(root.ActualHeight * 2));
            var buffer = await bitmap.GetPixelsAsync();
            using var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer);
            var pixels = new byte[checked((int)buffer.Length)];
            reader.ReadBytes(pixels);
            var folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(AppDataPaths.UserDataDirectory);
            var file = await folder.CreateFileAsync(name + ".png", Windows.Storage.CreationCollisionOption.ReplaceExisting);
            using var stream = await file.OpenAsync(Windows.Storage.FileAccessMode.ReadWrite);
            var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
            await encoder.FlushAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Could not capture the documentation preview", ex);
        }
    }
#endif

    private static IReadOnlyList<ProviderAccount> CreateAccounts()
    {
        var now = DateTimeOffset.Now;
        bool checkPlans = Environment.GetCommandLineArgs().Contains("--check-plans");

        ProviderAccount Antigravity(string id, string name, string plan, int shortUsed, int weeklyUsed,
            int resetMinutes = 120, int weeklyDays = 4) =>
            new(AiProvider.Antigravity, id, name, false, now.LocalDateTime,
                [new("gemini", shortUsed, 100, now.AddMinutes(resetMinutes), WindowDurationSeconds: QuotaWindows.FiveHourWindow),
                 new("gemini", weeklyUsed, 100, now.AddDays(weeklyDays), WindowDurationSeconds: QuotaWindows.WeeklyWindow),
                 new("non_gemini", 36, 100, now.AddHours(4), RequiresCredits: true)],
                Email: $"{id}@example.com", CreditsDisplay: "240.00", PlanDisplay: ProviderPlans.Resolve(AiProvider.Antigravity, plan).Display, Tier: ProviderPlans.Classify(AiProvider.Antigravity, plan));

        ProviderAccount Codex(string id, string name, string plan, int shortUsed, int weeklyUsed, int resetHours,
            int resetMinutes = 42) =>
            new(AiProvider.Codex, id, name, false, now.LocalDateTime,
                [new("primary", shortUsed, 100, now.AddMinutes(resetMinutes), Label: "5h", WindowDurationSeconds: QuotaWindows.FiveHourWindow),
                 new("secondary", weeklyUsed, 100, now.AddHours(resetHours), Label: LocalizationManager.Text("codex.weekly"), WindowDurationSeconds: QuotaWindows.WeeklyWindow)],
                Email: $"{id}@example.com", CreditsDisplay: "$0.00", PlanDisplay: ProviderPlans.Resolve(AiProvider.Codex, plan).Display,
                Tier: ProviderPlans.Classify(AiProvider.Codex, plan),
                SubscriptionUntil: id switch { "orbit" => now.AddDays(3), "cedar" => now.AddDays(18), "rio" => checkPlans ? now.AddDays(365) : now.AddDays(6),
                    "scroll14" when checkPlans => now.AddMinutes(1), _ => null })
                { CanReauthenticateCodex = true };

        // Mixed single, double and disabled windows for desktop layout comparisons.
        if (Environment.GetCommandLineArgs().Contains("--reference"))
        {
            ProviderQuota Meter(int days, double hours, int left, string scope = "primary") =>
                new(scope, 100 - left, 100, now.AddHours(hours),
                    WindowDurationSeconds: days == 0 ? QuotaWindows.FiveHourWindow : days * 86400);
            ProviderAccount Google(int n, double hours, bool pro = false) =>
                Antigravity(n == 1 ? "atlas" : $"demo{n}", $"Account {n}", pro ? "Pro" : "Free", 0, 100) with
                {
                    Quotas = pro ? [new("gemini", 0, 0, null,
                        WindowDurationSeconds: QuotaWindows.FiveHourWindow, Disabled: true), Meter(7, hours, 0, "gemini")]
                        : [Meter(7, hours, 0, "gemini")]
                };
            ProviderAccount OpenAI(int n, string plan, params ProviderQuota[] windows) =>
                Codex($"demo{n}", $"사용자 {n}", plan, 0, 0, 1) with { Quotas = windows };
            return
            [
                Google(1, 84, true), Google(2, 88), Google(3, 16.95), Google(4, 91),
                OpenAI(1, "Plus", Meter(0, 2.53, 0), Meter(7, 144, 26, "secondary")),
                OpenAI(2, "Plus", Meter(0, 3.98, 30), Meter(7, 132, 28, "secondary")),
                OpenAI(5, "Free", Meter(30, 637, 98)), OpenAI(7, "Pro Lite", Meter(7, 124, 44)),
                OpenAI(3, "Free", Meter(30, 131, 0)), OpenAI(4, "Free", Meter(30, 206, 0)),
                OpenAI(6, "Free", Meter(30, 192, 0))
            ];
        }

        // Keep the scroll regression test independent of the number of demo services.
        bool checkCards = Environment.GetCommandLineArgs().Contains("--check-cards");
        bool guide = !checkCards && Environment.GetCommandLineArgs().Contains("--guide");
        string[] samples = ["Free", "Go", "Plus", "Pro Lite", "Pro", "Pro Max", "Team", "Business", "Enterprise", "Edu"];
        return
        [
            Antigravity("atlas", "Atlas", "Pro", 18, 39),
            Antigravity("ember", "Ember", "Ultra", 64, 16, 37, 6),
            Antigravity("juniper", "Juniper", "Pro", 28, 81, 195, 1),
            Antigravity("sable", "Sable", "Pro", 45, 32, 86, 3),
            Antigravity("luna", "Luna", "Pro", 100, 47, 16, 2),
            .. guide ? new[]
            {
                Antigravity("sky", "Sky", "Starter", 0, 23) with
                {
                    Quotas = [new("gemini", 23, 100, now.AddDays(2), WindowDurationSeconds: QuotaWindows.WeeklyWindow)]
                },
                Antigravity("fern", "Fern", "Pro", 6, 34, 255, 5)
            } : Array.Empty<ProviderAccount>(),
            new(AiProvider.GeminiApi, "prism", "Prism", false, now.LocalDateTime, [],
                ApiMetrics: new(LocalizationManager.Text("api_projects.listed_models"), "42",
                    LocalizationManager.Text("api_projects.updated"), now.ToString("g"))),
            Codex("cedar", "Cedar", "Plus", 22, 46, 43),
            Codex("kite", "Kite", "Plus", 100, 36, 37, 24),
            Codex("rio", "Rio", checkPlans || guide ? "Pro Max" : "Pro", 48, 14, 84, 130),
            .. guide ? new[]
            {
                Codex("echo", "Echo", "Pro Lite", 34, 42, 96, 180),
                Codex("iris", "Iris", "Free", 0, 35, 120) with
                {
                    Quotas = [new("primary", 35, 100, now.AddDays(5), WindowDurationSeconds: 30 * 86400)]
                }
            } : Array.Empty<ProviderAccount>(),
            new(AiProvider.OpenAiApi, "nova", "Nova", false, now.LocalDateTime, [],
                ApiMetrics: new(LocalizationManager.Text("api_projects.month_cost"),
                    checkCards ? "12,345.67 USD" : "8.42 USD",
                    LocalizationManager.Text("api_projects.month_requests"), "1,240",
                    LocalizationManager.Text("api_projects.card_month_cost"))),
            Codex("orbit", "Orbit", "Pro", 38, 72, 50, 97),
            Codex("tide", "Tide", "Plus", 56, 100, 31, 228),
            .. Enumerable.Range(1, checkCards ? 18 : 0)
                .Select(i => checkPlans
                    ? Codex($"scroll{i}", $"Sample {i}", samples[(i - 1) % samples.Length], 21, 37, 72)
                    : Codex($"scroll{i}", $"Sample {i}", "Plus", i * 8, i * 5, 72))
        ];
    }
#else
    public static bool Enabled => false;
    public static IReadOnlyList<ProviderAccount> Accounts => [];
#endif
}
