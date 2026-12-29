#if DOCUMENTATION_PREVIEW
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView
{
    internal bool IsPreviewDetailOpen => DetailDock.IsVisible;
    internal Task OpenPreviewDetailAsync()
    {
        // Keep the example above the drawer, even at a compact capture size.
        string id = Environment.GetCommandLineArgs().Contains("--guide") ? "cedar" : "orbit";
        return SelectAccountAsync(_tiles.ContainsKey((AiProvider.Codex, id))
            ? (AiProvider.Codex, id) : (AiProvider.Antigravity, "atlas"));
    }
#if WINDOWS
    // --capture --ko --default --check-cards --perf uses only the isolated fixture.
    internal async Task MeasurePreviewAsync(MainPage page)
    {
        var cards = _tiles.Values.ToArray();
        var target = _tiles[(AiProvider.Antigravity, "atlas")];
        var lines = new List<string> { "stage,tiles,trackSec,readoutSec,MBsec,Gen0,Gen2,pauseMs,privMB,handles" };
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        async Task Sample(string stage, int duration = 5000)
        {
            await Task.Delay(1100);
            var start = System.Diagnostics.Stopwatch.StartNew();
            long tracks = WorkspaceGaugeDrawable.TrackFrames, digits = WorkspaceGaugeDrawable.ReadoutFrames;
            var pause = GC.GetTotalPauseDuration();
            int young = GC.CollectionCount(0), full = GC.CollectionCount(2);
            long bytes = GC.GetTotalAllocatedBytes(true);
            await Task.Delay(duration);
            double s = start.Elapsed.TotalSeconds;
            double rate = (GC.GetTotalAllocatedBytes(true) - bytes) / 1e6 / s;
            double a = (WorkspaceGaugeDrawable.TrackFrames - tracks) / s;
            double b = (WorkspaceGaugeDrawable.ReadoutFrames - digits) / s;
            process.Refresh();
            lines.Add(FormattableString.Invariant($"{stage},{cards.Length},{a:F1},{b:F1},{rate:F3},{GC.CollectionCount(0)-young},{GC.CollectionCount(2)-full},{(GC.GetTotalPauseDuration()-pause).TotalMilliseconds:F1},{process.PrivateMemorySize64/1e6:F2},{process.HandleCount}"));
        }
        await Sample("normal", 9000);
        target.SetPreviewHover(true);
        await Sample("hover");
        target.SetPreviewHover(false);
        for (int i = 0; i < cards.Length; i++) cards[i].UpdateRefreshState(i < 2, i >= 2, false);
        await Sample("refresh");
        if (Environment.GetCommandLineArgs().Contains("--perf-mist"))
        {
            // Isolate the native loops from the gauge and one-off spread animation.
            _resetCueTimer.Stop();
            foreach (var card in cards) _clock?.Remove(card);
            foreach (bool enabled in new[] { false, true, true, false })
            {
                foreach (var card in cards) card.SetPreviewFlow(enabled);
                await Sample(enabled ? "flow-on" : "flow-off", 3500);
            }
            _resetCueTimer.Start();
        }
        foreach (var card in cards) card.UpdateRefreshState(false, false, false);
        await Sample("after");
        page.CurrentTab = "Settings";
        await Sample("settings");
        page.CurrentTab = "Workspace";
        await Sample("normal2");
        SetWindowHidden(true);
        await Sample("hidden");
        await File.WriteAllLinesAsync(Path.Combine(AppDataPaths.UserDataDirectory, "perf.csv"), lines);
    }

    internal async Task CaptureRefreshPreviewAsync(Microsoft.UI.Xaml.FrameworkElement root)
    {
        var cards = _tiles.Values.OrderBy(t => t.Y).ThenBy(t => t.X).ToArray();
        foreach (var card in cards) card.UpdateRefreshState(false, true, false);
        await Task.Delay(280);
        foreach (var card in cards.Take(2)) card.UpdateRefreshState(true, false, false);
        await Task.Delay(620);
        await DocumentationPreview.CaptureAsync(root, "Batch");
        await Task.Delay(360);
        await DocumentationPreview.CaptureAsync(root, "BatchNext");
        foreach (var card in cards) card.UpdateRefreshState(false, false, false, canceled: true);
    }

    private static void CheckReadoutSchedule()
    {
        var frame = new WorkspaceGaugeDrawable { Meters = [default] };
        frame.Marks[0] = new RefillMark(.3f, .089f, .5f, true, "5m", RefillCue.For(TimeSpan.FromMinutes(5)));
        frame.GlowPhases[0] = .5;
        if (frame.Advance(1, int.MaxValue) < 3000 || frame.RedrawTrack || frame.RedrawReadout)
            throw new InvalidOperationException("Invisible trail requested a frame.");
        frame.Meters = [default, default];
        frame.Marks[1] = frame.Marks[0] with { Strength = .85f };
        frame.GlowPhases[1] = .5;
        frame.Advance(1.06, 60);
        if (!frame.RedrawTrack || frame.RedrawReadout)
            throw new InvalidOperationException("Drift repainted idle digits.");
        frame.GlowPhases[0] = .01;
        frame.Advance(1.1, 60);
        if (!frame.RedrawReadout) throw new InvalidOperationException("Missing burst.");
        frame.Advance(2.2, 60);
        if (!frame.RedrawReadout) throw new InvalidOperationException("Burst failed to clear.");
        frame.Advance(2.26, 60);
        if (frame.RedrawReadout) throw new InvalidOperationException("Burst did not sleep.");
    }

    private async Task CheckAnimationTickerAsync()
    {
        var manager = Handler!.MauiContext!.Services.GetRequiredService<Microsoft.Maui.Animations.IAnimationManager>();
        if (manager.Ticker is not PlatformImplementations.WindowAnimationTicker)
            throw new InvalidOperationException("Unexpected Windows animation ticker.");

        using var ticker = new PlatformImplementations.WindowAnimationTicker();
        int ticks = 0, frames = 0;
        ticker.Fire = () => ticks++;
        void CountFrame(object? sender, object e) => frames++;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += CountFrame;
        try
        {
            for (int i = 0; i < 1000; i++) ticker.Start();
            await Task.Delay(350);
            if (!ticker.IsRunning || frames == 0 || ticks != frames)
                throw new InvalidOperationException($"Duplicate rendering callbacks: {ticks} ticks, {frames} frames.");
            ticker.Stop();
            ticker.Stop();
            int stopped = ticks;
            await Task.Delay(100);
            if (ticker.IsRunning || ticks != stopped)
                throw new InvalidOperationException("Rendering continued after stop.");
            ticker.Start();
            await Task.Delay(150);
            if (ticks == stopped) throw new InvalidOperationException("Ticker did not restart.");
        }
        finally
        {
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= CountFrame;
        }
    }

    private void CheckQuotaPolicyAndResetSort()
    {
        var now = DateTimeOffset.UtcNow;
        var first = new ProviderQuota("primary", 10, 100, now.AddMinutes(1));
        var second = first with { ResetsAt = now.AddMinutes(2) };
        var accounts = new ProviderAccount[]
        {
            new(AiProvider.Codex, "a", "A", false, null, [first]),
            new(AiProvider.Codex, "b", "B", false, null, [second])
        };
        var noon = new DateTimeOffset(DateTime.Today.AddHours(12));
        var paid = accounts[0] with { Tier = ProviderPlanTier.Plus, SubscriptionUntil = noon.AddHours(1) };
        if (SubscriptionDisplay.For(paid, noon)?.Badge != "D-Day" ||
            SubscriptionDisplay.For(paid, noon.AddDays(-3))?.Badge != "D-3" ||
            SubscriptionDisplay.For(paid, noon.AddHours(1)) != null ||
            SubscriptionDisplay.For(paid with { Tier = ProviderPlanTier.Free }, noon) != null ||
            SubscriptionDisplay.For(paid with { SubscriptionUntil = null }, noon) != null)
            throw new InvalidOperationException("Subscription countdown boundary failed.");
        var week = first with { Used = 100, WindowDurationSeconds = QuotaWindows.WeeklyWindow };
        var shortWindow = second with { WindowDurationSeconds = QuotaWindows.FiveHourWindow };
        if (!QuotaPolicy.IsAccountExhausted(accounts[0], [shortWindow, week]) ||
            QuotaPolicy.IsAccountExhausted(accounts[0], [shortWindow with { Used = 100 }, week with { Used = 30 }]) ||
            QuotaPolicy.IsAccountExhausted(accounts[0], []) || !QuotaPolicy.HasLowQuota([first with { Used = 80 }]))
            throw new InvalidOperationException("Weekly and short-window priority diverged.");
        var gemini = accounts[0] with { Provider = AiProvider.Antigravity, Quotas =
            [shortWindow with { Scope = "gemini" }, week with { Scope = "non_gemini" }] };
        if (QuotaPolicy.IsAccountExhausted(gemini, ProviderQuotaSummary.OverviewQuotas(gemini)))
            throw new InvalidOperationException("External quota changed Gemini priority.");
        _sortIndex = 3;
        _viewModel.UpdateOverview(accounts, false);
        if (_viewModel.VisibleRows("", now)[0].Account.Id != "a" || _viewModel.NextSortAt != first.ResetsAt ||
            _viewModel.VisibleRows("", now.AddMinutes(1))[0].Account.Id != "b" || _viewModel.NextSortAt != second.ResetsAt)
            throw new InvalidOperationException("Reset sort did not advance at its deadline.");
        _sortIndex = 0;
        _viewModel.UpdateOverview(DocumentationPreview.Accounts, false);
        RenderTiles();
    }

    private static void CheckSnapshotReuse()
    {
        var cache = new ProviderSnapshots();
        Models.CloudAccount[] google = [new()];
        Models.CodexAccount[] codex = [new()];
        ApiProjectAccount[] api = [new() { Provider = AiProvider.OpenAiApi, ProjectId = "demo" }];
        var directory = new AccountDirectory(google, codex, api);
        var original = cache.Read(directory, false);
        if (!ReferenceEquals(original, cache.Read(directory, false)))
            throw new InvalidOperationException("An unchanged snapshot was recreated.");
        codex[0].IsRefreshing = true;
        var running = cache.Read(directory, false);
        if (!running[1].IsRefreshing || original[1].IsRefreshing || !ReferenceEquals(original[1].Quotas, running[1].Quotas))
            throw new InvalidOperationException("Refresh state changed cached quotas.");
        cache.Invalidate(codex[0]);
        var updated = cache.Read(directory, false);
        if (ReferenceEquals(updated[1], running[1]) || !ReferenceEquals(updated[0], original[0]) ||
            !ReferenceEquals(updated[2], original[2]))
            throw new InvalidOperationException("The wrong snapshot was invalidated.");
        api[0] = new() { Provider = AiProvider.OpenAiApi, ProjectId = "replacement" };
        if (cache.Read(directory, false)[2].DisplayName != "replacement" ||
            cache.Read(directory, true)[2].Email != null)
            throw new InvalidOperationException("API identity or privacy change lost.");
    }

    internal async Task CheckPreviewCardsAsync(Microsoft.UI.Xaml.FrameworkElement root)
    {
        if (!_tiles.TryGetValue((AiProvider.Antigravity, "atlas"), out var tile))
            throw new InvalidOperationException("Preview cards did not load.");
        if (Grid.GetRow(ToolbarButtons) != 0 || AccountScroll.Width - AccountSections.Padding.HorizontalThickness < 4 * CardMetrics.PitchX)
            throw new InvalidOperationException("Preview lost its one-line toolbar or four-column layout.");
        if (Environment.GetCommandLineArgs().Contains("--check-plans"))
            foreach (var card in _tiles.Values)
                card.CheckPlanBounds();
        CheckReadoutSchedule();
        if (Environment.GetCommandLineArgs().Contains("--check-glow"))
            await tile.CaptureGlowAsync();
        SetWindowHidden(true);
        if (_resetCueTimer.IsRunning || _clock?.IsRunning == true) throw new InvalidOperationException("Hidden timer still running.");
        SetWindowHidden(false);
        if (!_resetCueTimer.IsRunning) throw new InvalidOperationException("Visible timer not resumed.");
        await CheckAnimationTickerAsync();
        CheckSnapshotReuse();
        CheckQuotaPolicyAndResetSort();
        var bounds = (Header.Bounds, ToolbarButtons.Bounds, AccountScroll.Bounds, tile.Bounds);
        (Rect, Rect, Rect, Rect) ToolbarBounds() =>
            (SearchField.Bounds, ViewOptionsButton.Bounds, RefreshAllButton.Bounds, AccountMenuButton.Bounds);
        var toolbar = ToolbarBounds();
        OpenCardMenu((AiProvider.Antigravity, "atlas"), new Point(WorkspaceViewport.Width - 1, WorkspaceViewport.Height - 1));
        await Task.Delay(300);
        if (!CardMenuOverlay.IsVisible || CardMenuDelete.Height < 28 || CardMenuDelete.Y <= CardMenuRefresh.Y ||
            CardMenu.Bounds.Right > WorkspaceViewport.Width || CardMenu.Bounds.Bottom > WorkspaceViewport.Height ||
            toolbar != ToolbarBounds() || bounds != (Header.Bounds, ToolbarButtons.Bounds, AccountScroll.Bounds, tile.Bounds))
            throw new InvalidOperationException("Card menu clipped or moved workspace controls.");
        await DocumentationPreview.CaptureAsync(root, "CardMenu");
        DismissCardMenu(restoreFocus: false);
        tile.SetPreviewHover(true);
        await Task.Delay(220);
        await DocumentationPreview.CaptureAsync(root, "Hover");
        tile.SetPreviewHover(false);
        tile.UpdateRefreshState(true, false, false);
        try
        {
            foreach (bool enabled in new[] { false, true, false, true })
            {
                CardMotion.PreviewMotion = enabled;
                ApplyMotionPreference();
                if (_clock?.IsRunning != enabled)
                    throw new InvalidOperationException("Motion toggle left the gauge clock in the wrong state.");
            }
        }
        finally
        {
            CardMotion.PreviewMotion = null;
            ApplyMotionPreference();
        }
        SetRefreshBusy(true);
        SetOffline(true);
        await Task.Delay(120);
        if (RefreshBusy.IsRunning || RefreshAllButton.IsEnabled || toolbar != ToolbarBounds() ||
            bounds != (Header.Bounds, ToolbarButtons.Bounds, AccountScroll.Bounds, tile.Bounds))
            throw new InvalidOperationException("Offline mode moved controls or left refresh active.");
        SetOffline(false);
        await Task.Delay(250);
        if (CardMotion.Enabled && _clock?.IsRunning != true)
            throw new InvalidOperationException("Animated cards did not resume after restore.");
        await DocumentationPreview.CaptureAsync(root, "Refreshing");
        if (toolbar != ToolbarBounds() || bounds != (Header.Bounds, ToolbarButtons.Bounds, AccountScroll.Bounds, tile.Bounds))
            throw new InvalidOperationException("Refresh moved workspace controls.");
        if (Environment.GetCommandLineArgs().Contains("--check-mist"))
            await tile.CheckMistAsync();
        SetRefreshBusy(false);
        tile.UpdateRefreshState(false, false, false);
        await Task.Delay(200);
        await DocumentationPreview.CaptureAsync(root, "Complete");
        await Task.Delay(500);
        if (bounds != (Header.Bounds, ToolbarButtons.Bounds, AccountScroll.Bounds, tile.Bounds))
            throw new InvalidOperationException("Refresh completion moved workspace controls.");
        double bottom = AccountScroll.ContentSize.Height - AccountScroll.Height;
        if (bottom <= 0) throw new InvalidOperationException("Preview needs enough rows to test scrolling.");
        await AccountScroll.ScrollToAsync(0, bottom, false);
        await Task.Delay(450);
        await DocumentationPreview.CaptureAsync(root, "Scrolled");
        await AccountScroll.ScrollToAsync(0, 0, false);
        await Task.Delay(450);
        _groupByProvider = false;
        RefreshFilters();
        await Task.Delay(450);
        await DocumentationPreview.CaptureAsync(root, "Ungrouped");
        OnViewOptionsClicked(ViewOptionsButton, EventArgs.Empty);
        await Task.Delay(300);
        var popup = ViewOptionsPopup.Bounds;
        OnResetViewClicked(ResetViewButton, EventArgs.Empty);
        await Task.Delay(300);
        await DocumentationPreview.CaptureAsync(root, "Options");
        if (!_viewOptionsOpen || popup != ViewOptionsPopup.Bounds || toolbar != ToolbarBounds())
            throw new InvalidOperationException("Reset moved view options.");
        DismissViewOptions(false);
        await Task.Delay(200);
        AccountSearch.Focus();
        AccountSearch.Text = "A";
        AccountSearch.Text = "Atl";
        AccountSearch.Text = "Atlas";
        if (_appliedSearch.Length != 0 || !_searchTimer.IsRunning)
            throw new InvalidOperationException("Search was not debounced.");
        await Task.Delay(350);
        await DocumentationPreview.CaptureAsync(root, "Search");
        if (_tiles.Count != 1 || !_tiles.ContainsKey((AiProvider.Antigravity, "atlas")) || toolbar != ToolbarBounds())
            throw new InvalidOperationException("Search changed toolbar bounds or returned unexpected cards.");
        AccountSearch.Text = "Private search";
        UpdateOverview(DocumentationPreview.Accounts, true);
        if (!string.IsNullOrEmpty(AccountSearch.Text) || ClearSearch.IsVisible || _searchTimer.IsRunning || _appliedSearch != "")
            throw new InvalidOperationException("Privacy mode retained a search.");
        UpdateOverview(DocumentationPreview.Accounts, false);
        AccountSearch.Unfocus();
        await Task.Delay(450);
        foreach (var (provider, id) in new[] { (AiProvider.Antigravity, "atlas"), (AiProvider.GeminiApi, "prism") })
        {
            await SelectAccountAsync((provider, id));
            await Task.Delay(650);
            await DocumentationPreview.CaptureAsync(root, $"{provider}-Detail");
        }
    }
#endif
}
#endif
