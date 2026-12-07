using System.IO;
using System.Windows;
using System.Windows.Threading;
using DoubleHop.Core.Ssh;

namespace DoubleHop.App;

public partial class App : Application
{
    public static string CrashLogPath => Path.Combine(AppPaths.DataDirectory, "crash.log");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppPaths.EnsureCreated();

        DispatcherUnhandledException += OnDispatcherUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogCrash("AppDomain", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogCrash("TaskScheduler", args.Exception);
            args.SetObserved();
        };
    }

    private void OnDispatcherUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash("Dispatcher", e.Exception);
        MessageBox.Show(e.Exception.ToString(), "DoubleHop — необработанная ошибка",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    private static void LogCrash(string source, Exception? exception)
    {
        try
        {
            var text = $"""
                [{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] {source}
                {exception?.ToString() ?? "(без исключения)"}

                """;
            File.AppendAllText(CrashLogPath, text);
        }
        catch
        {
            // логирование не должно ронять приложение
        }
    }
}
