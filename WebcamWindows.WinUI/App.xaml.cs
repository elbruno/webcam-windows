using Microsoft.UI.Xaml;

namespace WebcamWindows.WinUI;

public sealed partial class App : Application
{
    private MainWindow? window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        string[] commandLine = Environment.GetCommandLineArgs();
        if (commandLine is [_, "--smoke-test", var resultFile, var videoFile])
            window = new MainWindow(resultFile, videoFile);
        else if (commandLine.Length == 1)
            window = new MainWindow();
        else
        {
            Console.Error.WriteLine("Usage: WebcamWindows.WinUI.exe [--smoke-test RESULT_FILE LOCAL_VIDEO_FILE]");
            Environment.ExitCode = 2;
            Exit();
            return;
        }
        window.Activate();
    }
}
