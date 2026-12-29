namespace AIUsageMonitor.PlatformAbstractions;

// One adapter per Settings tab. Only the Mac layout exposes local data controls.
internal interface ISettingsViewPlatform
{
    void Configure();
    void ApplyTheme() { }
    Task OpenDataAsync() => Task.CompletedTask;
    Task ResetDataAsync() => Task.CompletedTask;
}
