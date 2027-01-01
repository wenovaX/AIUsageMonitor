using CommunityToolkit.Maui.Behaviors;

namespace AIUsageMonitor.Views;

public sealed class WeaveMark : Image
{
    private readonly IconTintColorBehavior _ink = new();
    private static readonly BindableProperty InkProperty = BindableProperty.Create(
        "Ink", typeof(Color), typeof(WeaveMark), propertyChanged: (view, _, color) =>
            ((WeaveMark)view)._ink.TintColor = (Color)color);

    public WeaveMark()
    {
        AutomationProperties.SetIsInAccessibleTree(this, false);
        SetDynamicResource(InkProperty, "TextPrimary");
        Behaviors.Add(_ink);
        Source = "weave.png";
    }
}
