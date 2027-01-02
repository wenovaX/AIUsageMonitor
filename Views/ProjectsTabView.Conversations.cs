#if MAC_PERSONAL || WINDOWS_PROJECTS
using System.Globalization;
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using Microsoft.Maui.Controls.Shapes;

namespace AIUsageMonitor.Views;

internal sealed partial class ProjectsTabView
{
    private ConversationPicker? _conversations;

    private async Task OpenConversationsAsync(Project item)
    {
        if (item.RootPath == null || _conversations != null || _discovery != null) return;
        if (_page.IsAnonymousMode)
        {
            await _page.DisplayAlertAsync(LocalizationManager.Text("external_chats.title"),
                LocalizationManager.Text("external_chats.private"), LocalizationManager.Text("common.ok"));
            return;
        }
        ++_generation;
        Content = _conversations = new ConversationPicker(this, item);
        _conversations.Scan();
    }

    private void CloseConversations()
    {
        if (_conversations is not { } picker) return;
        _conversations = null;
        picker.Discard();
        Content = _projectsLayout;
    }

    // Rechecked before resuming the original or starting a separate chat with context.
    internal bool IsExternalSelection(ExternalConversationSession session, ExternalConversationRow row) =>
        _conversations is { } picker && picker.IsLaunching(session, row);

    private sealed class ConversationPicker : Grid
    {
        private const int PageSize = 20;
        private readonly ProjectsTabView _owner;
        private readonly Project _project;
        private readonly int _visit;
        private readonly ExternalConversationList _list = new();
        private readonly Entry _search = new() { Placeholder = T("external_chats.search"), FontSize = Points(15),
            IsTextPredictionEnabled = false, IsSpellCheckEnabled = false, ClearButtonVisibility = ClearButtonVisibility.WhileEditing };
        private readonly Label _status = Text("", 14, "TextSecondary");
        private readonly Label _notice = Text("", 16, "TextSecondary");
        private readonly Button _back, _rescan, _previous, _next, _resume;
        private readonly ScrollView _viewport;
        private readonly VerticalStackLayout _rows = new() { Spacing = Points(7), Padding = new Thickness(0, 0, Points(12), 0) };
        private readonly Dictionary<Choice, (Border Card, Button Button)> _visible = [];
        private sealed record Choice(ExternalConversationRow Row, int Number, string Title, string Source,
            CodexMatchCaption? Match)
        {
            internal string Summary => Match is { } match ? $"{match.AccountLabel}  ·  {Title}" : Title;
            internal string Detail => Row switch
            {
                { AccountMismatch: false } =>
                    Row.UpdatedAt.ToLocalTime().ToString("G", CultureInfo.GetCultureInfo(LocalizationManager.ActiveLanguage)),
                { CanTransfer: true } => T("external_chats.context_hint"),
                { IsBusy: true, ContextAvailable: true } => "",
                { MatchState: CodexMatchState.Matched } when Match != null => T("external_chats.switch_codex"),
                _ => T("external_chats.switch_account")
            };
            public override string ToString() => nameof(Choice);
        }
        private Choice[] _all = [], _matches = [];
        private int _offset;
        private CancellationTokenSource? _scan, _opening;
        private ExternalConversationSession? _session;
        private bool _launching, _unavailable;

        private static string T(string key) => LocalizationManager.Text(key);
        private bool Active => _owner._conversations == this && !_owner._page.IsAnonymousMode &&
            _owner._page.IsProjectVisit(_owner, _visit);

        internal bool IsLaunching(ExternalConversationSession session, ExternalConversationRow row) =>
            Active && _launching && _scan == null && ReferenceEquals(session, _session) &&
            _list.Selected == row && row.CanSelect;

        internal ConversationPicker(ProjectsTabView owner, Project item)
        {
            _owner = owner;
            _project = item;
            _visit = owner._page.ProjectVisit;
            Padding = owner._projectsLayout.Padding;
            RowSpacing = Points(12);
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto),
                new(GridLength.Star), new(GridLength.Auto)];

            var header = Columns(GridLength.Auto, GridLength.Star, GridLength.Auto);
            _back = Command("‹  " + T("projects.back"), owner.CloseConversations);
            _rescan = Command(T("discovery.rescan"), Scan);
            header.Add(_back);
            string title = T("external_chats.title");
            if (SafeTitle(item.Name) is { } name) title += "  ·  " + name;
            header.Add(Text(title, 22, "TextPrimary", true), 1);
            header.Add(_rescan, 2);
            this.Add(header);
            var hint = Text(T("external_chats.hint"), 14, "TextSecondary");
            hint.LineBreakMode = LineBreakMode.WordWrap;
            hint.MaxLines = 2;
            this.Add(hint, 0, 1);
            _search.SetDynamicResource(Entry.TextColorProperty, "TextPrimary");
            _search.SetDynamicResource(Entry.PlaceholderColorProperty, "TextSecondary");
            _search.TextChanged += SearchChanged;
            this.Add(_search, 0, 2);
#if WINDOWS_PROJECTS
            _viewport = new ProjectViewport { Content = _rows };
#else
            _viewport = new ScrollView { Content = _rows };
#endif
            this.Add(_viewport, 0, 3);
            _notice.HorizontalTextAlignment = TextAlignment.Center;
            _notice.LineBreakMode = LineBreakMode.WordWrap;
            _notice.MaxLines = 4;
            this.Add(_notice, 0, 3);

            var footer = Columns(GridLength.Star, GridLength.Auto, GridLength.Auto, GridLength.Auto);
            footer.Add(_status);
            _previous = Command("‹", () => ShowPage(_offset - PageSize));
            _next = Command("›", () => ShowPage(_offset + PageSize));
            SemanticProperties.SetDescription(_previous, T("external_chats.previous"));
            SemanticProperties.SetDescription(_next, T("external_chats.next"));
            _resume = owner.ActionButton(T("external_chats.resume"), ResumeAsync, true);
            // Reserve the longer context action before the first selection.
            _resume.WidthRequest = Points(LocalizationManager.ActiveLanguage == "ko" ? 142 : 204);
            footer.Add(_previous, 1);
            footer.Add(_next, 2);
            footer.Add(_resume, 3);
            this.Add(footer, 0, 4);
            UpdateActions();
        }

        private Button Command(string label, Action action) =>
            _owner.ActionButton(label, () => { if (Active && !_launching) action(); return Task.CompletedTask; });

        internal void Discard()
        {
            _session = null;
            _search.TextChanged -= SearchChanged;
            _search.Text = "";
            _list.Replace([], anonymous: true);
            _all = _matches = [];
            _visible.Clear();
            _rows.Clear();
            _status.Text = "";
            _resume.IsEnabled = false;
            _resume.Text = T("external_chats.resume");
            _scan?.Cancel();
            _opening?.Cancel();
        }

        internal void Scan()
        {
            if (!Active || _scan != null || _launching || DocumentationPreview.Enabled) return;
            _scan = new();
            _all = [];
            _unavailable = false;
            Filter();
            _ = LoadAsync(_scan);
        }

        private async Task LoadAsync(CancellationTokenSource scan)
        {
            try
            {
                var token = scan.Token;
                var session = _session ??= _owner._page.CreateExternalSession();
                var rows = await Task.Run(() => session.ListAsync(_project.RootPath!, token), token);
                if (!Active || token.IsCancellationRequested) return;
                ReplaceRows(rows);
            }
            catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Log.Error($"External chat list failed ({ex.GetType().Name})");
                _list.Replace([], anonymous: true);
                _unavailable = true;
            }
            finally
            {
                _scan = null;
                scan.Dispose();
                if (Active) Filter();
            }
        }

        private void ReplaceRows(ExternalConversationRow[] rows)
        {
            _list.Replace(rows, _owner._page.IsAnonymousMode);
            _all = _list.Rows.Select((row, i) => Present(row, i + 1)).ToArray();
        }

        private static string? SafeTitle(string? title) => ExternalConversationRow.SafeLabel(title);

        private CodexMatchCaption? Describe(ExternalConversationRow row, bool selected)
        {
            // A verified original login works even without a registered AI Deck account.
            if (row.MatchState is not { } state || !row.AccountMismatch && state != CodexMatchState.Matched)
                return null;
            return CodexMatchPresenter.Describe(new(state, row.RegisteredNickname, row.IsBusy, row.CanSelect, selected),
                _owner._page.IsAnonymousMode, SafeTitle, T);
        }

        private Choice Present(ExternalConversationRow row, int number)
        {
            var match = Describe(row, false);
            // Search, spoken descriptions and the footer use the same masked presentation.
            var title = row.AccountMismatch ? T("external_chats.other_account") :
                SafeTitle(row.Title) ?? T("external_chats.untitled");
            return new(row, number, title, row.Key.Source switch
            {
                ExternalConversationSource.CodexAppOrIde => "Codex App / IDE",
                ExternalConversationSource.CodexCli => "Codex CLI",
                ExternalConversationSource.AntigravityCli => "Antigravity CLI",
                _ => throw new InvalidDataException()
            }, match);
        }

        private void SearchChanged(object? sender, TextChangedEventArgs e) => Filter();

        private void Filter()
        {
            var query = _search.Text?.Trim() ?? "";
            _matches = query.Length == 0 ? _all : _all.Where(x => x.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || x.Source.Contains(query, StringComparison.OrdinalIgnoreCase)
                || x.Match?.AccountLabel.Contains(query, StringComparison.OrdinalIgnoreCase) == true).ToArray();
            int selected = _list.Selected is { } row ? Array.FindIndex(_matches, x => x.Row == row) : -1;
            ShowPage(selected < 0 ? 0 : selected / PageSize * PageSize);
        }

        private void ShowPage(int offset)
        {
            if (offset < 0 || offset > 0 && offset >= _matches.Length) return;
            _offset = offset;
            var page = _matches.AsSpan(offset, Math.Min(PageSize, _matches.Length - offset));
            _notice.IsVisible = page.Length == 0;
            _notice.Text = T(_scan != null ? "external_chats.loading" : _unavailable ? "external_chats.unavailable" :
                _all.Length == 0 ? "external_chats.empty" : "external_chats.no_match");
            foreach (var old in _visible.Keys.ToArray())
            {
                if (page.Contains(old)) continue;
                _rows.Remove(_visible[old].Card);
                _visible.Remove(old);
            }
            for (int i = 0; i < page.Length; i++)
            {
                var choice = page[i];
                if (_visible.ContainsKey(choice)) continue;
                var entry = Row(choice);
                _visible.Add(choice, entry);
                _rows.Insert(i, entry.Card);
            }
            // A hidden result must never be a launch target. During a rescan the
            // model retains the old selection until the new snapshot is verified.
            if (_scan == null && _list.Selected != null && !_visible.Keys.Any(x => x.Row == _list.Selected))
                _list.ClearSelection();
            if (_viewport.ScrollY > 0) _ = _viewport.ScrollToAsync(0, 0, false);
            UpdateActions();
        }

        private (Border Card, Button Button) Row(Choice choice)
        {
            bool agy = choice.Row.Key.Source == ExternalConversationSource.AntigravityCli;
            var grid = Columns(GridLength.Auto, GridLength.Star, GridLength.Auto);
            var index = Text(choice.Number.ToString("00", CultureInfo.InvariantCulture), 14, "TextMuted");
            grid.Add(index);
            var lines = new VerticalStackLayout { Spacing = Points(4), VerticalOptions = LayoutOptions.Center };
            lines.Add(Text(choice.Row.AccountMismatch ? choice.Summary : choice.Title, 17, "TextPrimary", true));
            var account = choice.Row.AccountMismatch ? null : choice.Match?.AccountLabel;
            var info = account == null ? Columns(GridLength.Auto, GridLength.Star)
                : Columns(GridLength.Auto, GridLength.Auto, GridLength.Star);
            info.Add(Text(choice.Source, 14, agy ? "AntigravityAccent" : "CodexAccent", true));
            info.Add(Text(choice.Detail, 13, "TextSecondary"), 1);
            if (account != null) info.Add(Text(account, 13, "CodexAccent", true), 2);
            lines.Add(info);
            grid.Add(lines, 1);
            var button = Command("", () => Select(choice));
            button.WidthRequest = Points(104);
            grid.Add(button, 2);
            var card = new Border { Content = grid, Padding = new Thickness(Points(14), Points(11)), StrokeThickness = 1,
                StrokeShape = new RoundRectangle { CornerRadius = Points(14) } };
            return (card, button);
        }

        private void Select(Choice choice)
        {
            if (_launching || _scan != null || !_visible.ContainsKey(choice)) return;
            _list.TrySelect(choice.Row.Key, choice.Row.UpdatedAt, choice.Row.BindingId, choice.Row.CanTransfer);
            UpdateActions();
        }

        private void UpdateActions()
        {
            bool ready = !_launching && _scan == null && !_owner._page.IsAnonymousMode;
            _back.IsEnabled = !_launching;
            _rescan.IsEnabled = ready;
            _search.IsEnabled = ready && !_unavailable && _all.Length != 0;
            _previous.IsEnabled = ready && _offset > 0;
            _next.IsEnabled = ready && _offset + PageSize < _matches.Length;
            var summary = _visible.Keys.FirstOrDefault(x => x.Row == _list.Selected);
            var action = summary?.Row is { CanTransfer: true } row
                ? CodexContextPresenter.Describe(row.RegisteredNickname, _owner._page.IsAnonymousMode,
                    ExternalConversationRow.SafeLabel, T)?.Action
                : T("external_chats.resume");
            _resume.IsEnabled = ready && summary?.Row.CanSelect == true && action != null;
            _resume.Text = action ?? T("external_chats.resume");
            _status.Text = _launching ? T("external_chats.opening") :
                summary != null ? $"{summary.Number:00}  ·  {summary.Source}  ·  {summary.Summary}" : _matches.Length == 0 ? "" :
                LocalizationManager.Format("external_chats.count", _offset + 1, Math.Min(_offset + PageSize, _matches.Length), _matches.Length);
            foreach (var (choice, entry) in _visible)
            {
                bool selected = choice.Row == _list.Selected;
                bool agy = choice.Row.Key.Source == ExternalConversationSource.AntigravityCli;
                var (card, button) = entry;
                button.IsEnabled = ready && choice.Row.CanSelect;
                var match = selected ? Describe(choice.Row, true) : choice.Match;
                string label = match?.ButtonLabel ?? T(choice.Row.IsBusy ? "external_chats.busy" :
                    choice.Row.AccountMismatch ? "external_chats.locked" :
                    selected ? "external_chats.selected" : "discovery.select");
                if (button.Text == label) continue;
                button.Text = label;
                var hint = choice.Row.AccountMismatch && choice.Detail is { Length: > 0 } detail ? $"  ·  {detail}" : "";
                SemanticProperties.SetDescription(button,
                    $"{choice.Number:00}  ·  {choice.Source}  ·  {choice.Summary}  ·  {label}{hint}");
                button.SetDynamicResource(BackgroundColorProperty, !selected ? "WorkspaceSelection" : agy ? "AgyLaunchStart" : "CodexLaunchStart");
                button.SetDynamicResource(Button.TextColorProperty, selected ? "AgentLaunchText" : "TextPrimary");
                card.SetDynamicResource(BackgroundColorProperty, selected ? "WorkspaceSelection" : "Surface");
                card.Stroke = selected ? AppPalette.Get(agy ? "AntigravityAccent" : "CodexAccent") : Colors.Transparent;
            }
        }

        private async Task ResumeAsync()
        {
            if (!Active || _launching || _scan != null || _session == null || _list.Selected is not { CanSelect: true } row) return;
            using var opening = new CancellationTokenSource();
            _opening = opening;
            _launching = true;
            UpdateActions();
            try
            {
                bool started = await _owner._page.ResumeExternalAsync(_owner, _project, _session, row, opening.Token);
                if (started && Active) _owner.CloseConversations();
            }
            finally
            {
                _opening = null;
                _launching = false;
                _list.ClearSelection();
                if (Active) UpdateActions();
            }
        }

#if DOCUMENTATION_PREVIEW && WINDOWS_PROJECTS
        internal async Task CheckAsync(Microsoft.UI.Xaml.FrameworkElement root)
        {
            Windows.Foundation.Point Position(View view) =>
                ((Microsoft.UI.Xaml.FrameworkElement)view.Handler!.PlatformView!).TransformToVisual(root).TransformPoint(default);
            void Snapshot(params ExternalConversationRow[] rows)
            {
                ReplaceRows(rows);
                Filter();
            }

            Snapshot();
            await Task.Delay(240);
            if (_resume.IsEnabled || !_notice.IsVisible || _session != null)
                throw new InvalidOperationException("Empty picker must not open a profile.");
            var anchor = (Position(_back), Position(_rescan), Position(_search), Position(_resume));
            var footer = (Position(_previous), Position(_next), _resume.Width, _resume.Height);
            void CheckFooter(string action)
            {
                if (_resume.Text != T(action) ||
                    anchor != (Position(_back), Position(_rescan), Position(_search), Position(_resume)) ||
                    footer != (Position(_previous), Position(_next), _resume.Width, _resume.Height) ||
                    _resume.Handler?.PlatformView is not Microsoft.UI.Xaml.Controls.Button native)
                    throw new InvalidOperationException("Changing the launch action moved the footer.");
                var caption = new Microsoft.UI.Xaml.Controls.TextBlock
                {
                    Text = _resume.Text, FontSize = native.FontSize, FontWeight = native.FontWeight,
                    FontFamily = native.FontFamily
                };
                caption.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                if (caption.DesiredSize.Width + native.Padding.Left + native.Padding.Right +
                    native.BorderThickness.Left + native.BorderThickness.Right > native.ActualWidth + 1)
                    throw new InvalidOperationException("The localized launch action would be clipped.");
            }
            var now = DateTimeOffset.Now;
            bool ko = LocalizationManager.ActiveLanguage == "ko";
            var id = Guid.NewGuid();
            var a = new ExternalConversationRow(new(ExternalConversationSource.CodexAppOrIde, Guid.NewGuid(), id),
                now, ko ? "여행 지도 즐겨찾기" : "Map favorites", false)
                { MatchState = CodexMatchState.Matched, RegisteredNickname = "Atlas Studio", BindingId = Guid.NewGuid() };
            if (_owner._page.IsAnonymousMode)
            {
                var hidden = a with { AccountMismatch = true, ContextAvailable = true };
                Snapshot(a, hidden with { Key = hidden.Key with { Id = Guid.NewGuid() } });
                if (Describe(a, true) != null || Describe(hidden, true) != null ||
                    _all.Length != 0 || _rows.Count != 0 || _resume.IsEnabled || _resume.Text != T("external_chats.resume"))
                    throw new InvalidOperationException("Anonymous mode exposed a registered account.");
                return;
            }
            var b = a with { Key = new(ExternalConversationSource.CodexCli, Guid.NewGuid(), id),
                RegisteredNickname = "sample@example.com" };
            var c = a with { Key = new(ExternalConversationSource.AntigravityCli, Guid.NewGuid(), Guid.NewGuid()),
                MatchState = null, RegisteredNickname = null, BindingId = Guid.Empty,
                Title = ko ? "경로 안내 문구 다듬기" : "Polish route guidance", UpdatedAt = now.AddMinutes(-14), IsBusy = true };
            var d = c with { Key = c.Key with { Id = Guid.NewGuid() }, Title = "sample@example.com", IsBusy = false, UpdatedAt = now.AddDays(-1) };
            Snapshot(a, b, c, d);
            var second = _all[1];
            Select(second);
            await Task.Delay(260);
            CheckFooter("external_chats.resume");
            var column = Position(_visible[second].Button).X;
            if (!_resume.IsEnabled || _list.Selected != b || _visible[_all[2]].Button.IsEnabled ||
                _all[0].Match?.AccountLabel != "Atlas Studio" || _all[2].Match != null ||
                second.Match?.AccountLabel != T("external_chats.registered") ||
                _visible[second].Button.Text != T("external_chats.selected") ||
                SemanticProperties.GetDescription(_visible[second].Button)?.Contains("example.com", StringComparison.Ordinal) != false ||
                _all[3].Title != T("external_chats.untitled") || SafeTitle(@"C:\Example\Atlas") != null ||
                _visible.Values.Any(entry => entry.Card.Bounds.Right > _viewport.Width + 1 ||
                    entry.Button.Width < Points(98) || Math.Abs(Position(entry.Button).X - column) > 1) ||
                anchor != (Position(_back), Position(_rescan), Position(_search), Position(_resume)))
                throw new InvalidOperationException("External chat selection, masking or layout failed.");
            // A mismatch can be busy or idle. Neither may expose the original
            // title in labels, search or accessibility, even with stale input.
            var other = a with { Key = a.Key with { Id = Guid.NewGuid() }, Title = "PrivateFixture",
                MatchState = CodexMatchState.NeedsConnection, RegisteredNickname = "StaleFixture",
                AccountMismatch = true, IsBusy = true, UpdatedAt = now.AddMinutes(-1) };
            var locked = other with { Key = other.Key with { Id = Guid.NewGuid() }, IsBusy = false,
                MatchState = CodexMatchState.Matched, RegisteredNickname = "Paper Plane",
                UpdatedAt = now.AddMinutes(-2) };
            var unknown = other with { Key = other.Key with { Id = Guid.NewGuid() }, IsBusy = false,
                MatchState = CodexMatchState.Unknown, UpdatedAt = now.AddMinutes(-3) };
            Snapshot(a, b, c, d, other, locked, unknown);
            await Task.Delay(260);
            foreach (var item in _all.Where(x => x.Row.AccountMismatch))
            {
                var button = _visible[item].Button;
                var account = item.Row == locked ? "Paper Plane" :
                    T(item.Row == other ? "external_chats.link_required" : "external_chats.unverified");
                var spoken = SemanticProperties.GetDescription(button) ?? "";
                if (button.IsEnabled || item.Title != T("external_chats.other_account") ||
                    item.Match?.AccountLabel != account || !spoken.Contains(account, StringComparison.Ordinal) ||
                    item.Detail != T(item.Row == locked ? "external_chats.switch_codex" : "external_chats.switch_account") ||
                    !spoken.Contains(item.Detail, StringComparison.Ordinal) || spoken.Contains("Fixture", StringComparison.Ordinal) ||
                    Math.Abs(Position(button).X - column) > 1 ||
                    button.Text != T(item.Row.IsBusy ? "external_chats.busy" : "external_chats.locked"))
                    throw new InvalidOperationException("An account mismatch leaked its title or became actionable.");
            }
            if (_all.Count(x => x.Row.AccountMismatch) != 3 ||
                anchor != (Position(_back), Position(_rescan), Position(_search), Position(_resume)))
                throw new InvalidOperationException("Masked entries were dropped or moved the controls.");
            var transfer = locked with { ContextAvailable = true };
            Snapshot(a, b, c, d, other, transfer, unknown);
            var target = _all.Single(x => x.Row == transfer);
            Select(target);
            await Task.Delay(260);
            CheckFooter("external_chats.context_action");
            var launch = _visible[target].Button;
            var description = SemanticProperties.GetDescription(launch) ?? "";
            if (!_resume.IsEnabled || _list.Selected != transfer || transfer.CanResume || !launch.IsEnabled ||
                launch.Text != T("external_chats.selected") || target.Detail != T("external_chats.context_hint") ||
                target.Title != T("external_chats.other_account") || !description.Contains(target.Detail, StringComparison.Ordinal) ||
                !description.Contains("Paper Plane", StringComparison.Ordinal) || description.Contains("Fixture", StringComparison.Ordinal) ||
                _status.Text.Contains("Fixture", StringComparison.Ordinal) || Math.Abs(Position(launch).X - column) > 1)
                throw new InvalidOperationException("Context selection exposed a title, changed alignment or lost its hint.");
            await DocumentationPreview.CaptureAsync(root, "Projects-Chats");
            _search.Text = "Fixture";
            if (_resume.IsEnabled || _rows.Count != 0 || _resume.Text != T("external_chats.resume"))
                throw new InvalidOperationException("A masked title or stale nickname leaked into search.");
            _search.Text = "paper plane";
            if (_matches.Length != 1 || _matches[0].Row != transfer || !_visible[_matches[0]].Button.IsEnabled)
                throw new InvalidOperationException("The context action was not searchable by safe nickname.");
            Select(_matches[0]);
            Snapshot(transfer with { IsBusy = true });
            var busy = _visible[_all[0]].Button;
            if (_resume.IsEnabled || busy.IsEnabled || busy.Text != T("external_chats.busy") || _list.Selected != null)
                throw new InvalidOperationException("A busy chat kept its context action.");
            Snapshot(a, b, c, d, other, locked, unknown);
            await Task.Delay(180);
            CheckFooter("external_chats.resume");
            if (_matches.Length != 1 || _matches[0].Row != locked || _visible[_matches[0]].Button.IsEnabled)
                throw new InvalidOperationException("A registered account was not searchable or bypassed a lock.");
            _search.Text = "";
            Select(_all.Single(x => x.Row == b));
            Snapshot(a, b with { BindingId = Guid.NewGuid() });
            if (_resume.IsEnabled || _list.Selected != null)
                throw new InvalidOperationException("Selection survived a change of account binding.");
            Snapshot(a, b, c);
            Select(_all.Single(x => x.Row == b));
            Snapshot(a, b with { IsBusy = true }, c);
            if (_resume.IsEnabled || _list.Selected != null)
                throw new InvalidOperationException("The selected chat became busy but remained actionable.");
            Snapshot(b with { MatchState = CodexMatchState.Unknown, RegisteredNickname = "StaleFixture" });
            Select(_all[0]);
            if (!_resume.IsEnabled || _all[0].Match != null || _status.Text.Contains("StaleFixture", StringComparison.Ordinal))
                throw new InvalidOperationException("An unverified registration changed original CLI access.");
            Snapshot(a, b, c, d);
            Select(_all[0]);
            _search.Text = "example.com";
            if (_resume.IsEnabled || !_notice.IsVisible || _rows.Count != 0)
                throw new InvalidOperationException("A hidden chat is still selected.");
            _search.Text = "";
            Snapshot(Enumerable.Range(0, PageSize + 1).Select(i => a with
                { Key = a.Key with { Id = Guid.NewGuid() }, UpdatedAt = now.AddHours(-i) }).ToArray());
            Select(_all[0]);
            ShowPage(PageSize);
            await Task.Delay(250);
            if (_resume.IsEnabled || !_previous.IsEnabled || _next.IsEnabled || _rows.Count != 1 ||
                anchor != (Position(_back), Position(_rescan), Position(_search), Position(_resume)))
                throw new InvalidOperationException("External chat paging moved controls or retained a hidden selection.");
            Select(_all[^1]);
            if (!_resume.IsEnabled) throw new InvalidOperationException("Final chat was unreachable.");
            Discard();
            if (_resume.IsEnabled || _rows.Count != 0 || _list.Selected != null || _list.Rows.Count != 0 ||
                _status.Text != "" || _all.Length != 0 || _matches.Length != 0 || _visible.Count != 0)
                throw new InvalidOperationException("A dismissed picker retained a previous chat.");
        }
#endif
    }

#if DOCUMENTATION_PREVIEW && WINDOWS_PROJECTS
    private async Task CheckConversationLayoutAsync(Microsoft.UI.Xaml.FrameworkElement root, Project project)
    {
        var card = (Border)_cards[project.Id].Card;
        var actions = (HorizontalStackLayout)((Grid)card.Content!)[2];
        if (actions.Count != 4 || actions[2] is not Button chats || chats.Text != LocalizationManager.Text("external_chats.title") ||
            actions.Bounds.Right > ((Grid)card.Content).Width + 1)
            throw new InvalidOperationException("Past chats action missing or clipped.");
        ++_generation;
        Content = _conversations = new ConversationPicker(this, project);
        await _conversations.CheckAsync(root);
        CloseConversations();
        await Task.Delay(300);
    }
#endif
}
#endif
