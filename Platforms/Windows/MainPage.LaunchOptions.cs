#if WINDOWS_PROJECTS
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using AIUsageMonitor.Views;
using System.Globalization;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;
using WinXaml = Microsoft.UI.Xaml;
using U = Microsoft.UI.Xaml.Controls;

namespace AIUsageMonitor;

public partial class MainPage
{
    private async Task<TerminalLaunchOptions?> PickLaunchOptionsAsync(AiProvider provider, string subtitle, bool canResume,
        Func<CancellationToken, Task<TerminalModel[]>> loadModels, Func<CancellationToken, Task<TerminalConversation[]>> loadHistory,
        Func<TerminalConversation, CancellationToken, Task> archive, CancellationToken token)
    {
        if (_platformWindow?.Content?.XamlRoot is not { } root || token.IsCancellationRequested) return null;
        bool anonymous = IsAnonymousMode;
        var sheet = new WindowsProjectSheet(root, anonymous, LocalizationManager.Text("launch_options.title"),
            subtitle, provider);
        var options = await sheet.PickLaunchAsync(provider, canResume, loadModels, loadHistory, archive, token);
        return !token.IsCancellationRequested && IsAnonymousMode == anonymous ? options : null;
    }

    private sealed partial class WindowsProjectSheet
    {
        internal async Task<TerminalLaunchOptions?> PickLaunchAsync(AiProvider provider, bool canResume,
            Func<CancellationToken, Task<TerminalModel[]>> loadModels, Func<CancellationToken, Task<TerminalConversation[]>> loadHistory,
            Func<TerminalConversation, CancellationToken, Task> archive, CancellationToken token)
        {
            bool codex = provider is AiProvider.Codex or AiProvider.OpenAiApi;
            bool billed = provider is AiProvider.GeminiApi or AiProvider.OpenAiApi;
            if (!codex && !UsesAgy(provider)) return null;
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
            var ct = lifetime.Token;
            var culture = CultureInfo.GetCultureInfo(LocalizationManager.ActiveLanguage);
            var history = new TerminalConversationChoices(provider, []);
            Task scans = Task.CompletedTask, write = Task.CompletedTask;
            TerminalConversation? pending = null;
            bool saving = false, closed = false;
            bool Active() => !closed && !ct.IsCancellationRequested;
            _dialog.DefaultButton = U.ContentDialogButton.None;
            _dialog.PrimaryButtonText = billed ? T("launch_options.launch_key")
                : T(codex ? "workspace.launch_codex" : "workspace.launch_agy");
            _dialog.CloseButtonText = T("common.cancel");

            U.ComboBox Picker(string label, string first)
            {
                var box = new U.ComboBox
                {
                    HorizontalAlignment = WinXaml.HorizontalAlignment.Stretch, MaxDropDownHeight = 232,
                    CornerRadius = new WinXaml.CornerRadius(9), Height = 36
                };
                AutomationProperties.SetName(box, label);
                box.Items.Add(first);
                box.SelectedIndex = 0;
                return box;
            }

            var model = Picker(T("launch_options.model"), T("launch_options.default"));
            var effort = Picker(T("launch_options.effort"), T("launch_options.effort_default"));
            TerminalModel[] catalog = [];
            TerminalModel? SelectedModel() => model.SelectedIndex > 0 && model.SelectedIndex <= catalog.Length
                ? catalog[model.SelectedIndex - 1] : null;
            var conversation = Picker(T("launch_options.conversation"), T("launch_options.new"));
            var modelState = Text(T("launch_options.loading"), _art.Accent, 12);
            var historyState = Text(T(canResume ? "launch_options.loading" : "launch_options.fresh"), _art.Accent, 12);
            TerminalConversation? SelectedRow() => history.Selected(conversation.SelectedIndex);
            var manage = new U.Button
            {
                Content = T(codex ? "launch_options.archive" : "launch_options.delete"), MinWidth = 76, IsEnabled = false
            };
            var approve = new U.Button
            {
                Content = T(codex ? "launch_options.confirm" : "launch_options.confirm_delete"),
                Foreground = Brush(codex ? "Warning" : "Danger")
            };
            var back = new U.Button { Content = T("projects.back") };
            var confirmActions = new U.StackPanel
            {
                Orientation = U.Orientation.Horizontal, HorizontalAlignment = WinXaml.HorizontalAlignment.Right,
                Spacing = 8, Children = { back, approve }, Visibility = WinXaml.Visibility.Collapsed
            };
            string defaultHint = !canResume ? T("launch_options.new_hint") :
                codex ? T("launch_options.scope") : T("launch_options.resume_hint");
            string WithBilling(string hint) => billed
                ? T(codex ? "launch_options.openai_billing" : "launch_options.billing") + "\n" + hint : hint;
            var message = Text(WithBilling(defaultHint), billed ? "Warning" : "TextSecondary", 13);
            message.TextWrapping = WinXaml.TextWrapping.Wrap;
            var notice = new U.Border
            {
                Padding = new WinXaml.Thickness(12, 9, 12, 9), CornerRadius = new WinXaml.CornerRadius(10),
                Background = WindowsAgentArt.Tint(billed ? "Warning" : _art.Accent, .08f),
                Child = new U.StackPanel { Spacing = 6, Children = { message, confirmActions } }
            };
            // Reserve the fields and the notice area. Loading, confirmation and failure
            // only change their contents, never the positions of the launch controls.
            var fields = new U.StackPanel { Spacing = 7 };
            var modelField = new U.StackPanel { Spacing = 7 };
            modelField.Children.Add(Pair(Text(T("launch_options.model"), "TextPrimary", 14, true), modelState));
            modelField.Children.Add(model);
            var effortField = new U.StackPanel { Spacing = 7, Width = 136 };
            effortField.Children.Add(Text(T("launch_options.effort"), "TextPrimary", 14, true));
            effortField.Children.Add(effort);
            if (_body.Width >= 384)
                fields.Children.Add(Pair(modelField, effortField));
            else
            {
                effortField.Width = double.NaN;
                fields.Children.Add(modelField);
                fields.Children.Add(effortField);
            }
            fields.Children.Add(Pair(Text(T("launch_options.conversation"), "TextPrimary", 14, true), historyState));
            fields.Children.Add(canResume ? Pair(conversation, manage) : conversation);
            fields.Children.Add(notice);
            _body.Height = Math.Min(_body.Height, 267);
            Add(Scroller(fields), fill: true);

            void UpdateButtons()
            {
                if (!Active()) return;
                bool ready = pending == null && !saving;
                model.IsEnabled = ready && model.Items.Count > 1;
                effort.IsEnabled = ready && effort.Items.Count > 1;
                conversation.IsEnabled = ready && conversation.Items.Count > 1;
                manage.IsEnabled = ready && SelectedRow() != null;
                _dialog.IsPrimaryButtonEnabled = ready;
                confirmActions.Visibility = pending != null ? WinXaml.Visibility.Visible : WinXaml.Visibility.Collapsed;
                message.Foreground = Brush(pending != null ? codex ? "Warning" : "Danger" : billed ? "Warning" : "TextSecondary");
            }

            model.SelectionChanged += (_, _) =>
            {
                if (!Active()) return;
                var selectedModel = SelectedModel();
                effort.Items.Clear();
                if (selectedModel == null || selectedModel.HasDefault)
                    effort.Items.Add(T("launch_options.effort_default"));
                if (selectedModel != null)
                    foreach (string level in selectedModel.Efforts)
                        effort.Items.Add(level == "xhigh" ? "XHigh" : char.ToUpperInvariant(level[0]) + level[1..]);
                // Never carry an unsupported level across a model change.
                effort.SelectedIndex = 0;
                UpdateButtons();
            };

            async Task ReadModelsAsync()
            {
                try
                {
                    var models = await loadModels(ct);
                    if (!Active()) return;
                    catalog = models.Where(m => TerminalLaunchOptions.IsValidModel(m.Id))
                        .DistinctBy(m => m.Id, StringComparer.Ordinal).ToArray();
                    foreach (var entry in catalog) model.Items.Add(entry.Id);
                }
                catch (Exception) { /* Leave the CLI default available. */ }
                if (!Active()) return;
                modelState.Text = model.Items.Count > 1 ? "" : T("launch_options.default_only");
                UpdateButtons();
            }

            void SetHistory(IEnumerable<TerminalConversation> verified)
            {
                var next = new TerminalConversationChoices(provider, verified);
                conversation.SelectedIndex = 0;
                while (conversation.Items.Count > 1) conversation.Items.RemoveAt(conversation.Items.Count - 1);
                history = next;
                if (history.HasLatest) conversation.Items.Add(T("launch_options.latest"));
                // Keep same-second rows selectable separately without showing titles or identifiers.
                var seen = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var item in history.Rows)
                {
                    string date = item.UpdatedAt.ToLocalTime().ToString("G", culture);
                    int occurrence = seen[date] = seen.GetValueOrDefault(date) + 1;
                    if (occurrence > 1) date += $" · {occurrence}";
                    conversation.Items.Add(LocalizationManager.Format("launch_options.resume_at", date));
                }
                historyState.Text = history.Rows.Count > 0 ? "" : T("launch_options.empty");
            }

            async Task ReadHistoryAsync()
            {
                if (!canResume) return;
                try
                {
                    var rows = await loadHistory(ct);
                    if (!Active()) return;
                    SetHistory(rows);
                }
                catch (Exception)
                {
                    if (!Active()) return;
                    SetHistory([]);
                    historyState.Text = T("launch_options.history_error");
                }
                UpdateButtons();
            }

            async Task ManageAsync(TerminalConversation row)
            {
                pending = null;
                saving = true;
                message.Text = T(codex ? "launch_options.archiving" : "launch_options.deleting");
                UpdateButtons();
                try
                {
                    // Pass the exact snapshot confirmed by the user so the service can reject stale data.
                    await archive(row, ct);
                    if (!Active()) return;
                    SetHistory(history.Rows.Where(item => item.Id != row.Id));
                    message.Text = WithBilling(T(codex ? "launch_options.archived" : "launch_options.deleted"));
                }
                catch (Exception)
                {
                    if (!Active()) return;
                    // The CLI may have completed a deletion before reporting an error.
                    SetHistory([]);
                    historyState.Text = T("launch_options.history_error");
                    message.Text = WithBilling(T(codex ? "launch_options.archive_error" : "launch_options.delete_error"));
                }
                saving = false;
                UpdateButtons();
            }

            conversation.SelectionChanged += (_, _) =>
            {
                if (Active() && !saving && pending == null) message.Text = WithBilling(defaultHint);
                UpdateButtons();
            };
            manage.Click += (_, _) =>
            {
                if (!Active() || !manage.IsEnabled || SelectedRow() is not { } row) return;
                pending = row;
                message.Text = T(codex ? "launch_options.archive_warning" : "launch_options.delete_warning");
                UpdateButtons();
                back.Focus(WinXaml.FocusState.Programmatic);
            };
            back.Click += (_, _) =>
            {
                if (!Active() || pending == null || saving) return;
                pending = null;
                message.Text = WithBilling(defaultHint);
                UpdateButtons();
                manage.Focus(WinXaml.FocusState.Programmatic);
            };
            approve.Click += (_, _) =>
            {
                if (Active() && !saving && pending is { } row && SelectedRow() == row)
                    write = ManageAsync(row);
            };
#if DOCUMENTATION_PREVIEW
            _checkSheet = () => CheckLaunchChoicesAsync(model, effort, conversation, codex);
#endif
            UpdateButtons();
            _dialog.Opened += (_, _) =>
            {
                if (!Active()) { UiCallback.Run(UiOperation.Dialog, _dialog.Hide); return; }
                scans = Task.WhenAll(ReadModelsAsync(), ReadHistoryAsync());
            };
            _dialog.Closed += (_, _) => closed = true;
            var dispatcher = _dialog.DispatcherQueue;
            using var onCancel = token.Register(() => UiCallback.Run(UiOperation.Dialog, () =>
                dispatcher.TryEnqueue(() =>
                {
                    if (!closed) UiCallback.Run(UiOperation.Dialog, _dialog.Hide);
                })));
            try
            {
                var result = await WindowsDialogs.TryShowAsync(_dialog);
                if (result != U.ContentDialogResult.Primary || ct.IsCancellationRequested || saving || pending != null)
                    return null;
                int selected = conversation.SelectedIndex;
                var selectedRow = history.Selected(selected, forLaunch: true);
                if (selected != 0 && selectedRow == null) return null;
                return model.SelectedIndex == 0 ? new TerminalLaunchOptions(Conversation: selectedRow?.Id)
                    : SelectedModel()?.Choose(effort.SelectedIndex, selectedRow?.Id);
            }
            finally
            {
                // Stop the temporary CLI probes before releasing the account for launch.
                closed = true;
                lifetime.Cancel();
                await Task.WhenAll(scans, write);
            }
        }
    }
}
#endif
