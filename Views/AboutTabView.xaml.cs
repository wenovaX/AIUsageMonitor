using AIUsageMonitor.Localization;

namespace AIUsageMonitor.Views;

public partial class AboutTabView : MainPageTabView
{
    public AboutTabView()
    {
        InitializeComponent();
#if WINDOWS_PROJECTS
        AntigravitySteps.Text = LocalizationManager.Text("about.antigravity_steps_windows");
#endif
#if WINDOWS_PROJECTS || MAC_PERSONAL
        DescriptionLabel.Text = LocalizationManager.Text("about.description_projects");
        ProjectTips.Text = LocalizationManager.Text("about.projects");
        ProjectTips.IsVisible = true;
#endif
    }
}
