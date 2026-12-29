using AIUsageMonitor.Localization;
using AIUsageMonitor.PlatformAbstractions;

namespace AIUsageMonitor.Views;

internal sealed partial class WorkspaceGaugeTile
{
    private const int SubscriptionFont = 12;
    private const int NameBottomInset = 12;
    private static bool RequiresAgyLink => true;
    private static bool ReduceCardMotion => UIKit.UIAccessibility.IsReduceMotionEnabled;

    void IWorkspaceTilePlatform.ConfigureLayers()
    {
        _hitArea.Loaded += (_, _) =>
        {
            // A secondary-click recognizer must not hold back the primary button release.
            if (_hitArea.Handler?.PlatformView is UIKit.UIView button && button.GestureRecognizers is { } recognizers)
                foreach (var tap in recognizers.OfType<UIKit.UITapGestureRecognizer>())
                    tap.DelaysTouchesEnded = false;
        };
        CreateHoverBackground();
        Loaded += (_, _) => UpdateSelectionBackground();
        SizeChanged += (_, _) => UpdateSelectionBackground();
        Unloaded += (_, _) => ClearSelectionBackground();
        ConfigureRefreshMotion();
        _gauge.Loaded += (_, _) => UpdateRefillMarks(DateTimeOffset.Now);
        _gauge.SizeChanged += (_, _) => UpdateRefillMarks(DateTimeOffset.Now);
        _gauge.Unloaded += (_, _) => ClearRefillMarks();
    }

    void IWorkspaceTilePlatform.ConfigureQuotaRow(Label period, Label reset)
    {
        period.WidthRequest = LocalizationManager.ActiveLanguage == "ko" ? 34 : 53;
        if (LocalizationManager.ActiveLanguage == "en") reset.FontSize = 13;
    }

    void IWorkspaceTilePlatform.ConfigureResetButton(Button button)
    {
        button.WidthRequest = 112;
        button.FontSize = CardMetrics.LabelFont;
    }

    bool IWorkspaceTilePlatform.CanShowReset(int row) => !_cardInfoHidden;

    void IWorkspaceTilePlatform.SizePlanTag(bool expires)
    {
        _planTag.Padding = new Thickness(expires ? 5 : 8, 2);
        _planText.MaximumWidthRequest = expires ? 56 : 86;
    }

    partial void PrepareTheme() => ClearRefillMarks();

    partial void RefreshSelectedSurface()
    {
        if (_selected) UpdateSelectionBackground();
    }

    void IWorkspaceTilePlatform.ShowRefresh(bool completed, bool failed, int version) =>
        ShowMacRefresh(completed, failed, version);

    void IWorkspaceTilePlatform.RedrawRefresh() => ResumeRefreshMotion();

    void IWorkspaceTilePlatform.ApplyMotionPreference()
    {
        StopFillIfReduced();
        UpdateRefillMarks(DateTimeOffset.Now);
        if (_refreshPhase != RefreshPhase.Idle) ResumeRefreshMotion();
        if (_mist.Active)
        {
            _mist.Active = false;
            UpdateHoverBackground();
        }
        _gauge.Invalidate();
    }

    void IWorkspaceTilePlatform.ResetEffects()
    {
        StopRefreshMotion();
        ClearMacHover();
        ClearSelectionBackground();
        ClearRefillMarks();
    }

    internal void SuspendDrawing()
    {
        ClearMacHover();
        ClearRefillMarks();
        ClearSelectionBackground();
        if (_refreshPhase != RefreshPhase.Idle || _refreshMessage != null)
        {
            _refreshFeedbackVersion++;
            _refreshPhase = RefreshPhase.Idle;
            _refreshMessage = null;
            Row = null; // Rebind from the live snapshot, including any in-flight job.
            UpdateDescription();
        }
        StopRefreshMotion();
        if (_gauge.Handler?.PlatformView is UIKit.UIView gauge) gauge.Layer.Contents = null;
        if (_mistView.Handler?.PlatformView is UIKit.UIView mist) mist.Layer.Contents = null;
    }

    internal void ResumeDrawing()
    {
        _gauge.Invalidate();
        if (_selected) UpdateSelectionBackground();
    }
}
