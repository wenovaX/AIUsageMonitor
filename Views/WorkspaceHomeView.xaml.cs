using System.Globalization;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView : MainPageTabView
{
    private sealed record DetailMetricView(Grid Layout, Label Scope, Label Value, Label ResetTime, Label ResetDate)
    {
        public ProviderQuota? Quota { get; set; }
    }

    private readonly WorkspaceHomeViewModel _viewModel;
    private readonly Dictionary<(AiProvider Provider, string Id), WorkspaceGaugeTile> _tiles = new();
    private (AiProvider Provider, string Id)? _selected;
    private (AiProvider Provider, string Id)? _presentedAccount;
    private (AiProvider Provider, string Id)? _cardMenuAccount;
    private bool _editingAlias;
    private bool _detailSlideFinished;
    private AiProvider? _detailTheme;
    private bool _compactDetailLayout;
    private int _detailTransition;
    private int _detailSwapVersion;
    private double _detailScrollInset;
    private readonly DetailMetricView[] _detailMetrics;
    private readonly Label _detailMessage = DetailText("");
    private readonly IDispatcherTimer _resetCueTimer;
    private readonly IDispatcherTimer _searchTimer;
    private string _appliedSearch = "";
    private string _countText = "";
    private bool _offline;
    private bool _refreshBusy;

    internal void SetOffline(bool offline)
    {
        if (_offline == offline) return;
        _offline = offline;
        UpdateCountLabel();
        SetRefreshBusy(_refreshBusy);
    }

    private void UpdateCountLabel()
    {
        ResultCount.Text = _offline ? LocalizationManager.Text("workspace.offline") : _countText;
        ResultCount.SetDynamicResource(Label.TextColorProperty, _offline ? "Warning" : "TextMuted");
    }

    internal WorkspaceHomeView(WorkspaceHomeViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
#if MACCATALYST
        ConfigureMacWorkspace();
#else
        Loaded += (_, _) => QueueViewportUpdate();
#endif
        AccountScroll.Scrolled += (_, _) => QueueViewportUpdate();
        AccountScroll.SizeChanged += (_, _) => QueueViewportUpdate();
        AccountSections.SizeChanged += (_, _) => QueueViewportUpdate();
        Header.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Header.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Header.SizeChanged += (_, _) =>
        {
            bool stacked = Header.Width < 840;
            SearchField.WidthRequest = Math.Clamp(Header.Width - 351, 150, 214);
            if (Width > 0 && BindingContext is MainPage owner)
            {
                owner.DismissAccountMenu(restoreFocus: false);
                DismissViewOptions(restoreFocus: false);
            }
            Grid.SetRow(ToolbarButtons, stacked ? 1 : 0);
            Grid.SetColumn(ToolbarButtons, stacked ? 0 : 1);
            Grid.SetColumnSpan(ToolbarButtons, stacked ? 2 : 1);
            Grid.SetColumnSpan(WorkspaceTitle, stacked ? 2 : 1);
            Header.RowSpacing = stacked ? 12 : 0;
        };
        DetailPanel.SizeChanged += OnDetailPanelSizeChanged;
        _detailMetrics = [CreateDetailMetric(), CreateDetailMetric()];
        for (int column = 0; column < _detailMetrics.Length; column++)
        {
            DetailQuotas.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            if (column > 0)
                _detailMetrics[column].Layout.Margin = new Thickness(14, 0, 0, 0);
            DetailQuotas.Add(_detailMetrics[column].Layout, column);
        }
        DetailQuotas.Add(_detailMessage, 0);
        Grid.SetColumnSpan(_detailMessage, _detailMetrics.Length);
        _searchTimer = Dispatcher.CreateTimer();
        _searchTimer.Interval = TimeSpan.FromMilliseconds(130);
        _searchTimer.IsRepeating = false;
        _searchTimer.Tick += (_, _) => ApplySearch();
        _resetCueTimer = Dispatcher.CreateTimer();
        _resetCueTimer.Interval = QuotaWindows.CheckInterval;
        _resetCueTimer.Tick += (_, _) => RefreshResetCues();
        TabShown += (_, _) =>
        {
#if WINDOWS
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                CardMotion.Settings.AnimationsEnabledChanged += OnMotionChanged;
            else
                PlatformImplementations.WindowsController.ClientAnimationChanged += OnMotionChanged;
#else
            _motionObserver = UIKit.UIApplication.Notifications.ObserveReduceMotionStatusDidChange(OnMotionChanged);
#endif
            if (_selected.HasValue)
                RenderDetail();
            QueueViewportUpdate();
#if MACCATALYST
            foreach (var tile in _tiles.Values) tile.ResumeRefreshMotion();
#endif
            ResumeTimers();
        };
        TabHidden += (_, _) =>
        {
#if WINDOWS
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                CardMotion.Settings.AnimationsEnabledChanged -= OnMotionChanged;
            else
                PlatformImplementations.WindowsController.ClientAnimationChanged -= OnMotionChanged;
#else
            _motionObserver?.Dispose();
            _motionObserver = null;
            ClearMacHover();
            foreach (var tile in _tiles.Values)
            {
                tile.StopRefreshMotion();
                tile.ClearRefillMarks();
            }
#endif
            _searchTimer.Stop();
            _resetCueTimer.Stop();
            ResetDetailStack();
            _presentedAccount = _selected;
        };
        InitializeFilters();
    }

#if MACCATALYST
    private Foundation.NSObject? _motionObserver;
#endif
    private void OnMotionChanged(object? sender, object args) => Dispatcher.Dispatch(ApplyMotionPreference);

    private void ApplyMotionPreference()
    {
        if (_windowHidden || !IsVisible || !IsLoaded) return;
        foreach (var tile in _tiles.Values)
            if (tile.IsLoaded) tile.ApplyMotionPreference();
    }

    internal void ApplyTheme()
    {
#if MACCATALYST
        // UIKit can retain the previous button fill while this tab is detached.
        AccountMenuButton.BackgroundColor = AppPalette.Get("ActionBackground");
        AccountMenuButton.TextColor = AppPalette.Get("ActionText");
        if (_scrambledName == null) EditAlias.TextColor = AppPalette.Get("TextPrimary");
#endif
        foreach (var tile in _tiles.Values)
            tile.ApplyTheme();

        UpdateFilterColors();
        UpdateToolbar();
        _detailTheme = null;
        if (_selected.HasValue)
            RenderDetail();
    }

    internal void UpdateOverview(IReadOnlyList<ProviderAccount> accounts, bool anonymous)
    {
        var previousSelection = SelectedAccount();
        bool privacyChanged = _viewModel.UpdateOverview(accounts, anonymous);

        var currentSelection = SelectedAccount();
        if (_selected.HasValue && currentSelection is null)
            _ = CloseDetailsAsync(restoreFocus: false);
        if (privacyChanged)
        {
            // Never carry a real name into an anonymous screen or a shared screenshot.
            _searchTimer.Stop();
            _appliedSearch = "";
            _filtersReady = false;
            AccountSearch.Text = "";
            ClearSearch.IsVisible = false;
            _filtersReady = true;
            _editingAlias = false;
            AliasInput.Text = "";
            ResetDetailStack();
            _presentedAccount = _selected;
        }

        RenderTiles();
        if (_selected.HasValue && currentSelection is not null &&
            (privacyChanged || previousSelection is null ||
             (previousSelection with { Quotas = currentSelection.Quotas }) != currentSelection ||
             !previousSelection.Quotas.SequenceEqual(currentSelection.Quotas)))
            RenderDetail();
    }

    internal void UpdateAccountRefreshState(AiProvider provider, string id, bool refreshing, bool queued, bool failed, bool canceled)
    {
        var key = (provider, id);
        if (!_viewModel.UpdateRefreshState(provider, id, refreshing, queued, out _))
            return;
        if (_tiles.TryGetValue(key, out var tile))
            tile.UpdateRefreshState(refreshing, queued, failed, canceled);

        bool canRefresh = !refreshing;
        if (_selected == key)
            SetDetailRefreshEnabled(canRefresh);
        if (_cardMenuAccount == key)
            CardMenuRefresh.IsEnabled = canRefresh;
    }

    private void RenderTiles(bool resetScroll = false)
    {
        var now = DateTimeOffset.Now;
        var rows = _viewModel.VisibleRows(_appliedSearch, now);
        if (_selected is { } selected && !rows.Any(row => Key(row.Account) == selected))
            _ = CloseDetailsAsync(restoreFocus: false);

        UpdateVirtualRows(rows);
        if (_cardMenuAccount is { } menuAccount)
        {
            var target = rows.FirstOrDefault(row => Key(row.Account) == menuAccount)?.Account;
            if (target is null)
                DismissCardMenu(restoreFocus: false);
            else
                CardMenuRefresh.IsEnabled = target.CanRefresh && !target.IsRefreshing;
        }
        EmptyAccounts.Text = LocalizationManager.Text(_viewModel.Accounts.Count == 0 ? "workspace.accounts_empty" : "workspace.no_results");
        EmptyAccounts.IsVisible = rows.Count == 0;
        _countText = rows.Count == _viewModel.Accounts.Count
            ? LocalizationManager.Format("workspace.result_count", rows.Count)
            : LocalizationManager.Format("workspace.filtered_count", rows.Count, _viewModel.Accounts.Count);
        UpdateCountLabel();
        if (resetScroll && AccountScroll.ScrollY > 0)
            _ = AccountScroll.ScrollToAsync(0, 0, false);
    }

    private void RenderDetail()
    {
        if (_selected != _presentedAccount)
            return;

        var account = SelectedAccount();
        var quotas = account?.Quotas ?? [];
        if (account is { } current)
        {
            if (_detailTheme != current.Provider)
            {
                var identity = WorkspaceProviderIdentity.For(current.Descriptor);
                DetailPanel.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop(identity.DrawerTint, 0),
                        new GradientStop(AppPalette.Get("DrawerMiddle"), 0.62f),
                        new GradientStop(AppPalette.Get("DrawerEnd"), 1)
                    }
                };
                DetailPanel.Stroke = new SolidColorBrush(identity.ShortArc.WithAlpha(0.43f));
                _detailTheme = current.Provider;
            }

            var overviewQuotas = ProviderQuotaSummary.OverviewQuotas(current);
            DetailStatus.Text = WorkspaceGaugeTile.GetStatus(current, overviewQuotas);
            DetailStatus.TextColor = AppPalette.Get(
                !current.HasError && (current.RequiresSubscription || QuotaPolicy.IsAccountExhausted(current, overviewQuotas))
                    ? "Danger" : "Warning");
        }
        else
        {
            DetailStatus.Text = "";
        }
        string name = account is null ? LocalizationManager.Text("workspace.quota_details") : DisplayName(account);
#if MACCATALYST
        if (_editingAlias || EditAlias.Text != name) StopNameScramble();
        if (_scrambledName == null)
#endif
            DetailName.Text = name;
        EditAlias.Text = name;
        UpdateDetailSubscription(account, DateTimeOffset.Now);
        DetailEmail.Text = _viewModel.IsAnonymous ? null : account?.Email;
        DetailEmail.IsVisible = !string.IsNullOrWhiteSpace(DetailEmail.Text);
        DetailCreditsValue.Text = account?.CreditsDisplay;
        DetailCredits.IsVisible = !string.IsNullOrEmpty(DetailCreditsValue.Text) &&
            (!OperatingSystem.IsMacCatalyst() || DetailCreditsValue.Text != "—");
        DetailStatus.IsVisible = !string.IsNullOrEmpty(DetailStatus.Text);
#if MACCATALYST
        AgyConnect.IsVisible = account?.Descriptor.Connection == ProviderConnection.Antigravity;
        AgyMetadata.IsVisible = AgyConnect.IsVisible;
        if (account is { Provider: AiProvider.Antigravity })
        {
            AgyMetadata.Text = LocalizationManager.Text(account.HasGoogleLogin ? "workspace.google_relink" : "workspace.google_link");
            AgyConnect.Text = LocalizationManager.Text(account.AgyLinked ? "workspace.agy_relink" : "workspace.agy_link");
        }
#endif
        DetailNotice.IsVisible = account is not null &&
            (account.HasError || !string.IsNullOrWhiteSpace(account.Notice));
        if (DetailNotice.IsVisible)
        {
            var noticeLabel = LocalizationManager.Text(account!.HasError
                ? "dashboard.error_details_tooltip" : "workspace.account_notice");
            ToolTipProperties.SetText(DetailNotice, noticeLabel);
            SemanticProperties.SetDescription(DetailNotice, noticeLabel);
        }
        AliasEditor.IsVisible = account is not null && !_viewModel.IsAnonymous && _editingAlias;
        AliasDisplay.IsVisible = !AliasEditor.IsVisible;
        EditAlias.IsVisible = account is not null && !_viewModel.IsAnonymous;
        DetailName.IsVisible = !EditAlias.IsVisible;
#if MACCATALYST
        if (_scrambledName != null) DetailName.IsVisible = true;
#endif
        CopyApiCredential.IsVisible = account is { CanCopyKey: true, Descriptor.CanCopyKey: true };
        RefreshSelectedAccount.IsVisible = account?.CanRefresh == true;
        SetDetailRefreshEnabled(account is { IsRefreshing: false, CanRefresh: true });
        DeleteSelectedAccount.IsEnabled = account is not null;
        if (account is null)
        {
            AliasInput.Text = "";
            _editingAlias = false;
            SetDetailContent(0, "workspace.quota_empty");
            return;
        }

        if (account.ApiMetrics is { } api)
        {
            var identity = WorkspaceProviderIdentity.For(account.Descriptor);
            UpdateDetailMetric(0, api.Label, api.Value, null, identity.ShortArc);
            UpdateDetailMetric(1, api.SecondaryLabel, api.SecondaryValue, null, identity.LongArc);
#if WINDOWS
            if (account.Provider == AiProvider.GeminiApi && account.LastUpdated is { } checkedAt)
            {
                var local = checkedAt.ToLocalTime();
                var culture = CultureInfo.GetCultureInfo(LocalizationManager.ActiveLanguage);
                var stamp = _detailMetrics[1];
                stamp.Value.Text = local.ToString("t", culture);
                stamp.Value.TextColor = AppPalette.Get("TextStrong");
                stamp.ResetTime.Text = local.ToString("D", culture);
                stamp.ResetTime.TextColor = AppPalette.Get("TextSecondary");
                stamp.ResetTime.IsVisible = true;
            }
#endif
            SetDetailContent(2, "workspace.no_snapshot");
            return;
        }

        if (account.HasError)
        {
            SetDetailContent(0, "workspace.quota_unavailable");
            return;
        }

        if (account.Provider == AiProvider.Antigravity)
        {
#if MACCATALYST
            if (quotas.Count == 0 && !account.AgyLinked)
            {
                SetDetailContent(0, "workspace.agy_instruction");
                return;
            }
#endif
            RenderAntigravityDetails(quotas);
            return;
        }

        int visibleQuotas = Math.Min(quotas.Count, _detailMetrics.Length);
        for (int i = 0; i < visibleQuotas; i++)
        {
            var quota = quotas[i];
            string scope = QuotaDisplay.ScopeLabel(quota);
            string label = QuotaDisplay.RemainingLabel(quota);
            var accent = WorkspaceGaugeTile.QuotaInk(quota, i);
            UpdateDetailMetric(i, scope, label, quota, accent);
        }

        SetDetailContent(visibleQuotas, "workspace.no_snapshot");
        RefreshDetailResetCues(DateTimeOffset.Now);
    }

    private void OnDetailPanelSizeChanged(object? sender, EventArgs e)
    {
        if (DetailPanel.Width <= 0)
            return;

        bool compact = DetailPanel.Width < (OperatingSystem.IsMacCatalyst() ? 510 : 620);
        if (_compactDetailLayout == compact)
            return;

        _compactDetailLayout = compact;
        DetailContent.ColumnDefinitions.Clear();
        DetailContent.RowDefinitions.Clear();
        DetailQuotas.ColumnDefinitions.Clear();
        DetailQuotas.RowDefinitions.Clear();

        if (compact)
        {
            DetailPanel.HeightRequest = OperatingSystem.IsMacCatalyst() ? 328 : 280;
            DetailContent.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            DetailContent.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            DetailContent.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            DetailContent.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetColumn(DetailSummary, 0);
            Grid.SetRow(DetailSummary, 0);
            Grid.SetColumn(DetailDivider, 0);
            Grid.SetRow(DetailDivider, 1);
            Grid.SetColumn(DetailQuotaPanel, 0);
            Grid.SetRow(DetailQuotaPanel, 2);
            DetailDivider.WidthRequest = -1;
            DetailDivider.HeightRequest = 1;
            DetailDivider.Margin = new Thickness(0, 6);
            DetailDivider.HorizontalOptions = LayoutOptions.Fill;
            DetailDivider.VerticalOptions = LayoutOptions.Center;
            DetailQuotaPanel.VerticalOptions = LayoutOptions.Fill;
            DetailQuotas.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            DetailQuotas.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            DetailQuotas.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetColumnSpan(_detailMessage, 1);
            Grid.SetRowSpan(_detailMessage, 2);
        }
        else
        {
            DetailPanel.HeightRequest = 180;
            DetailContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
            DetailContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Absolute) });
            DetailContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            Grid.SetColumn(DetailSummary, 0);
            Grid.SetRow(DetailSummary, 0);
            Grid.SetColumn(DetailDivider, 1);
            Grid.SetRow(DetailDivider, 0);
            Grid.SetColumn(DetailQuotaPanel, 2);
            Grid.SetRow(DetailQuotaPanel, 0);
            DetailDivider.WidthRequest = 1;
            DetailDivider.HeightRequest = -1;
            DetailDivider.Margin = new Thickness(0, 6);
            DetailDivider.HorizontalOptions = LayoutOptions.Center;
            DetailDivider.VerticalOptions = LayoutOptions.Fill;
            DetailQuotaPanel.VerticalOptions = LayoutOptions.Center;
            DetailQuotas.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            DetailQuotas.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            Grid.SetColumnSpan(_detailMessage, 2);
            Grid.SetRowSpan(_detailMessage, 1);
        }

        for (int index = 0; index < _detailMetrics.Length; index++)
        {
            var metric = _detailMetrics[index];
#if MACCATALYST
            Grid.SetColumnSpan(metric.Layout, 1);
            Grid.SetColumn(metric.Layout, compact ? 0 : index);
            Grid.SetRow(metric.Layout, compact ? index : 0);
#else
            metric.Layout.RowDefinitions.Clear();
            if (compact)
            {
                metric.Layout.RowDefinitions.Add(new RowDefinition(new GridLength(14)));
                metric.Layout.RowDefinitions.Add(new RowDefinition(new GridLength(22)));
                metric.Layout.RowDefinitions.Add(new RowDefinition(new GridLength(15)));
                metric.Layout.RowDefinitions.Add(new RowDefinition(new GridLength(12)));
                Grid.SetColumn(metric.Layout, 0);
                Grid.SetRow(metric.Layout, index);
            }
            else
            {
                metric.Layout.RowDefinitions.Add(new RowDefinition(new GridLength(16)));
                metric.Layout.RowDefinitions.Add(new RowDefinition(new GridLength(28)));
                metric.Layout.RowDefinitions.Add(new RowDefinition(new GridLength(18)));
                metric.Layout.RowDefinitions.Add(new RowDefinition(new GridLength(15)));
                Grid.SetColumn(metric.Layout, index);
                Grid.SetRow(metric.Layout, 0);
            }
#endif
        }

        if (_selected.HasValue)
            RenderDetail();
        if (_detailSlideFinished)
            SetDetailScrollInset(DetailSlideDistance);
    }

    private void SetDetailContent(int metricCount, string emptyMessageKey)
    {
        AntigravityDetailsScroll.IsVisible = false;
        DetailQuotas.IsVisible = true;
#if MACCATALYST
        if (!_compactDetailLayout)
        {
            DetailContent.ColumnDefinitions[0].Width = new GridLength(metricCount == 1 ? 2 : 1.3, GridUnitType.Star);
            Grid.SetColumnSpan(_detailMetrics[0].Layout, metricCount == 1 ? 2 : 1);
        }
#endif
        _detailMessage.IsVisible = metricCount == 0;
        if (metricCount == 0)
            _detailMessage.Text = LocalizationManager.Text(emptyMessageKey);
        for (int index = 0; index < _detailMetrics.Length; index++)
            _detailMetrics[index].Layout.IsVisible = index < metricCount;
    }

    // Keep the native controls attached between selections. Only the group/row
    // shape changes when a provider reports a different number of windows.
    private T DetailRow<T>(int index, Func<T> create) where T : View
    {
        var rows = AntigravityDetailsRows.Children;
        if (index < rows.Count && rows[index] is T existing) return existing;
        var row = create();
        if (index < rows.Count) rows.RemoveAt(index);
        rows.Insert(index, row);
        return row;
    }

#if MACCATALYST
    private static Grid CreateQuotaRow()
    {
        var row = new Grid { ColumnSpacing = 6, ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        row.Add(new Label { FontSize = OperatingSystem.IsMacCatalyst() ? 16 : 13, FontAttributes = FontAttributes.Bold }, 0);
        row.Add(new Label { FontSize = OperatingSystem.IsMacCatalyst() ? 14 : 10, VerticalOptions = LayoutOptions.Center }, 1);
        return row;
    }

    private void RenderAntigravityDetails(IReadOnlyList<ProviderQuota> quotas)
    {
        bool mac = OperatingSystem.IsMacCatalyst();
        var identity = WorkspaceProviderIdentity.For(_viewModel.Registry[AiProvider.Antigravity]);
        var culture = CultureInfo.GetCultureInfo(LocalizationManager.ActiveLanguage);
        if (quotas.Count == 0 || !AntigravityDetailsScroll.IsVisible)
            SetDetailContent(0, "workspace.no_snapshot");
        if (quotas.Count == 0) return;
        DetailQuotas.IsVisible = false;
        int index = 0;
        foreach (var group in quotas.GroupBy(q => q.Scope))
        {
            var accent = group.Key == "gemini" ? identity.ShortArc : identity.LongArc;
            var header = DetailRow(index++, static () => new Label());
            header.Text = QuotaDisplay.ScopeLabel(group.First());
            header.FontSize = mac ? 15 : 11;
            header.TextColor = accent;
            foreach (var quota in group)
            {
                var row = DetailRow(index++, CreateQuotaRow);
                var caption = (Label)row.Children[0];
                var reset = (Label)row.Children[1];
                caption.Text = $"{QuotaDisplay.WindowLabel(quota)} {QuotaDisplay.RemainingLabel(quota, windows: group)}".TrimEnd();
                caption.TextColor = accent;
                reset.Text = mac && quota.Disabled ? QuotaDisplay.DisabledWindowLabel(quota, group)
                    : mac && quota.Limit <= 0 ? LocalizationManager.Text("workspace.missing_window_mac")
                    : quota.ResetsAt?.ToLocalTime().ToString("g", culture) ?? "—";
                reset.TextColor = AppPalette.Get("TextSecondary");
            }
            if (group.Key == "non_gemini" && group.Any(q => q.RequiresCredits != false))
            {
                var note = DetailRow(index++, static () => new Label());
                note.Text = LocalizationManager.Text(group.All(q => q.RequiresCredits == true)
                    ? "workspace.external_credits_required" : "workspace.external_access_unknown");
                note.FontSize = mac ? 14 : 10;
                note.TextColor = AppPalette.Get("Warning");
            }
        }
        while (AntigravityDetailsRows.Children.Count > index)
            AntigravityDetailsRows.Children.RemoveAt(AntigravityDetailsRows.Children.Count - 1);
        AntigravityDetailsScroll.HeightRequest = _compactDetailLayout ? (mac ? 148 : 126) : 114;
        AntigravityDetailsScroll.IsVisible = true;
    }
#endif

    private void UpdateDetailMetric(int index, string scope, string value, ProviderQuota? quota, Color accent)
    {
        var metric = _detailMetrics[index];
        metric.Quota = quota;
        metric.Scope.Text = scope;
        ToolTipProperties.SetText(metric.Scope, scope);
        ToolTipProperties.SetText(metric.Value, string.Empty);
        ToolTipProperties.SetText(metric.ResetTime, string.Empty);
        ToolTipProperties.SetText(metric.ResetDate, string.Empty);
        metric.Value.FontSize = 22;
        metric.Value.Text = value;
        metric.Value.TextColor = accent;
        var culture = CultureInfo.GetCultureInfo(LocalizationManager.ActiveLanguage);
        var local = quota?.ResetsAt?.ToLocalTime();
        metric.ResetTime.Text = local?.ToString("t", culture);
        metric.ResetDate.Text = local is { } date ? LocalizationManager.Format("workspace.reset_at", date.ToString("d", culture)) : null;
        metric.ResetDate.TextColor = AppPalette.Get("TextSecondary");
        metric.ResetTime.IsVisible = metric.ResetDate.IsVisible = local.HasValue;
    }

    private void ResumeTimers()
    {
        if (_windowHidden || !IsVisible || !IsLoaded) return;
        ApplySearch();
        RefreshResetCues();
        _resetCueTimer.Start();
    }

    private void RefreshResetCues()
    {
        var now = DateTimeOffset.Now;
        if (now >= _viewModel.NextSortAt)
            RenderTiles();
        foreach (var tile in _tiles.Values)
            tile.UpdateResetCue(now);
        if (_selected.HasValue && _selected == _presentedAccount)
        {
            if (SelectedAccount() is { } account)
            {
                UpdateDetailSubscription(account, now);
                DetailStatus.Text = WorkspaceGaugeTile.GetStatus(account, ProviderQuotaSummary.OverviewQuotas(account), now);
                DetailStatus.IsVisible = !string.IsNullOrEmpty(DetailStatus.Text);
            }
            RefreshDetailResetCues(now);
        }
    }

    private void UpdateDetailSubscription(ProviderAccount? account, DateTimeOffset now)
    {
        var display = SubscriptionDisplay.For(account, now);
        DetailSubscription.IsVisible = display.HasValue;
        DetailSubscription.Text = display?.Detail;
        if (display is { } value) DetailSubscription.TextColor = value.Ink;
    }

    private void SetDetailRefreshEnabled(bool enabled)
    {
        RefreshSelectedAccount.IsEnabled = enabled;
        RefreshSelectedAccount.Opacity = enabled ? 1 : 0.45;
    }

    private void RefreshDetailResetCues(DateTimeOffset now)
    {
        foreach (var metric in _detailMetrics)
        {
            if (!metric.Layout.IsVisible || metric.Quota is not { } quota)
                continue;

            bool soon = ProviderQuotaSummary.TimeUntilUsableReset(quota, now).HasValue ||
                        ProviderQuotaSummary.TimeUntilRefillReset(quota, now).HasValue;
            metric.ResetTime.TextColor = AppPalette.Get(soon ? "WorkspaceResetSoon" : "TextStrong");
            metric.ResetDate.TextColor = AppPalette.Get(soon ? "WorkspaceResetSoon" : "TextSecondary");
        }
    }

    private static DetailMetricView CreateDetailMetric()
    {
        var scope = DetailText("");
        scope.MaxLines = 1;
        scope.LineBreakMode = LineBreakMode.TailTruncation;
        var resetTime = new Label
        {
            FontSize = OperatingSystem.IsMacCatalyst() ? 16 : 13, FontAttributes = FontAttributes.Bold, TextColor = AppPalette.Get("TextStrong"),
            MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation
        };
        var resetDate = new Label
        {
            FontSize = OperatingSystem.IsMacCatalyst() ? 14 : 10, TextColor = AppPalette.Get("TextSecondary"), MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation
        };
        var value = new Label
        {
            FontSize = 22,
            FontAttributes = FontAttributes.Bold,
            MaxLines = 1,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        var layout = new Grid
        {
            VerticalOptions = LayoutOptions.Center,
#if MACCATALYST
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto) },
            RowSpacing = 3
#else
            RowDefinitions = { new(16), new(28), new(18), new(15) }
#endif
        };
        layout.Add(scope, 0, 0);
        layout.Add(value, 0, 1);
        layout.Add(resetTime, 0, 2);
        layout.Add(resetDate, 0, 3);
        return new(layout, scope, value, resetTime, resetDate);
    }

    private static Label DetailText(string text)
    {
        var label = new Label { Text = text, FontSize = OperatingSystem.IsMacCatalyst() ? 15 : 11, LineBreakMode = LineBreakMode.WordWrap };
        label.SetDynamicResource(Label.TextColorProperty, "TextSecondary");
        return label;
    }

    private async void OnAliasSaveClicked(object? sender, EventArgs e)
    {
        if (_viewModel.IsAnonymous || !_editingAlias || SelectedAccount() is not { } account)
            return;

        try
        {
            _viewModel.SaveAlias(account, AliasInput.Text?.Trim() ?? "");
            _editingAlias = false;
            AliasInput.Unfocus();
            RenderTiles();
            RenderDetail();
            EditAlias.Focus();
        }
        catch (Exception ex)
        {
            Log.Error("Could not save workspace alias", ex);
            if (BindingContext is MainPage page)
                await page.DisplayAlertAsync(LocalizationManager.Text("workspace.alias"),
                    LocalizationManager.Text("workspace.alias_save_failed"), LocalizationManager.Text("common.ok"));
        }
    }

    private void OnAliasEditClicked(object? sender, EventArgs e)
    {
        if (_viewModel.IsAnonymous || SelectedAccount() is not { } account)
            return;

        AliasInput.Text = _viewModel.ReadAlias(account) ?? "";
        _editingAlias = true;
        RenderDetail();
        Dispatcher.Dispatch(() => AliasInput.Focus());
    }

    private void OnAliasCancelClicked(object? sender, EventArgs e)
    {
        _editingAlias = false;
        AliasInput.Unfocus();
        RenderDetail();
        EditAlias.Focus();
    }

    private async void OnDetailNoticeClicked(object? sender, EventArgs e)
    {
        if (SelectedAccount() is { } account && BindingContext is MainPage page)
            await page.ShowWorkspaceAccountNoticeAsync(account);
    }

    private async void OnCopyApiCredentialClicked(object? sender, EventArgs e)
    {
        if (SelectedAccount() is not { CanCopyKey: true, Descriptor.CanCopyKey: true } account ||
            BindingContext is not MainPage page)
            return;

        await page.CopyApiProjectKeyAsync(account.Provider, account.Id);
    }

    private async void OnDeleteSelectedAccountClicked(object? sender, EventArgs e)
    {
        if (SelectedAccount() is not { } account || BindingContext is not MainPage page)
            return;

        await page.DeleteWorkspaceAccountAsync(account.Provider, account.Id);
    }

    private async void OnRefreshSelectedAccountClicked(object? sender, EventArgs e)
    {
        if (SelectedAccount() is not { } account || BindingContext is not MainPage page)
            return;

        await page.RefreshWorkspaceAccountAsync(account.Provider, account.Id);
    }

    private void OpenCardMenu((AiProvider Provider, string Id) key, Point? position)
    {
        var account = _viewModel.Find(key.Provider, key.Id);
        if (account is null || position is not { } point)
            return;

        (BindingContext as MainPage)?.DismissAccountMenu(restoreFocus: false);
        DismissViewOptions(restoreFocus: false);
        _cardMenuAccount = key;
        CardMenuRefresh.IsVisible = CardMenuDivider.IsVisible = account.CanRefresh;
        CardMenuRefresh.IsEnabled = account.CanRefresh && !account.IsRefreshing;
        CardMenu.HeightRequest = account.CanRefresh ? 77 : 39;
        Grid.SetRowSpan(CardMenuDelete, account.CanRefresh ? 1 : 3);
        Grid.SetRow(CardMenuDelete, account.CanRefresh ? 2 : 0);
        const double inset = 4;
        var x = Math.Clamp(point.X, inset, Math.Max(inset, WorkspaceViewport.Width - CardMenu.WidthRequest - inset));
        var y = point.Y + CardMenu.HeightRequest + inset > WorkspaceViewport.Height
            ? point.Y - CardMenu.HeightRequest : point.Y;
        y = Math.Clamp(y, inset, Math.Max(inset, WorkspaceViewport.Height - CardMenu.HeightRequest - inset));
        CardMenu.Margin = new Thickness(x, y, 0, 0);
        CardMenuOverlay.IsVisible = true;
        CardMenu.Reveal();
        if (CardMenuRefresh.IsEnabled)
            CardMenuRefresh.Focus();
        else if (!account.CanRefresh) CardMenuDelete.Focus();
    }

    private void OnCardMenuBackdropTapped(object? sender, TappedEventArgs e) => DismissCardMenu();

    internal bool DismissCardMenu(bool restoreFocus = true)
    {
        if (_cardMenuAccount is not { } key)
            return false;

        _cardMenuAccount = null;
        _ = CardMenu.DismissAsync(CardMenuOverlay);
        if (restoreFocus && _tiles.TryGetValue(key, out var tile))
            tile.FocusTile();
        return true;
    }

    private async void OnCardMenuRefreshClicked(object? sender, EventArgs e)
    {
        if (_cardMenuAccount is not { } key || BindingContext is not MainPage page)
            return;

        DismissCardMenu();
        await page.RefreshWorkspaceAccountAsync(key.Provider, key.Id);
    }

    private async void OnCardMenuDeleteClicked(object? sender, EventArgs e)
    {
        if (_cardMenuAccount is not { } key || BindingContext is not MainPage page)
            return;

        DismissCardMenu();
        await page.DeleteWorkspaceAccountAsync(key.Provider, key.Id);
    }

    private async Task SelectAccountAsync((AiProvider Provider, string Id) key)
    {
        if (_selected == key)
        {
            await CloseDetailsAsync();
            return;
        }

        _editingAlias = false;
        if (_selected is { } previous && _tiles.TryGetValue(previous, out var previousTile))
            previousTile.SetSelected(false);
        _selected = key;
        if (DetailPanel.AnimationsEnabled && DetailDock.IsVisible && !DetailDock.InputTransparent)
            DetailPanel.InputTransparent = true;
        if (_tiles.TryGetValue(key, out var selectedTile))
            selectedTile.SetSelected(true);

#if MACCATALYST
        await PresentSelectionAsync(key);
#else
        // Queue the panel work after committing the card's selection state.
        await Dispatcher.DispatchAsync(() => PresentSelectionAsync(key));
#endif
    }

    private async Task PresentSelectionAsync((AiProvider Provider, string Id) key)
    {
        if (_selected != key)
            return;

        if (AliasInput.IsFocused)
            AliasInput.Unfocus();
        var previous = _presentedAccount;
        bool opening = !DetailDock.IsVisible || DetailDock.InputTransparent;
        bool switching = !opening && _detailSlideFinished && previous is { } oldKey && oldKey != key;
        bool captured = false;
        if (switching && DetailPanel.AnimationsEnabled)
        {
            int version = ++_detailSwapVersion;
            DetailPanel.StopStackTransition(LiveDetailFace, PreviousDetailFace);
            DetailPanel.StopContentTransition(AliasDisplay, DetailContent);
            captured = await DetailPanel.CapturePreviousFaceAsync(PreviousDetailFace,
                () => version == _detailSwapVersion && _selected == key);
            if (version != _detailSwapVersion || _selected != key)
                return;
        }

        _presentedAccount = key;
        RenderDetail();
#if MACCATALYST
        ScrambleDetailName();
#endif
        DetailPanel.InputTransparent = false;
        if (opening)
        {
            int transition = ++_detailTransition;
            _detailSlideFinished = false;
            double? initialOffset = DetailDock.IsVisible ? null : DetailSlideDistance;
            DetailDock.InputTransparent = false;
            DetailDock.IsVisible = true;
            await DetailPanel.SlideToAsync(0, 265, opening: true, initialOffset);
            if (_detailTransition != transition)
                return;

            _detailSlideFinished = true;
            SetDetailScrollInset(DetailSlideDistance);
            if (_selected is not { } current)
                return;
            key = current;
        }
        else if (switching)
        {
            int oldIndex = Array.FindIndex(_displayOrder, entry => entry == previous);
            int newIndex = Array.FindIndex(_displayOrder, entry => entry == key);
            int direction = oldIndex >= 0 && newIndex >= 0 && newIndex < oldIndex ? -1 : 1;
#if MACCATALYST
            MacWorkspaceMotion.Reveal(DetailContent, CardMotion.DrawerSwitch, 5 * direction, 0, .72f);
#else
            if (captured)
                DetailPanel.TransitionStack(LiveDetailFace, PreviousDetailFace, direction);
            else
                DetailPanel.TransitionContent(direction, AliasDisplay, DetailContent);
#endif
        }

        await EnsureDetailTileVisibleAsync(key);
    }

    private async Task EnsureDetailTileVisibleAsync((AiProvider Provider, string Id) key)
    {
        if (_detailSlideFinished && _selected == key && _tiles.TryGetValue(key, out var tile) && GetTileTop(tile) is { } top)
        {
            double target = top + tile.Height - (AccountScroll.Height - _detailScrollInset);
            if (target > AccountScroll.ScrollY + 1)
            {
#if MACCATALYST
                if (AccountScroll.Handler?.PlatformView is UIKit.UIScrollView scroll)
                {
                    scroll.SetContentOffset(new CoreGraphics.CGPoint(0, target), false);
                    return;
                }
#endif
                await AccountScroll.ScrollToAsync(0, target, animated: DetailPanel.AnimationsEnabled);
            }
        }
    }

    private async void OnCloseDetailsClicked(object? sender, EventArgs e) => await CloseDetailsAsync();

    internal bool DismissDetails()
    {
        if (!_selected.HasValue)
            return false;

        _ = CloseDetailsAsync();
        return true;
    }

    private async Task CloseDetailsAsync(bool restoreFocus = true)
    {
        var lastSelected = _selected;
        _selected = null;
        _presentedAccount = null;
        ResetDetailStack();
        _editingAlias = false;
        if (lastSelected is { } selected && _tiles.TryGetValue(selected, out var selectedTile))
            selectedTile.SetSelected(false);
        AliasInput.Unfocus();
        if (!DetailDock.IsVisible)
            return;

        int transition = ++_detailTransition;
        _detailSlideFinished = false;
        DetailDock.InputTransparent = true;
        DetailPanel.StopContentTransition(AliasDisplay, DetailContent);
        await DetailPanel.SlideToAsync(DetailSlideDistance, 195, opening: false);
        if (_detailTransition != transition)
            return;

        DetailDock.IsVisible = false;
        SetDetailScrollInset(0);
        if (restoreFocus && lastSelected is { } key && _tiles.TryGetValue(key, out var tile) &&
            GetTileTop(tile) is { } top && top + tile.Height > AccountScroll.ScrollY &&
            top < AccountScroll.ScrollY + AccountScroll.Height)
            tile.FocusTile();
    }

    private double DetailSlideDistance => DetailPanel.HeightRequest;

    private void ResetDetailStack()
    {
#if MACCATALYST
        StopNameScramble();
#endif
        _detailSwapVersion++;
        DetailPanel.StopStackTransition(LiveDetailFace, PreviousDetailFace);
        DetailPanel.InputTransparent = false;
    }

    private void SetDetailScrollInset(double height)
    {
        double inset = height > 0 ? height + 8 : 0;
        if (_detailScrollInset == inset)
            return;
        _detailScrollInset = inset;
#if MACCATALYST
        // Changing a spacer height remeasures every account tile on each click.
        if (AccountScroll.Handler?.PlatformView is UIKit.UIScrollView scroll) ApplyMacDetailInset(scroll);
#else
        DetailScrollSpacer.HeightRequest = inset;
#endif
    }

    private double? GetTileTop(WorkspaceGaugeTile tile)
    {
        double top = 0;
        for (VisualElement? element = tile; element is not null; element = element.Parent as VisualElement)
        {
            if (element == AccountSections)
                return top;
            top += element.Y;
        }
        return null;
    }

    private ProviderAccount? SelectedAccount() => _selected is { } key
        ? _viewModel.Find(key.Provider, key.Id)
        : null;
    private static (AiProvider Provider, string Id) Key(ProviderAccount account) => (account.Provider, account.Id);
    private string DisplayName(ProviderAccount account) => _viewModel.DisplayName(account);
}
