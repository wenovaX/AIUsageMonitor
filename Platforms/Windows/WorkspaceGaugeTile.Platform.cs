using AIUsageMonitor.Localization;
using AIUsageMonitor.PlatformAbstractions;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.Views;

internal sealed partial class WorkspaceGaugeTile
{
    private const int SubscriptionFont = 10;
    private const int NameBottomInset = 9;
    private static bool RequiresAgyLink => false;
    private bool ReduceCardMotion => _motionPaused || !CardMotion.Enabled;

    void IWorkspaceTilePlatform.ConfigureLayers() => ConfigureWindowsCard();

    partial void AttachReadout()
    {
        _readout.Drawable = new WorkspaceGaugeDrawable.Readout(_frame);
        _cardContent.Children.Add(_readout);
        _statusText.FontSize = 11;
    }

    partial void RefreshSelectedSurface() => UpdateSelectionBackground();

    partial void UpdateReadout(ProviderDescriptor provider)
    {
        _readout.IsVisible = _gauge.IsVisible;
        UpdateWindowsIdentity(provider);
        _readout.Invalidate();
    }

    void IWorkspaceTilePlatform.ConfigureQuotaRow(Label period, Label reset)
    {
        period.WidthRequest = LocalizationManager.ActiveLanguage == "ko" ? 28 : 45;
        // Leave room for both time units and a full 100% without moving the track.
        reset.FontSize = 11;
    }

    void IWorkspaceTilePlatform.ConfigureResetButton(Button button)
    {
        button.WidthRequest = 82;
        button.FontSize = 11;
        var pointer = new PointerGestureRecognizer();
        pointer.PointerEntered += (_, _) => _resetAction!.BackgroundColor = AppPalette.Get("WorkspaceSelection");
        pointer.PointerExited += (_, _) => _resetAction!.BackgroundColor = AppPalette.Get("ResetButtonSurface");
        button.GestureRecognizers.Add(pointer);
    }

    bool IWorkspaceTilePlatform.CanShowReset(int row) => _quotaRows[row].Opacity > 0;

    void IWorkspaceTilePlatform.SizePlanTag(bool expires)
    {
        _planText.FontSize = _service.IsVisible || expires ? 11 : CardMetrics.LabelFont;
        _planTag.Padding = new Thickness(expires ? 3 : _service.IsVisible ? 5 : 7, _service.IsVisible ? 0 : 1);
        _planText.MaximumWidthRequest = expires ? 48 : 74;
    }

    void IWorkspaceTilePlatform.ShowRefresh(bool completed, bool failed, int version) =>
        ShowWindowsRefresh(completed, failed, version);

    void IWorkspaceTilePlatform.RedrawRefresh() => PaintRefresh();

    void IWorkspaceTilePlatform.ApplyMotionPreference()
    {
        if (_motionPaused) return;
        StopFillIfReduced();
        if (!CardMotion.Enabled)
        {
            StopSelectionFade();
            _refreshPaint?.ReduceMotion();
        }
        UpdateGaugeMotion();
        if (_refreshPhase != RefreshPhase.Idle) PaintRefresh();
        else UpdateHoverBackground();
        InvalidateGauge();
    }

    void IWorkspaceTilePlatform.ResetEffects() => ResetWindowsEffects();
}
