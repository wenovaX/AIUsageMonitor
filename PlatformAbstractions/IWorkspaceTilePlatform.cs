namespace AIUsageMonitor.PlatformAbstractions;

// A pooled card owns its native layers. Its platform partial implements this
// contract directly so rebinding never creates an adapter or captures the card.
internal interface IWorkspaceTilePlatform
{
    void ConfigureLayers();
    void ConfigureQuotaRow(Label period, Label reset);
    void ConfigureResetButton(Button button);
    bool CanShowReset(int row);
    void SizePlanTag(bool expires);
    void ShowRefresh(bool completed, bool failed, int version);
    void RedrawRefresh();
    void ApplyMotionPreference();
    void ResetEffects();
}
