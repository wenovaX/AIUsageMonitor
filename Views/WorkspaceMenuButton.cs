namespace AIUsageMonitor.Views;

public sealed class WorkspaceMenuButton : Button
{
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
#if WINDOWS
        if (Handler?.PlatformView is Microsoft.UI.Xaml.Controls.Button button)
            button.HorizontalContentAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Left;
#endif
    }
}
