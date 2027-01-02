#if DOCUMENTATION_PREVIEW
using AIUsageMonitor.Services;
using AIUsageMonitor.Localization;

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
    internal async Task CheckCodexMenuAsync(Microsoft.UI.Xaml.FrameworkElement root)
    {
        if (!AllowsWorkspaceShortcut(RefreshSource.F5) || AliasInput.IsFocused)
            throw new InvalidOperationException("Workspace shortcut fixture is not ready.");
        _editingAlias = true;
        try
        {
            if (AllowsWorkspaceShortcut(RefreshSource.F5) || AllowsWorkspaceShortcut(RefreshSource.Shortcut))
                throw new InvalidOperationException("An alias edit accepted a shortcut before focus.");
        }
        finally { _editingAlias = false; }

        var layout = (Header.Bounds, ToolbarButtons.Bounds, AccountScroll.Bounds);
        var corner = new Point(WorkspaceViewport.Width - 1, WorkspaceViewport.Height - 1);
        var codex = DocumentationPreview.Accounts.First(row => row.Provider == AiProvider.Codex);
        OpenCardMenu(Key(codex), corner);
        await Task.Delay(300);
        if (!CardMenuOverlay.IsVisible || CardMenuOverlay.InputTransparent || _cardMenuAccount != Key(codex) ||
            !CardMenuCodex.IsVisible || CardMenuAgy.IsVisible || CardMenuCodex.Height < 28 ||
            CardMenuCodex.Text != LocalizationManager.Text("workspace.codex_relogin") ||
            CardMenuRefresh.Height < 28 || CardMenuDelete.Height < 28 ||
            CardMenu.Bounds.Right > WorkspaceViewport.Width || CardMenu.Bounds.Bottom > WorkspaceViewport.Height ||
            layout != (Header.Bounds, ToolbarButtons.Bounds, AccountScroll.Bounds))
            throw new InvalidOperationException("Codex sign-in menu clipped or displaced controls.");
        await DocumentationPreview.CaptureAsync(root, "Codex-Menu");
        var originalHeight = CardMenu.HeightRequest;
        bool originalPrivacy = _viewModel.IsAnonymous;
        var source = new Models.CodexAccount { id = codex.Id, name = "Example", email = "fixture@example.invalid" };
        void ShowSource(bool anonymous)
        {
            var card = ProviderAccountCatalog.Project(source, 0, anonymous);
            UpdateOverview(DocumentationPreview.Accounts.Select(row => Key(row) == Key(codex) ? card : row).ToArray(), anonymous);
        }
        ShowSource(true);
        if (_viewModel.Find(codex.Provider, codex.Id) is not { Email: null, CanReauthenticateCodex: true } ||
            _cardMenuAccount != Key(codex) || !CardMenuCodex.IsVisible || CardMenu.HeightRequest != originalHeight)
            throw new InvalidOperationException("Anonymous mode exposed an email or hid a valid login action.");

        source.email = " ";
        ShowSource(true);
        if (_cardMenuAccount != null)
            throw new InvalidOperationException("An invalidated login action stayed open.");
        await Task.Delay(250);
        OpenCardMenu(Key(codex), corner);
        await Task.Delay(250);
        if (_cardMenuAccount != Key(codex) || CardMenuCodex.IsVisible || !CardMenuOverlay.IsVisible ||
            CardMenu.HeightRequest != originalHeight - CardMenuCodex.HeightRequest - CardMenuCodex.Margin.VerticalThickness ||
            CardMenuRefresh.Height < 28 || CardMenuDelete.Height < 28 ||
            layout != (Header.Bounds, ToolbarButtons.Bounds, AccountScroll.Bounds))
            throw new InvalidOperationException("A blank email left a login action or reserved its menu row.");
        source.email = "fixture@example.invalid";
        source.HasCredentialConflict = true;
        ShowSource(false);
        OpenCardMenu(Key(codex), corner);
        if (_cardMenuAccount != null) throw new InvalidOperationException("Credential conflict allowed a card menu.");
        UpdateOverview(DocumentationPreview.Accounts, originalPrivacy);

        foreach (var row in DocumentationPreview.Accounts.DistinctBy(row => row.Provider))
        {
            if (row.Provider == AiProvider.Codex) continue;
            OpenCardMenu(Key(row), corner);
            if (_cardMenuAccount != Key(row) || CardMenuCodex.IsVisible)
                throw new InvalidOperationException("Codex sign-in menu leaked to another provider.");
            DismissCardMenu(restoreFocus: false);
        }
        await Task.Delay(250);
    }

    internal void CheckPreviewVisibility(bool hidden)
    {
        if (_windowHidden != hidden || _resetCueTimer.IsRunning == hidden)
            throw new InvalidOperationException($"Unexpected workspace visibility or reset timer (hidden={hidden}).");
        if (hidden)
        {
            if (_clock?.IsRunning == true || _searchTimer.IsRunning)
                throw new InvalidOperationException("A minimized or hidden workspace kept an active timer.");
            foreach (var tile in _tiles.Values) tile.CheckPreviewMotion(paused: true);
        }
        else if (CardMotion.Enabled && _clock?.IsRunning != true)
            throw new InvalidOperationException("Visible preview gauges did not resume.");
    }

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
            SubscriptionDisplay.For(paid, noon.AddDays(1)) != null ||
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

    // A cached workspace must suspend timers on navigation and keep its drawer
    // when reattached. Repeating the cycle also exercises observer registration.
    internal async Task CheckTabReturnAsync(MainPage page)
    {
        var expected = _selected;
        var dock = DetailDock.Bounds;
        var toolbar = ToolbarButtons.Bounds;
        var clock = _clock;
        if (expected is null || !DetailDock.IsVisible || !_resetCueTimer.IsRunning)
            throw new InvalidOperationException("Workspace was not active before navigation.");

        foreach (string tab in new[] { "Settings", "About" })
        {
            page.CurrentTab = tab;
            await Task.Delay(450);
            if (_resetCueTimer.IsRunning || _searchTimer.IsRunning || _clock?.IsRunning == true)
                throw new InvalidOperationException($"Workspace timers remained active in {tab}.");

            page.CurrentTab = "Workspace";
            await Task.Delay(550);
            if (!IsLoaded || !_resetCueTimer.IsRunning || !ReferenceEquals(clock, _clock) ||
                _selected != expected || _presentedAccount != expected || !DetailDock.IsVisible ||
                DetailDock.Bounds != dock || ToolbarButtons.Bounds != toolbar || _tiles.Count == 0)
                throw new InvalidOperationException($"Workspace did not resume correctly from {tab}.");
        }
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
        CheckSlideOrder();
        if (Environment.GetCommandLineArgs().Contains("--check-glow"))
            await tile.CaptureGlowAsync();
        tile.SetPreviewHover(true, pressed: true);
        tile.StartPreviewFill();
        SetWindowHidden(true);
        if (_resetCueTimer.IsRunning || _clock?.IsRunning == true) throw new InvalidOperationException("Hidden timer still running.");
        tile.CheckPreviewMotion(paused: true);
        tile.StartPreviewFill();
        tile.CheckPreviewMotion(paused: true);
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
        try
        {
            foreach (bool running in new[] { false, true })
            {
                CardMotion.PreviewMotion = true;
                ApplyMotionPreference();
                tile.UpdateRefreshState(running, !running, false);
                await Task.Delay(120);
                CardMotion.PreviewMotion = false;
                ApplyMotionPreference();
                tile.StartPreviewFill();
                tile.CheckPreviewMotion(paused: false);
                if (_clock?.IsRunning == true)
                    throw new InvalidOperationException("Reduced motion left the clock active.");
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
        _sortIndex = 1;
        RefreshFilters(save: false);
        CheckSlideOrder();
        // Exercise every adjacent pair in both directions, including subscription/API boundaries.
        foreach (bool grouped in new[] { true, false })
        {
            _groupByProvider = grouped;
            for (_sortIndex = 0; _sortIndex < _sortButtons.Count; ++_sortIndex)
            {
                RefreshFilters(save: false);
                var ordered = _sections.SelectMany(section => section.Keys).ToArray();
                if (ordered.Length < 2 || ordered.Length != _displayOrder.Length)
                    throw new InvalidOperationException("Missing cards in the navigation order.");
                for (int i = 1; i < ordered.Length; i++)
                    if (SlideDirection(ordered[i - 1], ordered[i]) != 1 || SlideDirection(ordered[i], ordered[i - 1]) != -1)
                        throw new InvalidOperationException("Drawer direction did not follow adjacent cards.");
            }
        }
        _sortIndex = 0;
        RefreshFilters(save: false);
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
#if WINDOWS_PROJECTS
            if (Environment.GetCommandLineArgs().Contains("--check-projects"))
            {
                bool agy = provider == AiProvider.Antigravity;
                if (OpenAgentTerminal.IsVisible != agy || AgyConnect.IsVisible ||
                    agy && OpenAgentTerminal.Width <= 0 || toolbar != ToolbarBounds())
                    throw new InvalidOperationException("Unexpected initial terminal actions.");
                if (agy)
                {
                    var stable = (OpenAgentTerminal.Bounds, RefreshSelectedAccount.Bounds, DeleteSelectedAccount.Bounds, DetailDock.Bounds);
                    void ShowAgy(bool linked, bool repair) =>
                        UpdateOverview(DocumentationPreview.Accounts.Select(row =>
                            row.Provider == provider && row.Id == id
                                ? row with { AgyLinked = linked, AgyNeedsRelink = repair } : row).ToArray(), false);

                    foreach (var (linked, repair) in new[] { (false, false), (true, false), (true, true), (true, false) })
                    {
                        ShowAgy(linked, repair);
                        await Task.Delay(220);
                        var slot = repair ? AgyConnect.Bounds : OpenAgentTerminal.Bounds;
                        if (AgyConnect.IsVisible != repair || OpenAgentTerminal.IsVisible == repair ||
                            stable != (slot, RefreshSelectedAccount.Bounds, DeleteSelectedAccount.Bounds, DetailDock.Bounds) ||
                            toolbar != ToolbarBounds())
                            throw new InvalidOperationException($"Unexpected agy action layout ({linked}, {repair}).");
                        if (repair) await DocumentationPreview.CaptureAsync(root, "Agy-Repair");
                        OpenCardMenu((provider, id), new Point(WorkspaceViewport.Width - 1, WorkspaceViewport.Height - 1));
                        await Task.Delay(250);
                        if (!CardMenuAgy.IsVisible || CardMenuAgy.Height < 28 || CardMenuTerminal.IsEnabled == repair ||
                            CardMenuAgy.Text != LocalizationManager.Text(linked ? "workspace.agy_relink" : "workspace.agy_link") ||
                            CardMenu.Bounds.Right > WorkspaceViewport.Width || CardMenu.Bounds.Bottom > WorkspaceViewport.Height)
                            throw new InvalidOperationException($"Unexpected agy context menu ({linked}, {repair}).");
                        if (repair)
                        {
                            var before = CardMenu.Bounds;
                            ShowAgy(true, false);
                            await Task.Delay(200);
                            if (!CardMenuTerminal.IsEnabled || !CardMenuOverlay.IsVisible || CardMenu.Bounds != before)
                                throw new InvalidOperationException("Reconnecting while the menu was open moved it or left Run disabled.");
                        }
                        DismissCardMenu(restoreFocus: false);
                        await Task.Delay(200);
                    }
                    UpdateOverview(DocumentationPreview.Accounts, false);
                }
                else
                {
                    OpenCardMenu((provider, id), new Point(10, 10));
                    if (CardMenuAgy.IsVisible || CardMenuTerminal.IsVisible)
                        throw new InvalidOperationException("API card inherited terminal actions.");
                    DismissCardMenu(restoreFocus: false);
                    await Task.Delay(200);
                }
            }
#endif
            await DocumentationPreview.CaptureAsync(root, $"{provider}-Detail");
        }
        await CheckDetailFeedbackAsync(root);
    }

    private void CheckSlideOrder()
    {
        var sable = (AiProvider.Antigravity, "sable");
        var prism = (AiProvider.GeminiApi, "prism");
        var cedar = (AiProvider.Codex, "cedar");
        // Alphabetic order is Cedar, Prism, Sable. Sections place API keys after subscriptions.
        int expected = _groupByProvider ? 1 : -1;
        if (SlideDirection(sable, prism) != expected || SlideDirection(prism, cedar) != expected ||
            SlideDirection(cedar, sable) != -expected)
            throw new InvalidOperationException("Drawer direction ignored the visual order of grouped or sorted cards.");
    }

    private async Task CheckDetailFeedbackAsync(Microsoft.UI.Xaml.FrameworkElement root)
    {
        var google = (AiProvider.Antigravity, "atlas");
        var api = (AiProvider.GeminiApi, "prism");
        var previousMotion = CardMotion.PreviewMotion;
        try
        {
            CardMotion.PreviewMotion = true;
            ApplyMotionPreference();
            await SelectAccountAsync(google);
            await Task.Delay(700);
            DismissPopupsOutside((Microsoft.UI.Xaml.UIElement)RefreshAllButton.Handler!.PlatformView!);
            if (!DetailOpen || !AntigravityDetailsScroll.IsVisible || AntigravityDetailsRows.Children.Count != 6 ||
                DetailName.Text != EditAlias.Text || _scrambledName != null ||
                !EditAlias.IsVisible || EditAlias.TextColor != AppPalette.Get("TextPrimary"))
                throw new InvalidOperationException("Missing family, quota, credit note or settled name.");

            (Rect, Rect, Rect) Layout() => (ToolbarButtons.Bounds, DetailDock.Bounds, RefreshSelectedAccount.Bounds);
            var expected = Layout();
            var overflow = AntigravityDetailsScroll.ContentSize.Height - AntigravityDetailsScroll.Height;
            if (overflow > 2)
            {
                await AntigravityDetailsScroll.ScrollToAsync(0, overflow, false);
                await Task.Delay(160);
                RenderDetail();
                await Task.Delay(160);
                if (AntigravityDetailsScroll.ScrollY < 1)
                    throw new InvalidOperationException("Same-account redraw lost quota scroll position.");
                await SelectAccountAsync((AiProvider.Antigravity, "sable"));
                await Task.Delay(620);
                if (AntigravityDetailsScroll.ScrollY > 1 || expected != Layout())
                    throw new InvalidOperationException("Account switch retained the prior scroll or moved the drawer.");
                await SelectAccountAsync(google);
                await Task.Delay(620);
            }
            foreach (bool running in new[] { false, true })
            {
                UpdateAccountRefreshState(google.Item1, google.Item2, running, !running, false, false);
                await Task.Delay(290);
                if (!DetailContent.InputTransparent || expected != Layout())
                    throw new InvalidOperationException("Refresh moved the drawer or left the old content interactive.");
                await DocumentationPreview.CaptureAsync(root, running ? "Detail-Refreshing" : "Detail-Queued");
            }
            UpdateAccountRefreshState(google.Item1, google.Item2, false, false, false, false);
            await Task.Delay(70);
            CardMotion.PreviewMotion = false;
            ApplyMotionPreference();
            if (_detailPaint is not { HasPreviewMotion: false } || _clock?.IsRunning == true)
                throw new InvalidOperationException("Reduced motion left the drawer checkmark or gauges animating.");
            await Task.Delay(880);
            CardMotion.PreviewMotion = true;
            ApplyMotionPreference();
            if (DetailContent.InputTransparent || expected != Layout())
                throw new InvalidOperationException("Drawer did not recover after refresh.");

            // A completion, close or menu dismissal may arrive after the next selection.
            UpdateAccountRefreshState(google.Item1, google.Item2, true, false, false, false);
            await SelectAccountAsync(api);
            UpdateAccountRefreshState(google.Item1, google.Item2, false, false, true, false);
            if (DetailContent.InputTransparent || AntigravityDetailsScroll.IsVisible)
                throw new InvalidOperationException("A previous account masked the selection.");
            int reversals = WindowsWorkspaceMotion.Reversals;
            var closing = CloseDetailsAsync(restoreFocus: false);
            await SelectAccountAsync(google);
            await closing.WaitAsync(TimeSpan.FromSeconds(3));
            OpenCardMenu(google, new Point(10, 10));
            DismissCardMenu(restoreFocus: false);
            OpenCardMenu(api, new Point(20, 20));
            await Task.Delay(250);
            if (WindowsWorkspaceMotion.Reversals <= reversals || !DetailOpen ||
                _presentedAccount != google || !CardMenuOverlay.IsVisible ||
                CardMenuOverlay.InputTransparent || _cardMenuAccount != api)
                throw new InvalidOperationException("An obsolete close hid a reopened control.");
            DismissCardMenu(restoreFocus: false);
            await Task.Delay(220);
            var fading = CloseDetailsAsync(restoreFocus: false);
            UpdateOverview(DocumentationPreview.Accounts, true);
            if (DetailDock.IsVisible) throw new InvalidOperationException("Anonymous mode left the drawer visible.");
            await fading.WaitAsync(TimeSpan.FromSeconds(3));
            UpdateOverview(DocumentationPreview.Accounts, false);
            CardMotion.PreviewMotion = false;
            ApplyMotionPreference();
            await SelectAccountAsync(api);
            if (CardMenuOverlay.IsVisible || _scrambledName != null || DetailContent.InputTransparent ||
                WindowsWorkspaceMotion.Failed || !WindowsWorkspaceMotion.Played)
                throw new InvalidOperationException("Unexpected native transition or reduced motion state.");
        }
        finally
        {
            CardMotion.PreviewMotion = previousMotion;
            ApplyMotionPreference();
        }
    }
#endif
}
#endif
