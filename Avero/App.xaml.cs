using System.Windows;
using Avero.Services;

namespace Avero;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            var incident = AppDiagnostics.LogException("AVO-0001", "Unhandled UI dispatcher exception", args.Exception);
            MessageBox.Show(
                $"Avero encountered an unexpected problem and must close to protect your library.\n\n" +
                $"Error: AVO-0001\nIncident: {incident}\n\nLog: {AppDiagnostics.CurrentLogPath}",
                "Avero error", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
            Shutdown(-1);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception)
                AppDiagnostics.LogException("AVO-0002", "Unhandled application-domain exception", exception);
            else
                AppDiagnostics.LogEvent("AVO-0002", $"Unhandled non-Exception object: {args.ExceptionObject}");
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppDiagnostics.LogException("AVO-0003", "Unobserved background task exception", args.Exception);
            args.SetObserved();
        };

        base.OnStartup(e);
        var preferences = DiagnosticsPreferences.Load();
        var diagnostics = new PerformanceDiagnostics();
        Current.Properties["PerformanceDiagnostics"] = diagnostics;
        if (preferences.StartLoggingOnStartup)
            diagnostics.Start("startup-setting");
        AppDiagnostics.LogEvent("AVO-9000", "Avero started",
            $"Version: {System.Reflection.Assembly.GetExecutingAssembly().GetName().Version}");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppDiagnostics.LogEvent("AVO-9001", "Avero exiting", $"Exit code: {e.ApplicationExitCode}");
        if (Current.Properties["PerformanceDiagnostics"] is PerformanceDiagnostics diagnostics)
            diagnostics.Dispose();
        base.OnExit(e);
    }
}
