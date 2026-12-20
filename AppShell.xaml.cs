namespace AIUsageMonitor
{
    public partial class AppShell : Shell
    {
        public AppShell(MainPage mainPage)
        {
            InitializeComponent();
            var content = Items
                .SelectMany(item => item.Items)
                .SelectMany(section => section.Items)
                .Single();
            content.Content = mainPage;
        }
    }
}
