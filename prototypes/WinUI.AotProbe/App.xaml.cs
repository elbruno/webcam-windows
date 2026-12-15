using Microsoft.UI.Xaml;

namespace WebcamWindows.AotProbe;

public sealed partial class App : Application
{
    private ProbeWindow? window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        string[] commandLine = Environment.GetCommandLineArgs();
        string? resultFile = commandLine is [_, "--smoke-test", var path] ? path : null;
        window = new ProbeWindow(resultFile);
        window.Activate();
    }
}
