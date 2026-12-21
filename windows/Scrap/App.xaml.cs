using Microsoft.UI.Xaml;

namespace Scrap;

public partial class App : Application
{
    private Window? window;
    public App()
    {
        UnhandledException += (_, args) => CrashReporter.Record(args.Exception, args.Message);
        AppDomain.CurrentDomain.UnhandledException += (_, args) => { if (args.ExceptionObject is Exception e) CrashReporter.Record(e); };
        InitializeComponent();
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            var crash = CrashReporter.TakePendingReport();
            string? page = null;
            try
            {
                var activation = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs();
                if (activation.Kind == Microsoft.Windows.AppLifecycle.ExtendedActivationKind.AppNotification &&
                    activation.Data is Microsoft.Windows.AppNotifications.AppNotificationActivatedEventArgs notification &&
                    notification.Arguments.TryGetValue("page", out var target)) page = target;
            }
            catch { }
            // The browser extension opens scrap with "--page browser" for Settings → Browser Scrobbling.
            var arguments = Environment.GetCommandLineArgs();
            var pageArgument = Array.FindIndex(arguments, a => string.Equals(a, "--page", StringComparison.OrdinalIgnoreCase));
            if (page == null && pageArgument >= 0 && pageArgument + 1 < arguments.Length) page = arguments[pageArgument + 1];
            window = new MainWindow(page, crash);
            if (!Environment.GetCommandLineArgs().Any(a => string.Equals(a, "--background", StringComparison.OrdinalIgnoreCase))) window.Activate();
#if DEBUG
            // SCRAP_TEST_CRASH=1 makes a debug build crash after a few seconds, to try the crash report.
            if (Environment.GetEnvironmentVariable("SCRAP_TEST_CRASH") is { Length: > 0 } kind)
                window.DispatcherQueue.TryEnqueue(async () => { await Task.Delay(3000); throw new InvalidOperationException("scrap test crash (" + kind + ")"); });
#endif
        }
        catch (Exception exception) { CrashReporter.Record(exception); throw; }
    }
}
