using AIUsageMonitor.Services;
using System.Globalization;

namespace AIUsageMonitor.Views;

public partial class WorkspaceHomeView
{
    private const string NameAnimation = "DetailNameScramble";
    private string? _scrambledName;

    private void StopNameScramble()
    {
        if (_scrambledName == null) return;
        AliasDisplay.AbortAnimation(NameAnimation);
        RestoreDetailName();
    }

    private void RestoreDetailName()
    {
        if (_scrambledName == null) return;
        DetailName.Text = _scrambledName;
        _scrambledName = null;
        DetailName.IsVisible = !EditAlias.IsVisible;
        EditAlias.TextColor = AppPalette.Get("TextPrimary");
    }

    private void ScrambleDetailName()
    {
        StopNameScramble();
        if (UIKit.UIAccessibility.IsReduceMotionEnabled || UIKit.UIAccessibility.IsVoiceOverRunning ||
            string.IsNullOrWhiteSpace(EditAlias.Text)) return;

        // Keep the button's real title and hit area stable. Animate only the label above it.
        string name = EditAlias.Text;
        var offsets = StringInfo.ParseCombiningCharacters(name);
        _scrambledName = name;
        EditAlias.TextColor = Colors.Transparent;
        DetailName.IsVisible = true;
        int duration = Math.Clamp(140 + offsets.Length * CardMotion.LetterStepMs, CardMotion.NameMinMs, CardMotion.NameMaxMs);
        void Draw(double progress)
        {
            double elapsed = progress * duration;
            int locked = Math.Clamp((int)((elapsed - CardMotion.LetterStartMs) * offsets.Length / (duration - CardMotion.LetterStartMs)), 0, offsets.Length);
            if (locked == offsets.Length) return;
            int prefix = offsets[locked];
            DetailName.Text = string.Create(prefix + offsets.Length - locked, (name, offsets, locked, prefix),
                static (output, state) =>
                {
                    state.name.AsSpan(0, state.prefix).CopyTo(output);
                    for (int i = state.locked; i < state.offsets.Length; i++)
                        output[state.prefix + i - state.locked] = char.IsWhiteSpace(state.name[state.offsets[i]])
                            ? ' ' : (char)('A' + Random.Shared.Next(26));
                });
        }
        Draw(0);
        new Animation(Draw).Commit(AliasDisplay, NameAnimation, rate: 34, length: (uint)duration,
            finished: (_, canceled) => { if (!canceled) RestoreDetailName(); });
    }
}
