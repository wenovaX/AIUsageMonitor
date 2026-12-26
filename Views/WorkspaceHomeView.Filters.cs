using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;

#if WINDOWS
using NativeView = Microsoft.UI.Xaml.UIElement;
#elif MACCATALYST
using NativeView = UIKit.UIView;
#endif

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView
{
    private readonly List<Button> _providerButtons = [];
    private readonly List<Button> _sortButtons = [];
    private (AiProvider Provider, string Id)[] _displayOrder = [];
    private AiProvider? _providerFilter { get => _viewModel.ProviderFilter; set => _viewModel.ProviderFilter = value; }
    private Button? _attentionFilter;
    private Button? _paidFilter;
    private bool _attentionOnly { get => _viewModel.AttentionOnly; set => _viewModel.AttentionOnly = value; }
    private bool _paidOnly { get => _viewModel.PaidOnly; set => _viewModel.PaidOnly = value; }
    private bool _groupByProvider { get => _viewModel.GroupByProvider; set => _viewModel.GroupByProvider = value; }
    private bool _renderedGrouping;
    private bool _filtersReady;
    private int _sortIndex { get => _viewModel.SortIndex; set => _viewModel.SortIndex = value; }
    private int DefaultSortIndex => _viewModel.DefaultSortIndex;
    private int EffectiveSortIndex => _viewModel.EffectiveSortIndex;
    private bool _viewOptionsOpen;

    private void InitializeFilters()
    {
        foreach (string key in new[] { "workspace.sort_provider", "workspace.sort_name", "workspace.sort_low_quota",
                     "workspace.sort_reset", "workspace.sort_tier" })
        {
            int index = _sortButtons.Count;
            var item = CreateFilterButton(LocalizationManager.Text(key));
            item.HorizontalOptions = LayoutOptions.Fill;
            item.Clicked += (_, _) =>
            {
                _sortIndex = index;
                RefreshFilters();
            };
            _sortButtons.Add(item);
            if (index != 0) SortOptions.Children.Add(item);
        }
        // The provider sort disappears when grouped. Keep all other choices in place.
        SortOptions.Children.Add(_sortButtons[0]);
        SortOptions.MinimumHeightRequest = _sortButtons.Count * _sortButtons[0].HeightRequest
            + (_sortButtons.Count - 1) * SortOptions.Spacing;
        AddProviderFilter(null, LocalizationManager.Text("workspace.filter_all"));
        foreach (var provider in Enum.GetValues<AiProvider>().Where(ProviderAvailability.Supports))
            AddProviderFilter(provider, provider.Label());

        _attentionFilter = CreateFilterButton(LocalizationManager.Text("workspace.filter_attention"));
        _attentionFilter.Clicked += (_, _) =>
        {
            _attentionOnly = !_attentionOnly;
            RefreshFilters();
        };
        _paidFilter = CreateFilterButton(LocalizationManager.Text("workspace.filter_paid"));
        _paidFilter.Clicked += (_, _) =>
        {
            _paidOnly = !_paidOnly;
            RefreshFilters();
        };
        AccountFilters.Children.Add(_paidFilter);
        AccountFilters.Children.Add(_attentionFilter);
        AccountSearch.Focused += (_, _) =>
        {
            DismissViewOptions(restoreFocus: false);
            DismissCardMenu(restoreFocus: false);
            (BindingContext as MainPage)?.DismissAccountMenu(restoreFocus: false);
            SearchField.SetDynamicResource(Border.StrokeProperty, "Accent");
        };
        AccountSearch.Unfocused += (_, _) => SearchField.SetDynamicResource(Border.StrokeProperty, "Outline");
        AccountSearch.HandlerChanged += (_, _) =>
        {
#if WINDOWS
            if (AccountSearch.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.TextBox box)
            {
                box.BorderThickness = new Microsoft.UI.Xaml.Thickness(0);
                box.Padding = new Microsoft.UI.Xaml.Thickness(3, 0, 0, 0);
                box.VerticalContentAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center;
                box.MinHeight = 0;
            }
#elif MACCATALYST
            if (AccountSearch.Handler?.PlatformView is UIKit.UITextField field)
                field.BorderStyle = UIKit.UITextBorderStyle.None;
#endif
        };
        _filtersReady = true;
        RefreshFilters(save: false);
    }

    private void AddProviderFilter(AiProvider? provider, string title)
    {
        var button = CreateFilterButton(title);
        button.CommandParameter = provider;
        button.Clicked += (_, _) =>
        {
            _providerFilter = provider;
            RefreshFilters();
        };
        _providerButtons.Add(button);
        ProviderFilters.Children.Add(button);
    }

    private static Button CreateFilterButton(string title) => new WorkspaceMenuButton
    {
        Text = title,
        Style = (Style)Application.Current!.Resources["WorkspaceMenuButtonStyle"]
    };

    private void RefreshFilters(bool save = true)
    {
        if (save) _viewModel.SaveViewOptions();
        UpdateFilterColors();
        UpdateToolbar();
        RenderTiles(resetScroll: true);
    }

    private void UpdateFilterColors()
    {
        foreach (var button in _providerButtons)
        {
            bool selected = Equals(button.CommandParameter, _providerFilter);
            var accent = button.CommandParameter is AiProvider provider ? WorkspaceProviderIdentity.For(provider).ShortArc : null;
            UpdateSelection(button, selected, accent);
        }
        if (_attentionFilter is { } attention)
            UpdateToggle(attention, _attentionOnly, "workspace.filter_attention", "Warning");
        if (_paidFilter is { } paid)
            UpdateToggle(paid, _paidOnly, "workspace.filter_paid");
        _sortButtons[0].IsVisible = !_groupByProvider;
        for (int index = 0; index < _sortButtons.Count; index++)
            UpdateSelection(_sortButtons[index], index == EffectiveSortIndex, AppPalette.Get("Accent"));
        UpdateToggle(GroupLayoutButton, _groupByProvider, "workspace.group_providers");
    }

    private static void UpdateToggle(Button button, bool active, string key, string color = "Accent")
    {
        string label = LocalizationManager.Text(key);
        button.Text = (active ? "✓  " : "○  ") + label;
        UpdateSelection(button, active, AppPalette.Get(color), label);
    }

    private static void UpdateSelection(Button button, bool active, Color? accent = null, string? label = null)
    {
        button.BackgroundColor = active ? AppPalette.Get("WorkspaceSelection") : Colors.Transparent;
        button.TextColor = active ? accent ?? AppPalette.Get("TextPrimary") : AppPalette.Get(button is WorkspaceMenuButton ? "TextStrong" : "TextSecondary");
        label ??= button.Text;
        SemanticProperties.SetDescription(button, active
            ? LocalizationManager.Format("workspace.selected_filter", label)
            : label);
    }

    private static AiProvider SectionProvider(WorkspaceOverviewRow row) => row.Account.Provider switch
        {
            AiProvider.GeminiApi => AiProvider.Antigravity,
            AiProvider.OpenAiApi => AiProvider.Codex,
            _ => row.Account.Provider
        };

    private void AttachVisibleTiles(IReadOnlyList<WorkspaceOverviewRow> rows)
    {
        var ordered = rows;
        var keys = ordered.Select(row => Key(row.Account)).ToArray();
        if (_renderedGrouping == _groupByProvider && _displayOrder.SequenceEqual(keys))
            return;

        if (TryReorderSections(rows))
        {
            _displayOrder = keys;
            return;
        }
        ClearVirtualSections();
        AccountSections.Children.Clear();
        ServiceJumpButtons.Children.Clear();

        if (_groupByProvider)
        {
            foreach (var group in ordered.GroupBy(SectionProvider).OrderBy(group => group.Key))
                AttachSection(group.Key, group.ToArray());
        }
        else if (ordered.Count > 0)
        {
            AttachSection(null, ordered);
        }
        _displayOrder = keys;
        _renderedGrouping = _groupByProvider;
        UpdateServiceJumpRail();
    }

    private void AttachSection(AiProvider? provider, IReadOnlyList<WorkspaceOverviewRow> rows)
    {
        if (!_groupByProvider)
        {
            AccountSections.Children.Add(CreateTileGrid(rows));
            return;
        }

        var identity = provider is { } service ? WorkspaceProviderIdentity.For(service) : null;
        string sectionName = provider!.Value.Label();
        string mark = identity!.Mark;
        string accentKey = identity.AccentKey;
        var title = new Label
        {
            Text = $"{mark}  {sectionName}",
            FontSize = 18,
            FontAttributes = FontAttributes.Bold,
            VerticalTextAlignment = TextAlignment.Center
        };
        var header = new Grid
        {
            ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) },
            ColumnSpacing = 9,
            Margin = new Thickness(5, 0, 7, 0)
        };
        title.SetDynamicResource(Label.TextColorProperty, accentKey);
        var divider = new BoxView { HeightRequest = 1, VerticalOptions = LayoutOptions.Center };
        divider.SetDynamicResource(BoxView.ColorProperty, "Outline");
        header.Add(title);
        header.Add(divider, 1);
        var section = new VerticalStackLayout { Spacing = 12, Children = { header } };
        section.Children.Add(CreateTileGrid(CombineServiceRows(provider.Value, rows)));
        AccountSections.Children.Add(section);
        AddSectionJumpButton(sectionName, mark, accentKey, section);
    }

    private static IReadOnlyList<WorkspaceOverviewRow> CombineServiceRows(
        AiProvider provider, IReadOnlyList<WorkspaceOverviewRow> rows)
    {
        AiProvider? apiProvider = provider switch
        {
            AiProvider.Antigravity => AiProvider.GeminiApi,
            AiProvider.Codex => AiProvider.OpenAiApi,
            _ => null
        };
        if (apiProvider is not { } api)
            return rows;

        // Keep provider-specific sorting from VisibleRows, then append API cards in the same service list.
        return rows.Where(row => row.Account.Provider == provider)
            .Concat(rows.Where(row => row.Account.Provider == api))
            .Concat(rows.Where(row => row.Account.Provider != provider && row.Account.Provider != api))
            .ToArray();
    }

    private void OnSearchChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_filtersReady) return;
        _searchTimer.Stop();
        ClearSearch.IsVisible = !string.IsNullOrEmpty(e.NewTextValue);
        if (string.IsNullOrWhiteSpace(e.NewTextValue)) ApplySearch();
        else if (!_windowHidden) _searchTimer.Start();
    }

    private void ApplySearch()
    {
        _searchTimer.Stop();
        string query = AccountSearch.Text?.Trim() ?? "";
        if (query == _appliedSearch) return;
        _appliedSearch = query;
        RenderTiles(resetScroll: true);
    }

    private void OnGroupLayoutClicked(object? sender, EventArgs e)
    {
        (BindingContext as MainPage)?.DismissAccountMenu(restoreFocus: false);
        _groupByProvider = !_groupByProvider;
        RefreshFilters();
    }

    private void OnResetViewClicked(object? sender, EventArgs e)
    {
        _providerFilter = null;
        _attentionOnly = _paidOnly = false;
        _groupByProvider = true;
        _sortIndex = 0;
        RefreshFilters();
    }

    private void UpdateToolbar()
    {
        int changes = (_providerFilter.HasValue ? 1 : 0) + (_attentionOnly ? 1 : 0) + (_paidOnly ? 1 : 0)
            + (_groupByProvider ? 0 : 1) + (EffectiveSortIndex == DefaultSortIndex ? 0 : 1);
        ViewOptionsButton.Text = changes == 0 ? LocalizationManager.Text("workspace.view_menu")
            : LocalizationManager.Format("workspace.view_active", changes);
        UpdateSelection(ViewOptionsButton, _viewOptionsOpen || changes > 0, AppPalette.Get("Accent"));
        ResetViewButton.IsEnabled = changes > 0;
        ResetViewButton.Opacity = changes > 0 ? 1 : .5;
    }

    private void OnAccountMenuClicked(object? sender, EventArgs e)
    {
        DismissViewOptions(restoreFocus: false);
        (BindingContext as MainPage)?.OnAccountMenuClicked(sender, e);
    }

    private async void OnRefreshAllClicked(object? sender, EventArgs e)
    {
        if (BindingContext is not MainPage page || !RefreshAllButton.IsEnabled) return;
        DismissCardMenu(restoreFocus: false);
        DismissViewOptions(restoreFocus: false);
        page.DismissAccountMenu(restoreFocus: false);
        SetRefreshBusy(true);
        try { await page.RefreshWorkspaceAsync(); }
        finally { SetRefreshBusy(false); }
    }

    private void SetRefreshBusy(bool busy)
    {
        _refreshBusy = busy;
        RefreshAllButton.IsEnabled = !busy && !_offline;
        busy &= !_offline;
        RefreshAllButton.Opacity = busy ? 0 : 1;
        RefreshBusy.IsVisible = RefreshBusy.IsRunning = busy;
    }

    private void OnViewOptionsClicked(object? sender, EventArgs e)
    {
        if (DismissViewOptions()) return;
        DismissCardMenu(restoreFocus: false);
        (BindingContext as MainPage)?.DismissAccountMenu(restoreFocus: false);
        AccountSearch.Unfocus();
        _viewOptionsOpen = true;
        double right = ToolbarButtons.Width - ViewOptionsButton.X - ViewOptionsButton.Width;
        ViewOptionsPopup.Margin = new Thickness(0, 0,
            Math.Clamp(right, 0, Math.Max(0, Header.Width - ViewOptionsPopup.WidthRequest)), 0);
        ViewOptionsOverlay.IsVisible = true;
        ViewOptionsPopup.Reveal();
        UpdateToolbar();
    }

    private void OnViewOptionsBackdropTapped(object? sender, TappedEventArgs e) => DismissViewOptions();
    private void OnSearchCompleted(object? sender, EventArgs e)
    {
        ApplySearch();
        AccountSearch.Unfocus();
    }
    private void OnClearSearchClicked(object? sender, EventArgs e)
    {
        AccountSearch.Text = "";
        AccountSearch.Focus();
    }

    internal bool DismissSearch()
    {
        if (!AccountSearch.IsFocused) return false;
        if (!string.IsNullOrEmpty(AccountSearch.Text)) AccountSearch.Text = "";
        else AccountSearch.Unfocus();
        return true;
    }

    internal bool DismissViewOptions(bool restoreFocus = true)
    {
        if (!_viewOptionsOpen) return false;
        _viewOptionsOpen = false;
        _ = ViewOptionsPopup.DismissAsync(ViewOptionsOverlay);
        UpdateToolbar();
        if (restoreFocus) ViewOptionsButton.Focus();
        return true;
    }

#if WINDOWS || MACCATALYST
    internal void DismissPopupsOutside(NativeView? source)
    {
        if (_viewOptionsOpen && !MainPage.IsNativeDescendant(source, ViewOptionsPopup) &&
            !MainPage.IsNativeDescendant(source, ViewOptionsButton))
            DismissViewOptions(restoreFocus: false);
        if (_cardMenuAccount.HasValue && !MainPage.IsNativeDescendant(source, CardMenu))
            DismissCardMenu(restoreFocus: false);
    }
#endif
}
