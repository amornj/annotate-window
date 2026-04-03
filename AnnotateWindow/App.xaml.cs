using System;
using System.Windows;
using System.Windows.Threading;

namespace AnnotateWindow;

public partial class App : Application
{
    private void OnStartup(object sender, StartupEventArgs e)
    {
        // Handle unhandled exceptions gracefully
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            LogException(ex);
        };

        DispatcherUnhandledException += (_, args) =>
        {
            LogException(args.Exception);
            args.Handled = true;
        };

        // Create and show the main overlay window immediately
        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    private static void LogException(Exception? ex)
    {
        try
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AnnotateWindow");
            System.IO.Directory.CreateDirectory(dir);
            var logFile = System.IO.Path.Combine(dir, "error.log");
            var msg = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n";
            System.IO.File.AppendAllText(logFile, msg);
        }
        catch { }
    }
}
