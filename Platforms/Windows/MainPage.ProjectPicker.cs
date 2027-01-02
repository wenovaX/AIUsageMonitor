#if WINDOWS_PROJECTS
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;
using Microsoft.Maui.Platform;
using WinXaml = Microsoft.UI.Xaml;
using U = Microsoft.UI.Xaml.Controls;
using Anim = Microsoft.UI.Xaml.Media.Animation;
using Ink = Microsoft.UI.Xaml.Media.SolidColorBrush;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;
using System.Globalization;

namespace AIUsageMonitor;

public partial class MainPage
{
    private async Task<int?> PickAgentAccountAsync(AgentChoice[] accounts, bool quick, bool anonymous)
    {
        if (_platformWindow?.Content?.XamlRoot is not { } root || IsAnonymousMode != anonymous) return null;
        var now = DateTimeOffset.Now;
        var sheet = new WindowsProjectSheet(root, anonymous, LocalizationManager.Text("picker.title"),
            LocalizationManager.Text(quick ? "projects.quick" : "projects.run"), accountCount: accounts.Length);
        // Only the same display projection as the Mac sheet enters the native controls.
        var choice = await sheet.PickAccountAsync(accounts.Select(a => PickerRow(a, anonymous, now)).ToArray());
        return IsAnonymousMode == anonymous ? choice : null;
    }

    private async Task<string[][]?> ChooseAgentProjectAsync(TerminalTarget? target, string display, string[][] recent,
        string mode, Project? edit = null, int recentCount = 0)
    {
        if (_platformWindow is not { Content.XamlRoot: { } root } window) return null;
        bool anonymous = IsAnonymousMode;
        var title = target == null ? LocalizationManager.Text(edit == null ? "agent.add" : "projects.edit")
            : LocalizationManager.Format("agent.title", target.Provider.Label());
        var subtitle = anonymous || target == null || string.IsNullOrWhiteSpace(target.Email) || display == target.Email
            ? display : $"{display}   ·   {target.Email}";
        var sheet = new WindowsProjectSheet(root, anonymous, title, subtitle, target?.Provider);
        var answer = await sheet.ChooseAsync(window.AppWindow.Id, target?.Provider, recent, mode, edit, recentCount);
        return IsAnonymousMode == anonymous ? answer : null;
    }

    private sealed partial class WindowsProjectSheet
    {
        private readonly Dictionary<string, Ink> _brushes = [];
        private readonly U.ContentDialog _dialog;
        private readonly U.Grid _body;
        private readonly bool _anonymous;
        private static string T(string key) => LocalizationManager.Text(key);
        private static bool UsesAgy(AiProvider? provider) => provider is AiProvider.Antigravity or AiProvider.GeminiApi;

        private readonly WindowsAgentArt _art;
        private readonly U.TextBlock _count;
        private const double PickerToolbar = 46, AccountHeight = 118, CardGap = 8;
        private const double AccountPitch = AccountHeight + CardGap;

        // Budget whole rows before assigning the scroll viewport. A partially visible
        // account could hide the only usage or connection warning on its last line.
        private static double AccountPickerHeight(double available, int total, int columns)
        {
            int capacity = Math.Clamp((int)Math.Floor((available - 168 - PickerToolbar) / AccountPitch), 1, 4);
            return PickerToolbar + Math.Clamp((total + columns - 1) / columns, 1, capacity) * AccountPitch;
        }

        internal WindowsProjectSheet(WinXaml.XamlRoot root, bool anonymous, string title, string subtitle,
            AiProvider? provider = null, int? accountCount = null)
        {
            _anonymous = anonymous;
            _art = new(!UsesAgy(provider));
            bool accounts = accountCount.HasValue;
            double width = Math.Clamp(root.Size.Width - 112, 240, accounts ? 602 : 456);
            int columns = width >= 510 ? 2 : 1;
            _body = new U.Grid
            {
                Width = width,
                Height = accounts ? AccountPickerHeight(root.Size.Height, accountCount.GetValueOrDefault(), columns)
                    : Math.Clamp(root.Size.Height - 234, 211, 325),
                RowSpacing = 10
            };
            // Reserve the counter and header independently of filtering and navigation.
            _count = Text("", "TextSecondary", 12, true);
            _count.MinWidth = accounts ? 48 : 0;
            _count.TextAlignment = WinXaml.TextAlignment.Right;
            var close = Remove(T("common.cancel"), T("common.cancel"), () => _dialog!.Hide());
            var heading = new U.StackPanel { Spacing = 1 };
            heading.Children.Add(Text(title, "TextPrimary", 18, true));
            heading.Children.Add(Text(subtitle, _art.Accent, 12));
            var header = Pair(Pair(Leading(_art.Badge(38, accounts), heading), _count), close);
            header.Padding = new WinXaml.Thickness(0, 2, 0, 6);
            header.Width = width;
            header.Background = WindowsAgentArt.Glow(_art.Accent, .1f, .19, .48, .24, .53);
            _dialog = new U.ContentDialog
            {
                XamlRoot = root, Title = header, Content = _body,
                Background = Brush("Canvas"), Foreground = Brush("TextPrimary")
            };
            // The outer host spans the window to center the sheet. Limit only the inner surface.
            _dialog.Resources["ContentDialogMaxWidth"] = width + 56;
            AutomationProperties.SetName(_dialog, title);
            if (accounts) return;
            _dialog.DefaultButton = U.ContentDialogButton.Primary;
            _dialog.Resources["ButtonBackground"] = WindowsAgentArt.Tint(_art.Accent, .09f);
            _dialog.Resources["ButtonForeground"] = Brush(_art.Accent);
            _dialog.Resources["ButtonBackgroundPointerOver"] = WindowsAgentArt.Tint(_art.Accent, .18f);
            _dialog.Resources["ButtonBorderBrushPointerOver"] = WindowsAgentArt.Tint(_art.Accent, .4f);
            _dialog.Resources["ButtonBackgroundPressed"] = WindowsAgentArt.Tint(_art.Accent, .25f);
            _dialog.Resources["AccentButtonBorderBrush"] = WindowsAgentArt.Tint(_art.Spark, .43f);
            _dialog.Resources["AccentButtonBorderBrushPointerOver"] = WindowsAgentArt.Tint(_art.Spark, .85f);
            _dialog.Resources["AccentButtonBackgroundPressed"] = WindowsAgentArt.Wash(_art.Start, _art.End, .78f, .78f);
            _dialog.Resources["AccentButtonForegroundPressed"] = Brush(WindowsAgentArt.Ink);
            _dialog.Resources["AccentButtonBackground"] = WindowsAgentArt.Wash(_art.Start, _art.End);
            _dialog.Resources["AccentButtonBackgroundPointerOver"] = WindowsAgentArt.Wash(_art.End, _art.Start);
            _dialog.Resources["AccentButtonForeground"] = Brush(WindowsAgentArt.Ink);
            _dialog.Resources["AccentButtonForegroundPointerOver"] = Brush(WindowsAgentArt.Ink);
        }

        private static U.Grid Leading(WinXaml.FrameworkElement icon, WinXaml.FrameworkElement line)
        {
            var pair = Pair(icon, line);
            pair.ColumnDefinitions[0].Width = WinXaml.GridLength.Auto;
            pair.ColumnDefinitions[1].Width = new WinXaml.GridLength(1, WinXaml.GridUnitType.Star);
            return pair;
        }

        private Ink Brush(string role)
        {
            if (!_brushes.TryGetValue(role, out var cached))
            {
                var color = role.StartsWith('#') ? Microsoft.Maui.Graphics.Color.FromArgb(role) : AppPalette.Get(role);
                _brushes[role] = cached = new(color.ToWindowsColor());
            }
            return cached;
        }

        private U.TextBlock Text(string value, string role = "TextSecondary", double size = 13, bool bold = false) =>
            new()
            {
                Text = value, Foreground = Brush(role), FontSize = size, TextTrimming = WinXaml.TextTrimming.CharacterEllipsis,
                FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                VerticalAlignment = WinXaml.VerticalAlignment.Center
            };

        private static U.Grid Pair(WinXaml.FrameworkElement first, WinXaml.FrameworkElement second)
        {
            var pair = new U.Grid { ColumnSpacing = 8 };
            pair.ColumnDefinitions.Add(new() { Width = new WinXaml.GridLength(1, WinXaml.GridUnitType.Star) });
            pair.ColumnDefinitions.Add(new() { Width = WinXaml.GridLength.Auto });
            U.Grid.SetColumn(second, 1);
            pair.Children.Add(first);
            pair.Children.Add(second);
            return pair;
        }

        private void Add(WinXaml.FrameworkElement child, bool fill = false)
        {
            U.Grid.SetRow(child, _body.RowDefinitions.Count);
            _body.RowDefinitions.Add(new() { Height = fill ? new WinXaml.GridLength(1, WinXaml.GridUnitType.Star) : WinXaml.GridLength.Auto });
            _body.Children.Add(child);
        }

        private static U.ScrollViewer Scroller(WinXaml.FrameworkElement list) => new()
        {
            Content = list, HorizontalContentAlignment = WinXaml.HorizontalAlignment.Stretch, Padding = new WinXaml.Thickness(0, 0, 12, 0),
            HorizontalScrollMode = U.ScrollMode.Disabled, HorizontalScrollBarVisibility = U.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = U.ScrollBarVisibility.Auto
        };

        private U.Button Row(WinXaml.FrameworkElement content, string accessible)
        {
            var button = new U.Button
            {
                Content = content, Background = Brush("Surface"), BorderBrush = Brush("Outline"),
                CornerRadius = new WinXaml.CornerRadius(11), Padding = new WinXaml.Thickness(12, 8, 12, 8),
                HorizontalAlignment = WinXaml.HorizontalAlignment.Stretch, HorizontalContentAlignment = WinXaml.HorizontalAlignment.Stretch
            };
            button.Resources["ButtonBackgroundPointerOver"] = WindowsAgentArt.Tint(_art.Accent, .18f);
            button.Resources["ButtonBorderBrushPointerOver"] = WindowsAgentArt.Tint(_art.Accent, .42f);
            button.Resources["ButtonBackgroundPressed"] = WindowsAgentArt.Tint(_art.Accent, .26f);
            AutomationProperties.SetName(button, accessible);
            return button;
        }

        private U.Grid ProjectLine(string title, string? path, bool recent, bool folder = false, bool primary = false)
        {
            var text = new U.StackPanel { Spacing = 2 };
            text.Children.Add(Text(title, primary ? _art.Accent : "TextPrimary", folder ? 13 : 14, true));
            if (path != null) text.Children.Add(Text(path, "TextMuted", 12));
            var icon = new U.Border
            {
                Width = 34, Height = 34, Background = WindowsAgentArt.Tint(_art.Accent, .12f),
                CornerRadius = new WinXaml.CornerRadius(10),
                Child = new U.FontIcon
                {
                    Glyph = recent ? "\uE823" : "\uE8B7", Foreground = Brush(_art.Accent), FontSize = 17
                }
            };
            if (folder) return Leading(icon, text);
            return Pair(Leading(icon, text), new U.FontIcon { Glyph = "\uE76C", FontSize = 11, Foreground = Brush("TextMuted") });
        }

        private U.StackPanel Welcome(string title, string message)
        {
            var heading = Text(title, "TextPrimary", 17, true);
            var note = Text(message);
            heading.TextAlignment = note.TextAlignment = WinXaml.TextAlignment.Center;
            note.TextWrapping = WinXaml.TextWrapping.Wrap;
            return new U.StackPanel
            {
                Spacing = 6, VerticalAlignment = WinXaml.VerticalAlignment.Center,
                Children = { _art.WorkspaceEmblem(), heading, note }
            };
        }

        private static U.Button Remove(string label, string hint, Action click)
        {
            var button = new U.Button
            {
                Content = new U.FontIcon { Glyph = "\uE711", FontSize = 11 }, Width = 32, Height = 32,
                Padding = new WinXaml.Thickness(0), CornerRadius = new WinXaml.CornerRadius(16),
                BorderThickness = new WinXaml.Thickness(0)
            };
            AutomationProperties.SetName(button, label);
            U.ToolTipService.SetToolTip(button, hint);
            button.Click += (_, _) => click();
            return button;
        }

        private static U.TextBox Input(string label, string text = "")
        {
            var input = new U.TextBox
            {
                PlaceholderText = label, Text = text, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false
            };
            AutomationProperties.SetName(input, label);
            return input;
        }

        // Results use the same mode, selected project ID, folders and forgotten IDs as the Mac sheet.
        internal async Task<string[][]?> ChooseAsync(Microsoft.UI.WindowId window, AiProvider? provider,
            string[][] recent, string mode, Project? edit, int recentCount)
        {
            bool browse = mode == "recent";
            var forgotten = new HashSet<string>();
            var folders = new List<string>();
            // As on Mac, an empty project ID seeds the Save form without launching a session.
            var draft = mode == "edit" && edit == null && recent.Length > 0;
            if (draft && (_anonymous || recent is not [["", _, _]])) return null;
            var name = Input(T("projects.name"), draft ? recent[0][1] : edit?.Name ?? "");
            var description = Input(T("projects.note"), edit?.Description ?? "");
            var badge = new U.ComboBox { Width = 78 };
            foreach (var (mark, tone) in ProjectsTabView.Badges) badge.Items.Add(Text(mark, tone, 17));
            badge.SelectedIndex = edit?.Badge ?? 0;
            U.ToolTipService.SetToolTip(badge, T("projects.style"));
            AutomationProperties.SetName(badge, T("projects.style"));
            var hint = Text("", size: 12);
            hint.TextWrapping = WinXaml.TextWrapping.Wrap;
            hint.MinHeight = 54;
            var list = new U.StackPanel { Spacing = 5 };
            var folderTitle = Text("", "TextPrimary", bold: true);
            var add = new U.Button
            {
                Content = "＋ " + T("agent.extra"), Foreground = Brush(_art.Accent),
                CornerRadius = new WinXaml.CornerRadius(9), FontSize = 13
            };
            var editor = Pair(name, badge);
            name.Loaded += (_, _) => name.Focus(WinXaml.FocusState.Programmatic);
            var folderHeader = Pair(folderTitle, add);
            var viewport = Scroller(list);
            string selected = "";
            string current = mode;
            bool closed = false;
            bool form = false;
            double capacity = _body.Height;
            Anim.Storyboard? transition = null;

            void ShowHint(string message, bool warning = false)
            {
                hint.Foreground = Brush(warning ? "Warning" : "TextSecondary");
                hint.Text = message;
            }

            void FadeBody()
            {
                transition?.Stop();
                if (_body.IsLoaded && CardMotion.Enabled)
                {
                    if (transition == null)
                    {
                        var fade = new Anim.DoubleAnimation
                        {
                            From = .62, To = 1, Duration = TimeSpan.FromMilliseconds(140), FillBehavior = Anim.FillBehavior.Stop
                        };
                        Anim.Storyboard.SetTarget(fade, _body);
                        Anim.Storyboard.SetTargetProperty(fade, nameof(_body.Opacity));
                        transition = new Anim.Storyboard { Children = { fade } };
                    }
                    transition.Begin();
                }
            }

            void RefreshFolders(bool revealLast = false)
            {
                list.Children.Clear();
                folderTitle.Text = folders.Count == 0 ? T("projects.empty") :
                    $"{T("agent.folders")}   {folders.Count} / {TerminalProjects.MaxFolders}";
                add.IsEnabled = (form || folders.Count > 0) && folders.Count < TerminalProjects.MaxFolders;
                for (int i = 0; i < folders.Count; i++)
                {
                    int index = i;
                    var path = folders[i];
                    var title = FolderName(path);
                    var label = ProjectLine(title, _anonymous ? null : path, recent: false, folder: true, primary: i == 0);
                    if (!_anonymous) U.ToolTipService.SetToolTip(label, path);
                    var line = !form && i == 0 ? label : Pair(label, Remove(
                        $"{T("agent.remove")} {title}", T("agent.remove"), () =>
                        {
                            folders.RemoveAt(index);
                            FadeBody();
                            RefreshFolders();
                        }));
                    list.Children.Add(line);
                    if (revealLast && i == folders.Count - 1)
                        line.Loaded += (_, _) => line.StartBringIntoView(new WinXaml.BringIntoViewOptions
                        {
                            AnimationDesired = CardMotion.Enabled, VerticalAlignmentRatio = 1
                        });
                }
                string message = folders.Count == 0 ? T(form ? "projects.optional" : "projects.private") :
                    current == "edit" ? T("projects.shared") : T(folders.Count == 1 ? "agent.hint" : "agent.multiple");
                if (current != "edit" && folders.Count > 1) message += "\n" + T("projects.accountExtras");
                ShowHint(message);
            }

            void AddFolders(string[] selectedPaths)
            {
                var added = selectedPaths.Except(folders, StringComparer.OrdinalIgnoreCase).ToArray();
                if (added.Length == 0) return;
                if (folders.Count + added.Length > TerminalProjects.MaxFolders)
                {
                    ShowHint(LocalizationManager.Format("agent.limit", TerminalProjects.MaxFolders), warning: true);
                    return;
                }
                folders.AddRange(added);
                FadeBody();
                RefreshFolders(revealLast: true);
            }

            add.Click += (_, _) =>
            {
                _dialog.IsPrimaryButtonEnabled = _dialog.IsSecondaryButtonEnabled = add.IsEnabled = false;
                try
                {
                    var picked = WindowsProjectFolders.Pick(window, T("workspace.choose_project"));
                    if (!closed) AddFolders(picked);
                }
                catch (Exception ex)
                {
                    Log.Error($"Folder picker failed ({ex.GetType().Name})");
                    if (!closed) ShowHint(T("errors.terminal_folder"), warning: true);
                }
                finally
                {
                    if (!closed)
                    {
                        _dialog.IsPrimaryButtonEnabled = _dialog.IsSecondaryButtonEnabled = true;
                        add.IsEnabled = folders.Count < TerminalProjects.MaxFolders;
                    }
                }
            };

            void Show(string next, string[]? row = null)
            {
                // Size by task, never by live edits or the number of forgotten entries.
                _body.Height = Math.Min(capacity, next switch
                {
                    "quick" => 191,
                    "recent" => Math.Max(183, 40 + 60 * recent.Length),
                    "launch" => 258,
                    _ => 305
                });
                FadeBody();
                _body.Children.Clear();
                _body.RowDefinitions.Clear();
                list.Children.Clear();
                folders.Clear();
                if (next == "recent" && current == "create")
                {
                    name.Text = description.Text = "";
                    badge.SelectedIndex = 0;
                }
                current = next;
                selected = row?.FirstOrDefault() ?? "";
                if (row != null) folders.AddRange(row.Skip(2));
                form = next is "create" or "edit";
                if (next == "recent")
                {
                    _dialog.PrimaryButtonText = "▶  " + T("projects.quick");
                    _dialog.SecondaryButtonText = "＋  " + T("agent.add");
                    for (int i = 0; i < recent.Length; i++)
                    {
                        var project = recent[i];
                        if (forgotten.Contains(project[0])) continue;
                        var path = project.Length > 2
                            ? _anonymous ? FolderName(project[2]) : project[2] : T("projects.empty");
                        var item = Row(ProjectLine(project[1], path, i < recentCount), $"{project[1]}, {path}");
                        if (!_anonymous && project.Length > 2) U.ToolTipService.SetToolTip(item, path);
                        item.Click += (_, _) => Show("launch", project);
                        list.Children.Add(i >= recentCount ? item : Pair(item, Remove(
                            $"{T("agent.forget")} {project[1]}", T("agent.forget_hint"), () =>
                            {
                                forgotten.Add(project[0]);
                                Show("recent");
                            })));
                    }
                    if (list.Children.Count == 0)
                    {
                        Add(Welcome(T("agent.start"), T("agent.choose")), fill: true);
                        return;
                    }
                    Add(Text(T(recent.Length == recentCount ? "agent.projects" : "projects.nav"), "TextPrimary", 15, true));
                    Add(viewport, fill: true);
                    return;
                }

                _dialog.PrimaryButtonText = (next == "edit" ? "" : "▶  ") + T(next switch
                {
                    "edit" => "projects.save",
                    "create" => "projects.create",
                    _ => UsesAgy(provider) ? "workspace.launch_agy" : "workspace.launch_codex"
                });
                _dialog.SecondaryButtonText = browse ? "‹  " + T("projects.back") : "";
                if (form)
                {
                    Add(editor);
                    Add(description);
                }
                else if (next == "quick")
                {
                    Add(Welcome(T("projects.quick"), T("projects.scratch")), fill: true);
                    return;
                }
                else Add(Text(row?[1] ?? T("projects.quick"), "TextPrimary", 16, true));
                Add(folderHeader);
                Add(viewport, fill: true);
                Add(hint);
                RefreshFolders();
            }

            bool Confirm()
            {
                if (current == "recent")
                {
                    Show("quick");
                    return false;
                }
                if (!form || !string.IsNullOrWhiteSpace(name.Text)) return true;
                ShowHint(T("projects.required"), warning: true);
                name.Focus(WinXaml.FocusState.Programmatic);
                return false;
            }

            void Navigate() => Show(current == "recent" ? "create" : "recent");
            Show(mode == "selected" ? "launch" : mode, mode is "selected" or "edit" ? recent.FirstOrDefault() : null);
            _dialog.PrimaryButtonClick += (_, e) => e.Cancel = !Confirm();
            _dialog.SecondaryButtonClick += (_, e) =>
            {
                e.Cancel = true;
                Navigate();
            };
#if DOCUMENTATION_PREVIEW
            _checkSheet = () => CheckNavigationAsync(mode, draft, () => current, Navigate, Confirm,
                AddFolders, folders, name, description, badge, hint, viewport, () => Show("launch", recent[0]));
#endif
            var result = await WindowsDialogs.TryShowAsync(_dialog);
            closed = true;
            transition?.Stop();
            if (result == null) return null;
            if (result != U.ContentDialogResult.Primary)
                return forgotten.Count == 0 ? null : [["cancel", "", "", "", "0"], [], [.. forgotten]];
            return [[current, selected, name.Text.Trim(), description.Text.Trim(),
                badge.SelectedIndex.ToString(CultureInfo.InvariantCulture)], [.. folders], [.. forgotten]];
        }

        private static string FolderName(string path)
        {
            var leaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            return leaf.Length == 0 ? T("agent.folders") : leaf;
        }
    }
}
#endif
