namespace AIUsageMonitor.Views;

// The hidden sections contain native text fields, pickers and buttons. Don't
// create their handlers until needed. Keep edited values on subsequent toggles.
[ContentProperty(nameof(Template))]
public sealed class DeferredSettingsSection : ContentView
{
    public static readonly BindableProperty ExpandedProperty = BindableProperty.Create(
        nameof(Expanded), typeof(bool), typeof(DeferredSettingsSection), false,
        propertyChanged: (view, _, _) => ((DeferredSettingsSection)view).UpdateContent());

    private DataTemplate? _template;

    public DeferredSettingsSection() => IsVisible = false;

    public DataTemplate? Template
    {
        get => _template;
        set
        {
            _template = value;
            UpdateContent();
        }
    }

    public bool Expanded
    {
        get => (bool)GetValue(ExpandedProperty);
        set => SetValue(ExpandedProperty, value);
    }

    private void UpdateContent()
    {
        if (Expanded && Content == null && Template != null)
            Content = (View)Template.CreateContent();
        IsVisible = Expanded;
    }
}
