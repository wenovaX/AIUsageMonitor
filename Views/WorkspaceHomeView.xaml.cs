using System.Globalization;
using AIUsageMonitor.Localization;
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView : MainPageTabView
{
    private sealed record DetailMetricView(Grid Layout, Label Scope, Label Value, Label ResetTime, Label ResetDate)
    {
        public ProviderQuota? Quota { get; set; }
    }

    private readonly WorkspaceHomeViewModel _viewModel;
    private readonly IWorkspaceViewport _viewportPlatform;
    private readonly IWorkspaceDetailPlatform _detailPlatform;
    private readonly Dictionary<(AiProvider Provider, string Id), WorkspaceGaugeTile> _tiles = new();
    private (AiProvider Provider, string Id)? _selected;
    private (AiProvider Provider, string Id)? _presentedAccount;
    private (AiProvider Provider, string Id)? _cardMenuAccount;
    private CardRefreshGesture _refreshGesture;
    private long? _secondaryPressMs;
    private long SecondaryPressTime => _secondaryPressMs ?? Environment.TickCount64;
    private IDispatcherTimer? _menuRevealTimer;
    private Point _menuAnchor;
    private bool _editingAlias;
    private bool DetailOpen => DetailDock.IsVisible && !DetailDock.InputTransparent;
    private AiProvider? _detailTheme;
    private bool _compactDetailLayout;
    private int _detailTransition;
    private int _aliasVersion;
    private double _detailScrollInset;
    private readonly DetailMetricView[] _detailMetrics;
    private readonly Label _detailMessage;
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
        SetRefreshBusy(_refreshBusy);
    }

    private void UpdateCountLabel()
    {
        ResultCount.Text = _offline ? LocalizationManager.Text("workspace.offline")
            : _refreshBusy ? LocalizationManager.Text("workspace.card_refreshing") : _countText;
        ResultCount.SetDynamicResource(Label.TextColorProperty,
            _offline ? "Warning" : _refreshBusy ? "Accent" : "TextMuted");
    }

    internal WorkspaceHomeView(WorkspaceHomeViewModel viewModel)
    {
        _viewModel = viewModel;
        _viewportPlatform = new WorkspaceViewportPlatform(this);
        _detailPlatform = new WorkspaceDetailPlatform(this);
        _detailMessage = DetailText("");
        InitializeComponent();
        _viewportPlatform.Attach();
        _detailPlatform.ConfigureActions();
        AntigravityDetailsRows.Spacing = _detailPlatform.Layout.RowSpacing;
        ConfigureDetailRefresh();
#if MAC_PERSONAL || WINDOWS_PROJECTS
        OpenAgentTerminal.Clicked += async (_, _) => await OpenSelectedTerminalAsync();
        CardMenuTerminal.Clicked += async (_, _) =>
        {
            if (_cardMenuAccount is not { } target ||
                BindingContext is not MainPage owner || !CardMenuTerminal.IsVisible) return;
            // A native sheet can suspend the dismiss animation mid-frame.
            // Remove the menu synchronously before the sheet takes key focus.
            _cardMenuAccount = null;
            _refreshGesture = default;
            CardMenuOverlay.IsVisible = false;
            await owner.ChooseProjectAsync(this, target, fromMenu: true);
        };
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
        _searchTimer.Tick += (_, _) => UiCallback.Run(UiOperation.Search, ApplySearch);
        _resetCueTimer = Dispatcher.CreateTimer();
        _resetCueTimer.Interval = QuotaWindows.CheckInterval;
        _resetCueTimer.Tick += (_, _) => UiCallback.Run(UiOperation.ResetCue, RefreshResetCues);
        TabShown += (_, _) =>
        {
            _viewportPlatform.Show();
            if (_selected.HasValue)
                RenderDetail();
            QueueViewportUpdate();
            ResumeTimers();
        };
        TabHidden += (_, _) =>
        {
            _viewportPlatform.Hide();
            StopTimers();
            ResetDetailEffects();
            _presentedAccount = _selected;
        };
        InitializeFilters();
    }

    private void StopTimers()
    {
        if (_menuRevealTimer?.IsRunning == true) DismissCardMenu(restoreFocus: false);
        _searchTimer.Stop();
        _resetCueTimer.Stop();
    }

    private void OnMotionChanged(object? sender, object args) => Dispatcher.Dispatch(ApplyMotionPreference);

    partial void ApplyDetailMotionPreference();

    private void ApplyMotionPreference()
    {
        if (_windowHidden || !IsVisible || !IsLoaded) return;
        if (_scrambledName != null && !AllowsNameScramble) StopNameScramble();
        ApplyDetailMotionPreference();
        RedrawDetailRefresh();
        foreach (var tile in _tiles.Values)
            if (tile.IsLoaded) tile.ApplyMotionPreference();
    }

    internal void ApplyTheme()
    {
        _detailPlatform.ApplyTheme();
        if (_scrambledName == null) EditAlias.TextColor = AppPalette.Get("TextPrimary");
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
            ResetDetailEffects();
            _presentedAccount = _selected;
            // Pointer-down may have started a close just before privacy toggled.
            if (!_selected.HasValue && DetailDock.IsVisible)
            {
                _detailTransition++;
                HideDetailDock();
            }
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
        bool wasStarting = _viewModel.HasRefreshPreview;
        if (_viewModel.UpdateRefreshState(provider, id, refreshing, queued, out var account))
            PaintAccountRefresh(account, failed, canceled);
        if (wasStarting && !_viewModel.HasRefreshPreview) UpdateRefreshButton();
    }

    private bool CanRefreshAccount(ProviderAccount? account) =>
        !_refreshBusy && account is { CanRefresh: true, IsRefreshing: false, IsRefreshQueued: false };

    private void PaintAccountRefresh(ProviderAccount account, bool failed, bool canceled)
    {
        var key = Key(account);
        if (_tiles.TryGetValue(key, out var tile))
            tile.UpdateRefreshState(account.IsRefreshing, account.IsRefreshQueued, failed, canceled);

        bool canRefresh = CanRefreshAccount(account);
        if (_selected == key)
        {
            SetDetailRefreshEnabled(canRefresh);
            UpdateDetailRefresh(account, failed, canceled);
        }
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
            // Close a changed action list instead of moving Delete under the pointer.
            if (target is null || target.HasCredentialConflict ||
                (CardMenuOverlay is { IsVisible: true, InputTransparent: false } && menuAccount.Provider == AiProvider.Codex &&
                 CardMenuCodex.IsVisible != target.CanReauthenticateCodex))
                DismissCardMenu(restoreFocus: false);
            else
            {
                CardMenuRefresh.IsEnabled = CanRefreshAccount(_viewModel.Find(menuAccount.Provider, menuAccount.Id));
                // A refresh can invalidate a private login while its menu is open.
                _detailPlatform.UpdateMenu(target);
            }
        }
        EmptyAccounts.Text = LocalizationManager.Text(_viewModel.Accounts.Count == 0 ? "workspace.accounts_empty" : "workspace.no_results");
        ConnectFirstAccount.IsVisible = _viewModel.Accounts.Count == 0;
        EmptyState.IsVisible = rows.Count == 0;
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
        var now = DateTimeOffset.Now;
        _nextDetailReset = DateTimeOffset.MaxValue;
        if (account is { } current)
        {
            UpdateDetailRefresh(current, redraw: _detailTheme != current.Provider);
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

            UpdateDetailStatus(current, now);
        }
        else
        {
            DetailStatus.Text = "";
        }
        string name = account is null ? LocalizationManager.Text("workspace.quota_details") : DisplayName(account);
        if (_editingAlias || EditAlias.Text != name) StopNameScramble();
        bool animatingName = _scrambledName != null;
        if (!animatingName) DetailName.Text = name;
        EditAlias.Text = name;
        UpdateDetailSubscription(account, now);
        DetailEmail.Text = _viewModel.IsAnonymous ? null : account?.Email;
        DetailEmail.IsVisible = !string.IsNullOrWhiteSpace(DetailEmail.Text);
        DetailCreditsValue.Text = account?.CreditsDisplay;
        DetailCredits.IsVisible = !string.IsNullOrEmpty(DetailCreditsValue.Text) &&
            DetailCreditsValue.Text != "—";
        DetailStatus.IsVisible = !string.IsNullOrEmpty(DetailStatus.Text);
        _detailPlatform.UpdateActions(account?.HasCredentialConflict == true ? null : account, CanLaunch(account));
#if MAC_PERSONAL || WINDOWS_PROJECTS
        if (OpenAgentTerminal.IsVisible && account != null)
            SetTerminalLabel(OpenAgentTerminal, account);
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
        DetailName.IsVisible = animatingName || !EditAlias.IsVisible;
        CopyApiCredential.IsVisible = account is { CanCopyKey: true, Descriptor.CanCopyKey: true };
        RefreshSelectedAccount.IsVisible = account?.CanRefresh == true;
        SetDetailRefreshEnabled(CanRefreshAccount(account));
        DeleteSelectedAccount.IsEnabled = account is { HasCredentialConflict: false };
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
            _detailPlatform.UpdateApiDetails(account);
            SetDetailContent(2, "workspace.no_snapshot");
            return;
        }

        if (account.HasError)
        {
            SetDetailContent(0, account.HasCredentialConflict ? "workspace.login_conflict_detail" : "workspace.quota_unavailable");
            return;
        }

        RenderDetailQuotas(account, now);
    }

    private void UpdateDetailStatus(ProviderAccount account, DateTimeOffset now)
    {
        var quotas = ProviderQuotaSummary.OverviewQuotas(account);
        DetailStatus.Text = WorkspaceGaugeTile.GetStatus(account, quotas, now);
        DetailStatus.IsVisible = !string.IsNullOrEmpty(DetailStatus.Text);
        if (!DetailStatus.IsVisible) return;
        var current = quotas.Where(q => !QuotaDisplay.IsResetDue(q, now)).ToArray();
        DetailStatus.TextColor = AppPalette.Get(
            !account.HasError && (account.RequiresSubscription || QuotaPolicy.IsAccountExhausted(account, current))
                ? "Danger" : "Warning");
    }

    private DateTimeOffset _nextDetailReset = DateTimeOffset.MaxValue;

    private void RenderDetailQuotas(ProviderAccount account, DateTimeOffset now)
    {
        var quotas = account.Quotas;
        _nextDetailReset = ProviderQuotaSummary.NextReset(quotas, now) ?? DateTimeOffset.MaxValue;
        if (account.Provider == AiProvider.Antigravity)
        {
            _detailPlatform.RenderAntigravity(account);
            return;
        }

        int visibleQuotas = Math.Min(quotas.Count, _detailMetrics.Length);
        for (int i = 0; i < visibleQuotas; i++)
        {
            var quota = quotas[i];
            string scope = QuotaDisplay.ScopeLabel(quota);
            bool due = QuotaDisplay.IsResetDue(quota, now);
            string label = due ? "—" : QuotaDisplay.RemainingLabel(quota, now);
            var accent = due ? AppPalette.Get("TextMuted") : WorkspaceGaugeTile.QuotaInk(quota, i);
            UpdateDetailMetric(i, scope, label, quota, accent, due);
        }

        SetDetailContent(visibleQuotas, "workspace.no_snapshot");
        RefreshDetailResetCues(now);
    }

    private void OnDetailPanelSizeChanged(object? sender, EventArgs e)
    {
        if (DetailPanel.Width <= 0)
            return;

        bool compact = DetailPanel.Width < _detailPlatform.Layout.CompactWidth;
        if (_compactDetailLayout == compact)
            return;

        _compactDetailLayout = compact;
        DetailContent.ColumnDefinitions.Clear();
        DetailContent.RowDefinitions.Clear();
        DetailQuotas.ColumnDefinitions.Clear();
        DetailQuotas.RowDefinitions.Clear();

        if (compact)
        {
            DetailPanel.HeightRequest = _detailPlatform.Layout.CompactHeight;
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
            Grid.SetColumnSpan(metric.Layout, 1);
            Grid.SetColumn(metric.Layout, compact ? 0 : index);
            Grid.SetRow(metric.Layout, compact ? index : 0);
        }

        if (_selected.HasValue)
            RenderDetail();
        if (DetailOpen)
            SetDetailScrollInset(DetailPanel.HeightRequest);
    }

    private void SetDetailContent(int metricCount, string emptyMessageKey)
    {
        AntigravityDetailsScroll.IsVisible = false;
        DetailQuotas.IsVisible = true;
        if (!_compactDetailLayout)
        {
            DetailContent.ColumnDefinitions[0].Width = new GridLength(metricCount == 1 ? 2 : 1.3, GridUnitType.Star);
            Grid.SetColumnSpan(_detailMetrics[0].Layout, metricCount == 1 ? 2 : 1);
        }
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

    private void UpdateDetailMetric(int index, string scope, string value, ProviderQuota? quota, Color accent, bool due = false)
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
        metric.ResetTime.Text = due ? LocalizationManager.Text("workspace.reset_due_mac") : local?.ToString("t", culture);
        metric.ResetDate.Text = due ? " " : local is { } date ? LocalizationManager.Format("workspace.reset_at", date.ToString("d", culture)) : null;
        metric.ResetDate.TextColor = AppPalette.Get("TextSecondary");
        metric.ResetTime.IsVisible = metric.ResetDate.IsVisible = due || local.HasValue;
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
        if (now >= _viewModel.NextCacheExpiry && BindingContext is MainPage page)
            UpdateOverview(page.ReadProviderAccounts(), page.IsAnonymousMode);
        else if (now >= _viewModel.NextSortAt)
            RenderTiles();
        foreach (var tile in _tiles.Values)
            tile.UpdateResetCue(now);
        if (_selected.HasValue && _selected == _presentedAccount)
        {
            if (SelectedAccount() is { } account)
            {
                UpdateDetailSubscription(account, now);
                UpdateDetailStatus(account, now);
                // Refresh only the quota area on rollover, preserving alias edits and focus.
                if (now >= _nextDetailReset && !account.HasError && account.ApiMetrics is null)
                    RenderDetailQuotas(account, now);
                else
                    RefreshDetailResetCues(now);
            }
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

    private DetailMetricView CreateDetailMetric()
    {
        var scope = DetailText("");
        scope.MaxLines = 1;
        scope.LineBreakMode = LineBreakMode.TailTruncation;
        var resetTime = new Label
        {
            FontSize = _detailPlatform.Layout.TimeSize, FontAttributes = FontAttributes.Bold, TextColor = AppPalette.Get("TextStrong"),
            MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation
        };
        var resetDate = new Label
        {
            FontSize = _detailPlatform.Layout.DateSize, TextColor = AppPalette.Get("TextSecondary"), MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation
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
            RowSpacing = _detailPlatform.Layout.RowSpacing,
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto) }
        };
        layout.Add(scope, 0, 0);
        layout.Add(value, 0, 1);
        layout.Add(resetTime, 0, 2);
        layout.Add(resetDate, 0, 3);
        return new(layout, scope, value, resetTime, resetDate);
    }

    private Label DetailText(string text)
    {
        var label = new Label { Text = text, FontSize = _detailPlatform.Layout.CaptionSize, LineBreakMode = LineBreakMode.WordWrap };
        label.SetDynamicResource(Label.TextColorProperty, "TextSecondary");
        return label;
    }

    private async void OnAliasSaveClicked(object? sender, EventArgs e)
    {
        if (!AliasEditor.IsEnabled || _viewModel.IsAnonymous || !_editingAlias ||
            SelectedAccount() is not { } account || BindingContext is not MainPage page) return;

        var version = _aliasVersion;
        var alias = AliasInput.Text?.Trim() ?? "";
        AliasEditor.IsEnabled = false;
        bool saved;
        try { saved = await page.SaveWorkspaceAliasAsync(account, alias); }
        finally { AliasEditor.IsEnabled = true; }

        if (_viewModel.IsAnonymous) return;
        bool visible = IsLoaded && IsVisible && !_windowHidden;
        if (saved && visible) RenderTiles();
        if (!_editingAlias || version != _aliasVersion || _selected != (account.Provider, account.Id))
            return;
        if (!visible)
        {
            if (saved) _editingAlias = false;
            return;
        }
        if (!saved)
        {
            await page.DisplayAlertAsync(LocalizationManager.Text("workspace.alias"),
                LocalizationManager.Text("workspace.alias_save_failed"), LocalizationManager.Text("common.ok"));
            return;
        }
        _editingAlias = false;
        AliasInput.Unfocus();
        RenderDetail();
        EditAlias.Focus();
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

        await page.RefreshWorkspaceAccountAsync(account.Provider, account.Id, RefreshSource.Detail);
    }

    private void OnCardSecondaryTap((AiProvider Provider, string Id) key, TappedEventArgs e)
    {
        if (e.GetPosition(WorkspaceViewport) is not { } point) return;
        if (_cardMenuAccount == key)
        {
            OnCardMenuBackdropSecondaryTapped(this, e);
            return;
        }
        OpenCardMenu(key, point, deferReveal: _secondaryPressMs.HasValue);
    }

    private void OpenCardMenu((AiProvider Provider, string Id) key, Point? position, bool deferReveal = false)
    {
        var account = _viewModel.Find(key.Provider, key.Id);
        if (account is null || account.HasCredentialConflict || position is not { } point)
            return;

        (BindingContext as MainPage)?.DismissAccountMenu(restoreFocus: false);
        DismissViewOptions(restoreFocus: false);
        _menuRevealTimer?.Stop();
        _cardMenuAccount = key;
        _refreshGesture = default;
        if (CanRefreshAccount(account))
        {
            _refreshGesture.Click(key, point.X, point.Y, SecondaryPressTime);
            // Keep the original hit target through a fast burst on Windows. The first
            // menu layout and focus change can otherwise swallow a queued right tap.
            if (deferReveal)
            {
                _menuAnchor = point;
                if (_menuRevealTimer == null)
                {
                    _menuRevealTimer = Dispatcher.CreateTimer();
                    _menuRevealTimer.Interval = TimeSpan.FromMilliseconds(145);
                    _menuRevealTimer.IsRepeating = false;
                    _menuRevealTimer.Tick += (_, _) => UiCallback.Run(UiOperation.Workspace, RevealPendingMenu);
                }
                _menuRevealTimer.Start();
                return;
            }
        }
        RevealCardMenu(account, point);
    }

    private void RevealPendingMenu()
    {
        if (_cardMenuAccount is not { } key) return;
        if (!IsLoaded || !_tiles.TryGetValue(key, out var tile) || tile.Row is not { } row ||
            Key(row.Account) != key || _viewModel.Find(key.Provider, key.Id) is not { HasCredentialConflict: false } account)
        {
            DismissCardMenu(restoreFocus: false);
            return;
        }
        RevealCardMenu(account, _menuAnchor);
    }

    private void RevealCardMenu(ProviderAccount account, Point point)
    {
        CardMenuRefresh.IsVisible = CardMenuDivider.IsVisible = account.CanRefresh;
        CardMenuRefresh.IsEnabled = CanRefreshAccount(account);
        UpdateCardMenuActions(account);
        // The provider-specific login actions share one row.
        var login = CardMenuCodex.IsVisible ? CardMenuCodex : CardMenuAgy;
        CardMenu.HeightRequest = (account.CanRefresh ? 77 : 39) +
            (CardMenuTerminal.IsVisible ? CardMenuTerminal.HeightRequest + CardMenuTerminal.Margin.VerticalThickness : 0) +
            (login.IsVisible ? login.HeightRequest + login.Margin.VerticalThickness : 0);
        Grid.SetRowSpan(CardMenuDelete, account.CanRefresh ? 1 : 3);
        Grid.SetRow(CardMenuDelete, account.CanRefresh ? 2 : 0);
        const double inset = 4;
        // Leave the click point clear of the popup, including near the right edge.
        const double gap = CardRefreshGesture.Tolerance + 4;
        var x = point.X + gap + CardMenu.WidthRequest + inset <= WorkspaceViewport.Width
            ? point.X + gap : point.X - gap - CardMenu.WidthRequest;
        x = Math.Clamp(x, inset, Math.Max(inset, WorkspaceViewport.Width - CardMenu.WidthRequest - inset));
        var y = point.Y + CardMenu.HeightRequest + inset > WorkspaceViewport.Height
            ? point.Y - CardMenu.HeightRequest : point.Y;
        y = Math.Clamp(y, inset, Math.Max(inset, WorkspaceViewport.Height - CardMenu.HeightRequest - inset));
        CardMenu.Margin = new Thickness(x, y, 0, 0);
        CardMenuOverlay.IsVisible = true;
        CardMenu.Reveal();
        if (CardMenuRefresh.IsVisible && CardMenuRefresh.IsEnabled) CardMenuRefresh.Focus();
        else if (CardMenuTerminal.IsVisible && CardMenuTerminal.IsEnabled) CardMenuTerminal.Focus();
        else if (login.IsVisible && login.IsEnabled) login.Focus();
        else CardMenuDelete.Focus();
    }

    private void OnCardMenuBackdropTapped(object? sender, TappedEventArgs e) => DismissCardMenu();

    private async void OnCardMenuBackdropSecondaryTapped(object? sender, TappedEventArgs e)
    {
        if (_cardMenuAccount is not { } key) return;
        if (_tiles.TryGetValue(key, out var tile) && tile.Row is { } row && Key(row.Account) == key &&
            e.GetPosition(tile) is { } local && local.X >= 0 && local.X < tile.Width &&
            local.Y >= 0 && local.Y < tile.Height && e.GetPosition(WorkspaceViewport) is { } point &&
            CanRefreshAccount(_viewModel.Find(key.Provider, key.Id)))
        {
            switch (_refreshGesture.Click(key, point.X, point.Y, SecondaryPressTime))
            {
                case CardRefreshGesture.Result.Continued:
                    if (_menuRevealTimer?.IsRunning == true)
                    {
                        _menuRevealTimer.Stop();
                        _menuRevealTimer.Start();
                    }
                    return;
                case CardRefreshGesture.Result.Refresh:
                    await RefreshMenuAccountAsync(RefreshSource.TripleClick);
                    return;
            }
        }
        DismissCardMenu(restoreFocus: false);
    }

    internal bool DismissCardMenu(bool restoreFocus = true)
    {
        if (_cardMenuAccount is not { } key)
            return false;

        _cardMenuAccount = null;
        _refreshGesture = default;
        _menuRevealTimer?.Stop();
        if (CardMenuOverlay.IsVisible) _ = CardMenu.DismissAsync(CardMenuOverlay);
        if (restoreFocus && _tiles.TryGetValue(key, out var tile))
            tile.FocusTile();
        return true;
    }

    private async void OnCardMenuRefreshClicked(object? sender, EventArgs e) =>
        await RefreshMenuAccountAsync(RefreshSource.CardMenu);

    private async Task RefreshMenuAccountAsync(RefreshSource source)
    {
        if (_cardMenuAccount is not { } key || BindingContext is not MainPage page)
            return;

        DismissCardMenu();
        await page.RefreshWorkspaceAccountAsync(key.Provider, key.Id, source);
    }

    private async void OnCardMenuCodexClicked(object? sender, EventArgs e)
    {
        if (DocumentationPreview.Enabled || !CardMenuCodex.IsVisible ||
            _cardMenuAccount is not { Provider: AiProvider.Codex } key ||
            BindingContext is not MainPage page) return;

        DismissCardMenu(restoreFocus: false);
        await page.ReauthenticateWorkspaceCodexAsync(key.Id);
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
        _aliasVersion++;
        if (_tiles.TryGetValue(key, out var selectedTile))
            selectedTile.SetSelected(true);

        if (AliasInput.IsFocused) AliasInput.Unfocus();
        var prior = _presentedAccount;
        bool opening = !DetailOpen;
        _resetQuotaScroll = prior != key;
        if (prior != key) StopDetailRefresh();
        _presentedAccount = key;
        RenderDetail();
        ScrambleDetailName();

        // Commit the new hit targets immediately. A previous close must never hide this selection.
        if (opening)
        {
            _detailTransition++;
            DetailDock.InputTransparent = false;
            DetailDock.IsVisible = true;
            WorkspaceMotion.OpenDrawer(DetailPanel);
            SetDetailScrollInset(DetailPanel.HeightRequest);
        }
        else if (prior != key)
        {
            WorkspaceMotion.SwitchAccount(DetailBody, SlideDirection(prior, key));
        }

        await EnsureDetailTileVisibleAsync(key);
    }

    private int SlideDirection((AiProvider Provider, string Id)? previous, (AiProvider Provider, string Id) target)
    {
        // Sections include the final service order and the API credentials appended to each list.
        if (previous.HasValue)
            foreach (var section in _sections)
                foreach (var key in section.Keys)
                {
                    if (key == previous.Value) return 1;
                    if (key == target) return -1;
                }
        return 1;
    }

    private async Task EnsureDetailTileVisibleAsync((AiProvider Provider, string Id) key)
    {
        if (DetailOpen && _selected == key && _tiles.TryGetValue(key, out var tile) && GetTileTop(tile) is { } top)
        {
            double target = top + tile.Height - (AccountScroll.Height - _detailScrollInset);
            if (target > AccountScroll.ScrollY + 1)
            {
                await _viewportPlatform.ScrollToAsync(target);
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
        ResetDetailEffects();
        _editingAlias = false;
        if (lastSelected is { } selected && _tiles.TryGetValue(selected, out var selectedTile))
            selectedTile.SetSelected(false);
        AliasInput.Unfocus();
        if (!DetailDock.IsVisible)
            return;

        int transition = ++_detailTransition;
        DetailDock.InputTransparent = true;
        await WorkspaceMotion.CloseDrawerAsync(DetailPanel);
        if (_detailTransition != transition)
            return;

        HideDetailDock();
        if (restoreFocus && lastSelected is { } key && _tiles.TryGetValue(key, out var tile) &&
            GetTileTop(tile) is { } top && top + tile.Height > AccountScroll.ScrollY &&
            top < AccountScroll.ScrollY + AccountScroll.Height)
            tile.FocusTile();
    }

    private void HideDetailDock()
    {
        DetailDock.IsVisible = false;
        SetDetailScrollInset(0);
    }

    private void ResetDetailEffects()
    {
        StopNameScramble();
        StopDetailRefresh();
        _aliasVersion++;
    }

    private void SetDetailScrollInset(double height)
    {
        double inset = height > 0 ? height + 8 : 0;
        if (_detailScrollInset == inset)
            return;
        _detailScrollInset = inset;
        _viewportPlatform.SetDetailInset(inset);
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

    private bool CanLaunch(ProviderAccount? account) =>
#if MAC_PERSONAL || WINDOWS_PROJECTS
        account != null && BindingContext is MainPage page && page.CanStartTerminal(account);
#else
        false;
#endif

    private void UpdateCardMenuActions(ProviderAccount account)
    {
        CardMenuCodex.IsVisible = account.Provider == AiProvider.Codex && account.CanReauthenticateCodex;
        CardMenuTerminal.IsVisible = CanLaunch(account);
#if MAC_PERSONAL || WINDOWS_PROJECTS
        if (CardMenuTerminal.IsVisible) SetTerminalLabel(CardMenuTerminal, account, reveal: true);
#endif
        _detailPlatform.UpdateMenu(account);
    }

#if MAC_PERSONAL || WINDOWS_PROJECTS
    private void SetTerminalLabel(AgentLaunchButton button, ProviderAccount account, bool reveal = false)
    {
        var provider = account.Descriptor.Group;
        var agy = provider == AiProvider.Antigravity;
        button.Text = LocalizationManager.Text(agy ? "workspace.launch_agy" : "workspace.launch_codex");
        button.Present(provider, reveal);
        var hint = LocalizationManager.Text(_detailPlatform.TerminalHint(account));
        SemanticProperties.SetDescription(button, account.Provider is AiProvider.GeminiApi or AiProvider.OpenAiApi ? hint :
            LocalizationManager.Text(agy ? "workspace.agy_terminal" : "workspace.codex_terminal"));
        ToolTipProperties.SetText(button, hint);
    }

    internal bool CanOpenSelectedTerminal => OpenAgentTerminal.IsVisible && OpenAgentTerminal.IsEnabled;

    internal (AiProvider Provider, string Id)? SelectedTerminal =>
        _selected == _presentedAccount && DetailOpen && !_editingAlias &&
        _cardMenuAccount == null && !_viewOptionsOpen &&
        SelectedAccount() != null ? _selected : null;

    internal async Task OpenSelectedTerminalAsync()
    {
        if (!CanOpenSelectedTerminal || SelectedTerminal is not { } key || BindingContext is not MainPage page) return;

        OpenAgentTerminal.IsEnabled = false;
        try { await page.ChooseProjectAsync(this, key); }
        finally { OpenAgentTerminal.IsEnabled = true; }
    }
#endif

    private ProviderAccount? SelectedAccount() => _selected is { } key
        ? _viewModel.Find(key.Provider, key.Id)
        : null;
    private static (AiProvider Provider, string Id) Key(ProviderAccount account) => (account.Provider, account.Id);
    private string DisplayName(ProviderAccount account) => _viewModel.DisplayName(account);
}
