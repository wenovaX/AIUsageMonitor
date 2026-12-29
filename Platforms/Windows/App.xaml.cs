using System.Globalization;
using System.Runtime.InteropServices;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.WinUI
{
    public partial class App : MauiWinUIApplication
    {
        public App()
        {
            try
            {
                if (!SingleInstance.TryStart(AppDataPaths.UserDataDirectory))
                    Environment.Exit(0);

                SessionLog.Start(AppDataPaths.UserDataDirectory);
                AppDataPaths.PrepareStorage();
                UnhandledException += (_, args) => SessionLog.Record(SessionEvent.WinUiUnhandled, args.Exception);
                InitializeComponent();
            }
            catch (Exception error)
            {
                SessionLog.Record(SessionEvent.StartupFailed, error);
                if (IsStorageFailure(error)) StopForStorageError();
                throw;
            }
        }

        protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            // Construction of the account services may also migrate legacy files.
            try { base.OnLaunched(args); }
            catch (Exception error) when (IsStorageFailure(error))
            {
                SessionLog.Record(SessionEvent.StartupFailed, error);
                StopForStorageError();
            }
        }

        private static bool IsStorageFailure(Exception error) =>
            error.GetBaseException() is IOException or UnauthorizedAccessException;

        private static void StopForStorageError()
        {
            // The app's window and localization services may not exist yet.
            string message = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ko"
                ? "앱 데이터를 열 수 없습니다. 앱 옆 userdata 폴더의 읽기·쓰기 권한과 여유 공간을 확인한 뒤 다시 실행하세요."
                : "Unable to open app data. Check free space and read/write access to the userdata folder beside the app, then try again.";
            MessageBoxW(0, message, "AIUsageMonitor", 0x10);
            Environment.Exit(1);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int MessageBoxW(nint owner, string message, string title, uint type);

        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }

}
