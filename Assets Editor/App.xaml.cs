namespace Assets_Editor;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : System.Windows.Application {
    private const string CrashLogFileName = "crash.log";

    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        System.AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs eventArgs)
    {
        ReportCrash(eventArgs.Exception);
    }

    private static void OnDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs eventArgs)
    {
        if (eventArgs.ExceptionObject is not System.Exception unhandledException)
            return;

        ReportCrash(unhandledException);
    }

    private static void OnUnobservedTaskException(object sender, System.Threading.Tasks.UnobservedTaskExceptionEventArgs eventArgs)
    {
        WriteCrashLog(eventArgs.Exception);
        eventArgs.SetObserved();
    }

    private static void ReportCrash(System.Exception unhandledException)
    {
        string crashLogPath = WriteCrashLog(unhandledException);
        System.Windows.MessageBox.Show(
            $"{unhandledException.Message}{System.Environment.NewLine}{System.Environment.NewLine}Detalhes em: {crashLogPath}",
            "Assets Editor - erro inesperado",
            System.Windows.MessageBoxButton.OK,
            System.Windows.MessageBoxImage.Error);
    }

    private static string WriteCrashLog(System.Exception unhandledException)
    {
        string crashLogPath = System.IO.Path.Combine(System.AppContext.BaseDirectory, CrashLogFileName);
        string crashEntry = $"[{System.DateTime.Now:yyyy-MM-dd HH:mm:ss}]{System.Environment.NewLine}{unhandledException}{System.Environment.NewLine}{System.Environment.NewLine}";

        try
        {
            System.IO.File.AppendAllText(crashLogPath, crashEntry);
        }
        catch (System.IO.IOException)
        {
            return "(não foi possível gravar o crash.log)";
        }
        catch (System.UnauthorizedAccessException)
        {
            return "(sem permissão para gravar o crash.log)";
        }

        return crashLogPath;
    }

    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        if (CliExportCommand.IsCli(e.Args))
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
            var synchronizationContext = System.Threading.SynchronizationContext.Current;
            try
            {
                System.Threading.SynchronizationContext.SetSynchronizationContext(null);
                var exitCode = CliExportCommand.RunAsync(e.Args).GetAwaiter().GetResult();
                Shutdown(exitCode);
            }
            finally
            {
                System.Threading.SynchronizationContext.SetSynchronizationContext(synchronizationContext);
            }

            return;
        }

        base.OnStartup(e);
        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();
    }
}
