using AIUsageMonitor.Localization;

namespace AIUsageMonitor;

public partial class MainPage
{
    // Fast operations only need the native pressed state. A slow read gets
    // its own indicator, so an older completion cannot clear newer feedback.
    internal async Task<T> WithFeedbackAsync<T>(Task<T> operation, string message)
    {
        await WithFeedbackAsync((Task)operation, message);
        return await operation;
    }

    internal async Task WithFeedbackAsync(Task operation, string message)
    {
        var visit = TabContentHost.Visit;
        if (operation.IsCompleted || await Task.WhenAny(operation, Task.Delay(120)) == operation ||
            !IsLoaded || _refresh.Stopping || visit != TabContentHost.Visit || operation.IsCompleted)
        {
            await operation;
            return;
        }

        var spinner = new ActivityIndicator { WidthRequest = 16, HeightRequest = 16 };
        spinner.SetDynamicResource(ActivityIndicator.ColorProperty, "Accent");
        var text = new Label { Text = LocalizationManager.Text(message), FontSize = 13, VerticalOptions = LayoutOptions.Center };
        text.SetDynamicResource(Label.TextColorProperty, "TextSecondary");
        var progress = new Grid
        {
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)],
            ColumnSpacing = 8, Padding = new Thickness(8, 10)
        };
        progress.Add(spinner);
        progress.Add(text, 1);
        void Remove()
        {
            TabContentHost.Leaving -= Remove;
            spinner.IsRunning = false;
            PrimaryNavigation.Children.Remove(progress);
        }

        PrimaryNavigation.Add(progress);
        spinner.IsRunning = true;
        TabContentHost.Leaving += Remove;
        try { await operation; }
        finally { if (visit == TabContentHost.Visit) Remove(); }
    }
}
