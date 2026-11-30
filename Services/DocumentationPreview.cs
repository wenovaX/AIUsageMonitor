namespace AIUsageMonitor.Services;

internal static class DocumentationPreview
{
#if DOCUMENTATION_PREVIEW
    public static bool Enabled => true;
    public static IReadOnlyList<ProviderAccount> Accounts { get; } = CreateAccounts();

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

        ProviderAccount Antigravity(string id, string name, string plan, int gemini, int other) =>
            new(AiProvider.Antigravity, id, name, false, now.LocalDateTime,
                [new("gemini", gemini, 100, QuotaUnit.Percent, now.AddHours(2)),
                 new("non_gemini", other, 100, QuotaUnit.Percent, now.AddHours(4))],
                Email: $"{id}@example.com", PlanDisplay: plan, Tier: ProviderPlans.Classify(AiProvider.Antigravity, plan));

        ProviderAccount Codex(string id, string name, string plan, int shortUsed, int weeklyUsed, int resetHours) =>
            new(AiProvider.Codex, id, name, false, now.LocalDateTime,
                [new("primary", shortUsed, 100, QuotaUnit.Percent, now.AddMinutes(42), Label: "5h"),
                 new("secondary", weeklyUsed, 100, QuotaUnit.Percent, now.AddHours(resetHours), Label: "Weekly")],
                Email: $"{id}@example.com", CreditsDisplay: "$0.00", PlanDisplay: plan,
                Tier: ProviderPlans.Classify(AiProvider.Codex, plan));

        ProviderAccount Cursor(string id, string name, int used, int context) =>
            new(AiProvider.Cursor, id, name, false, now.LocalDateTime,
                [new("monthly", used, 500, QuotaUnit.Requests, now.AddDays(8))],
                Context: new("Demo Composer", context, now.AddDays(8), false),
                Email: $"{id}@example.com", PlanDisplay: "Monthly");

        return
        [
            Antigravity("atlas", "Atlas", "Starter", 18, 39),
            Antigravity("ember", "Ember", "Pro", 43, 16),
            Antigravity("juniper", "Juniper", "Ultra", 28, 31),
            Antigravity("sable", "Sable", "Pro", 9, 55),
            Codex("cedar", "Cedar", "Plus", 22, 46, 43),
            Codex("kite", "Kite", "Plus", 100, 36, 37),
            Codex("orbit", "Orbit", "Pro", 38, 72, 50),
            Codex("tide", "Tide", "Plus", 56, 100, 31),
            Cursor("lumen", "Lumen", 148, 38),
            Cursor("moss", "Moss", 259, 56),
            Cursor("vale", "Vale", 105, 22)
        ];
    }
#else
    public static bool Enabled => false;
    public static IReadOnlyList<ProviderAccount> Accounts => [];
#endif
}
