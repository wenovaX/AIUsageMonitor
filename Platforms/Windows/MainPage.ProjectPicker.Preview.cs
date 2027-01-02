#if DOCUMENTATION_PREVIEW && WINDOWS_PROJECTS
using AIUsageMonitor.Localization;
using AIUsageMonitor.Services;
using WinXaml = Microsoft.UI.Xaml;
using U = Microsoft.UI.Xaml.Controls;
using AutomationProperties = Microsoft.UI.Xaml.Automation.AutomationProperties;

namespace AIUsageMonitor;

public partial class MainPage
{
    private static async Task CheckLaunchSheetAsync(WinXaml.XamlRoot root)
    {
        foreach (var provider in new[] { AiProvider.Antigravity, AiProvider.Codex })
        {
            TerminalModel[] models = provider == AiProvider.Codex
                ? [new("sample-code", ["low", "medium", "high", "xhigh"]), new("fixed", [])]
                : TerminalModel.FromAgy("gemini-3.8-flash-high  High\ngemini-3.8-flash-low  Low\ngemini-3.8-flash-medium  Medium\nfixed  Fixed");
            TerminalConversation[] chats = [new(Guid.NewGuid(), DateTimeOffset.Now.AddHours(-2))];
            var sheet = new WindowsProjectSheet(root, false, LocalizationManager.Text("launch_options.title"),
                provider.Label() + (provider == AiProvider.Codex ? " · Cedar" : " · Atlas"), provider);
            await sheet.PreviewAsync("Launch-" + provider, () => sheet.PickLaunchAsync(provider, true,
                _ => Task.FromResult(models), _ => Task.FromResult(chats),
                (_, _) => Task.CompletedTask, default));
        }
    }

    // No launch service, account store, filesystem browser or native project data participates.
    internal static async Task CheckProjectSheetsAsync(WinXaml.XamlRoot root)
    {
        static string T(string key) => LocalizationManager.Text(key);
        // Exercise the native COM contract without showing a dialog or reading user paths.
        WindowsProjectFolders.Pick(root.ContentIslandEnvironment.AppWindowId, T("workspace.choose_project"));
        PickerAccount[] examples =
        [
            new("Codex", "Atlas", "atlas@example.invalid", "Plus", "WorkspaceSelection", "CodexAccent", "", false,
                [new("5h", "3h 21m", "62%", .62, "CodexAccent"), new("7d", "4d 1h", "36%", .36, "CodexSecondary")]),
            new("Antigravity", "Aurora", "", "Pro", "WorkspaceSelection", "AntigravityAccent", "", false,
                [new("7d", "1d 2h", "75%", .75, "AntigravityAccent")]),
            new("Antigravity", "Breeze", "", "Starter", "WorkspaceSelection", "AntigravityAccent", T("picker.link_on_run"), false,
                [new("5h", "32m", "84%", .84, "AntigravityAccent")], LinkOnRun: true),
            new("Codex", "Studio", "", "Free", "WorkspaceSelection", "CodexAccent", T("picker.busy"), true, [])
        ];
        var accounts = new WindowsProjectSheet(root, false, T("picker.title"), T("projects.run"), accountCount: examples.Length);
        await accounts.PreviewAsync("Picker-Accounts", () => accounts.PickAccountAsync(examples));
        var many = examples.Concat(Enumerable.Range(1, 10).Select(i => examples[0] with
        {
            Name = i == 1 ? "Long account name for testing the fixed-width picker" : "Studio",
            Email = $"studio.{i}@example.invalid"
        })).ToArray();
        many[5] = examples[1] with { Name = "Orion", NeedsRepair = true, Status = T("workspace.agy_relink") };
        var large = new WindowsProjectSheet(root, true, T("picker.title"), T("projects.quick"), accountCount: many.Length);
        await large.PreviewAsync("Picker-Accounts-Long", () => large.PickAccountAsync(many));
        var edit = new WindowsProjectSheet(root, false, T("projects.edit"), T("projects.nav"));
        var item = new ProjectCatalog().Add("Studio", null, [], description: "Design study", badge: 2);
        string[][] folders = [[item.Id.ToString("N"), item.Name, @"C:\Example\Studio", @"C:\Example\Artwork"]];
        await edit.PreviewAsync("Picker-Edit", () => edit.ChooseAsync(default, null, folders, "edit", item, 0));
        var draft = new WindowsProjectSheet(root, false, T("agent.add"), T("projects.nav"));
        await draft.PreviewAsync("Picker-Import", async () =>
        {
            string[][] seed = [["", "Orchid", @"C:\Example\Orchid"]];
            if (await draft.ChooseAsync(default, null, seed, "edit", null, 0) != null)
                throw new InvalidOperationException("Dismissing a discovered project returned a selection.");
        });
        foreach (var empty in new[] { false, true })
        {
            var provider = empty ? AiProvider.Antigravity : AiProvider.Codex;
            var projects = new WindowsProjectSheet(root, true, LocalizationManager.Format("agent.title", provider.Label()), "Atlas", provider);
            string[][] rows = empty ? [] : [["1", "Studio", @"C:\Workspace\Graphics"], ["2", "Orchid"]];
            await projects.PreviewAsync(empty ? "Picker-Empty" : "Picker-Projects",
                () => projects.ChooseAsync(default, provider, rows, "recent", null, empty ? 0 : 1));
        }
    }

    private sealed partial class WindowsProjectSheet
    {
        private Func<Task>? _checkSheet;

        private async Task CheckLaunchChoicesAsync(U.ComboBox model, U.ComboBox effort, U.ComboBox history, bool codex)
        {
            double Y() => history.TransformToVisual(_body).TransformPoint(default).Y;
            var initial = Y();
            if (model.Items.Count != 3 || effort.IsEnabled) throw new InvalidOperationException("Wrong initial options.");
            model.SelectedIndex = 1;
            await Task.Delay(120);
            if (!effort.IsEnabled || effort.Items.Count != (codex ? 5 : 3) || Y() != initial)
                throw new InvalidOperationException("Model choice changed the layout or available levels.");
            effort.SelectedIndex = codex ? 3 : 1;
            history.SelectedIndex = 1;
            // Keep the guide consistent whether WinUI initially focused a field or the launch button.
            if (Environment.GetCommandLineArgs().Contains("--guide") &&
                WinXaml.Input.FocusManager.GetFocusedElement(_dialog.XamlRoot) is WinXaml.UIElement focus)
            {
                focus.UseSystemFocusVisuals = false;
                focus.Focus(WinXaml.FocusState.Pointer);
            }
            await Task.Delay(120);
            await CaptureSheetAsync(codex ? "Launch-Codex-High" : "Launch-Agy-Medium");
            model.SelectedIndex = 2;
            await Task.Delay(120);
            if (effort.IsEnabled || effort.SelectedIndex != 0 || effort.Items.Count != 1 ||
                history.SelectedIndex != 1 || Y() != initial)
                throw new InvalidOperationException("Fixed model kept the previous effort or shifted the layout.");
        }

        private Task CaptureSheetAsync(string name)
        {
            var view = (WinXaml.FrameworkElement)_body;
            // Stop at the dialog surface, before the full-height popup host.
            while (WinXaml.Media.VisualTreeHelper.GetParent(view) is WinXaml.FrameworkElement parent &&
                   parent.ActualWidth <= _body.Width + 70 && parent.ActualWidth > 0 &&
                   parent.ActualHeight <= _body.Height + 203) view = parent;
            return DocumentationPreview.CaptureAsync(view, name);
        }

        private async Task CheckAccountsAsync(U.TextBox search, U.Grid list, U.ScrollViewer scroll,
            Action<int> filter, Action<int> move, Func<int> selection)
        {
            int total = list.Children.Count;
            var origin = search.TransformToVisual(_body).TransformPoint(default);
            foreach (var child in list.Children.Cast<U.Button>())
            {
                var top = child.TransformToVisual(scroll).TransformPoint(default).Y;
                if (top < scroll.ActualHeight - 1 && top + child.ActualHeight > scroll.ActualHeight + 1)
                    throw new InvalidOperationException("Picker showed a partial row.");
            }
            var first = AutomationProperties.GetName(list.Children[0]);
            var pending = AutomationProperties.GetName(list.Children[2]);
            if (first.Contains("atlas@example.invalid") == _anonymous ||
                !pending.Contains(T("picker.link_on_run")) || !pending.Contains("84%"))
                throw new InvalidOperationException("Missing usage, link state or incorrect privacy.");
            if (total > 5 && !AutomationProperties.GetName(list.Children[5]).Contains(T("workspace.agy_relink")))
                throw new InvalidOperationException("Account repair was not announced.");
            for (int i = 0; i < 4; i++) move(1);
            if (selection() != (total > 4 ? 4 : 2)) throw new InvalidOperationException("Busy card received focus.");
            filter(2);
            move(1);
            if (selection() != 1) throw new InvalidOperationException("Filtered account identity changed.");
            filter(0);
            search.Text = "missing";
            await Task.Delay(120);
            if (search.TransformToVisual(_body).TransformPoint(default) != origin || _count.Text != $"0 / {total}")
                throw new InvalidOperationException("Account search moved or did not update.");
            search.Text = "agy breeze";
            await Task.Delay(120);
            move(1);
            if (_count.Text != $"1 / {total}" || selection() != 2) throw new InvalidOperationException("Agent search mismatch.");
            search.Text = "example.invalid";
            await Task.Delay(80);
            if (_anonymous && _count.Text != $"0 / {total}") throw new InvalidOperationException("Hidden email matched.");
        }

        private async Task CheckNavigationAsync(string mode, bool draft, Func<string> state, Action navigate, Func<bool> confirm,
            Action<string[]> add, List<string> folders, U.TextBox name, U.TextBox note, U.ComboBox badge,
            U.TextBlock hint, U.ScrollViewer viewport, Action launch)
        {
            if (draft)
            {
                if (name.Text != "Orchid" || note.Text.Length != 0 || badge.SelectedIndex != 0 ||
                    folders is not [@"C:\Example\Orchid"] || _dialog.PrimaryButtonText != T("projects.save") || !confirm())
                    throw new InvalidOperationException("Discovery lost the folder or suggested name.");
                name.Text = "";
                if (confirm()) throw new InvalidOperationException("Discovered projects still require a name.");
                name.Text = "My Orchid";
                if (!confirm()) throw new InvalidOperationException("The suggested name could not be edited.");
                return;
            }
            if (mode == "edit")
            {
                if (name.Text != "Studio" || note.Text != "Design study" || badge.SelectedIndex != 2 ||
                    folders.Count != 2 || !confirm())
                    throw new InvalidOperationException("Editor did not preserve existing project fields.");
                return;
            }
            if (_body.Children.Count < 2) return; // The empty welcome screen.
            double initial = _body.Height;
            navigate();
            await Task.Delay(220);
            if (state() != "create" || confirm() || hint.Text != T("projects.required"))
                throw new InvalidOperationException("Project name validation was skipped.");
            name.Text = "Studio";
            note.Text = "Concept";
            badge.SelectedIndex = 3;
            var editor = name.TransformToVisual(_body).TransformPoint(default);
            add([@"C:\Example\Alpha", @"C:\Example\ALPHA", @"C:\Example\Beta", @"C:\Example\Gamma",
                @"C:\Example\Delta", @"C:\Example\Epsilon"]);
            await Task.Delay(430);
            if (folders.Count != 5 || !confirm() || name.TransformToVisual(_body).TransformPoint(default) != editor ||
                viewport.ScrollableHeight <= 0 || viewport.VerticalOffset <= 0)
                throw new InvalidOperationException("Folder selection, scroll or editor geometry changed.");
            await CaptureSheetAsync("Picker-Create");
            add(Enumerable.Range(0, TerminalProjects.MaxFolders).Select(i => $@"C:\Example\Folder{i}").ToArray());
            if (folders.Count != 5 || hint.Text != LocalizationManager.Format("agent.limit", TerminalProjects.MaxFolders))
                throw new InvalidOperationException("Oversized batch partially changed the project.");
            navigate();
            navigate();
            if (state() != "create" || name.Text.Length != 0 || note.Text.Length != 0 ||
                badge.SelectedIndex != 0 || folders.Count != 0)
                throw new InvalidOperationException("Back retained a partial draft.");
            navigate();
            launch();
            await Task.Delay(220);
            if (state() != "launch" || folders.Count != 1 || !confirm())
                throw new InvalidOperationException("Existing project lost its root.");
            await CaptureSheetAsync("Picker-Launch");
            navigate();
            if (_body.Height != initial || state() != "recent" || confirm() || state() != "quick" ||
                folders.Count != 0 || !confirm())
                throw new InvalidOperationException("Quick start retained project folders.");
            await Task.Delay(220);
            await CaptureSheetAsync("Picker-Quick");
        }

        internal async Task PreviewAsync(string name, Func<Task> show)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _dialog.Opened += async (_, _) =>
            {
                try
                {
                    var nested = new U.ContentDialog { XamlRoot = _dialog.XamlRoot };
                    if (!WindowsDialogs.IsOpen(_dialog.XamlRoot) || await WindowsDialogs.TryShowAsync(nested) != null)
                        throw new InvalidOperationException("Project sheet allowed a second native dialog.");
                    await Task.Delay(400);
                    await CaptureSheetAsync(name);
                    if (_checkSheet != null) await _checkSheet();
                    completion.SetResult();
                }
                catch (Exception ex) { completion.SetException(ex); }
                finally { _dialog.Hide(); }
            };
            await show();
            if (!completion.Task.IsCompleted) throw new InvalidOperationException("Project sheet closed before its checks ran.");
            await completion.Task;
        }
    }
}
#endif
