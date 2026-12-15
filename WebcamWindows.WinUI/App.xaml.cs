using System.Diagnostics;
using Microsoft.UI.Xaml;

namespace WebcamWindows.WinUI;

public sealed partial class App : Application
{
    private MainWindow? window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => LogCrash(e.Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        string[] commandLine = Environment.GetCommandLineArgs();
        if (commandLine is [_, ..])
        {
            LaunchOptions? options = commandLine.Length == 1 ? new LaunchOptions() : LaunchOptions.Parse(commandLine);
            if (options is null)
            {
                Console.Error.WriteLine(LaunchOptions.Usage);
                Environment.ExitCode = 2;
                Exit();
                return;
            }

            try
            {
                window = new MainWindow(options);
            }
            catch (Exception ex)
            {
                LogCrash(ex);
                throw;
            }
        }
        window?.Activate();
    }

    // XAML failures otherwise end the process with only a stowed exception code, so the cause is written down.
    private static void LogCrash(Exception? exception)
    {
        Trace.TraceError($"Unhandled exception: {exception}");
        try
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WebcamWindows");
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "crash.log"), $"{DateTime.Now:O}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
