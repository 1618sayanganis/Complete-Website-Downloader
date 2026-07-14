using System;
using System.Diagnostics;
using System.IO;
using Avalonia;

namespace WebsiteDownloader.Mac;

class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Set up global exception handling
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;

        BuildAvaloniaApp()
            .StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static void CurrentDomain_UnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            try
            {
                string logPath = Path.Combine(AppConstants.AppDataFolder, "error.log");
                string logMessage = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex.StackTrace}{Environment.NewLine}{Environment.NewLine}";

                if (!Directory.Exists(AppConstants.AppDataFolder))
                    Directory.CreateDirectory(AppConstants.AppDataFolder);

                File.AppendAllText(logPath, logMessage);
                Debug.WriteLine($"Unhandled exception: {ex}");
            }
            catch
            {
                // If logging fails, continue
            }
        }
    }
}
