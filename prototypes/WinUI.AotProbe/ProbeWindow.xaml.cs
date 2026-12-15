using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT;

namespace WebcamWindows.AotProbe;

public sealed partial class ProbeWindow : Window
{
    private readonly string? resultFile;
    private bool ran;

    public ProbeWindow(string? resultFile)
    {
        this.resultFile = resultFile;
        InitializeComponent();
    }

    private void RunProbe(object sender, RoutedEventArgs args)
    {
        if (ran)
            return;
        ran = true;

        string result;
        try
        {
            uint deviceCount = NativeProbe.CountCameras();
            nint panel = MarshalInspectable<SwapChainPanel>.FromManaged(Preview);
            string renderer;
            try
            {
                renderer = NativeProbe.PresentTestFrame(panel, (uint)Preview.Width, (uint)Preview.Height);
            }
            finally
            {
                MarshalInspectable<SwapChainPanel>.DisposeAbi(panel);
            }
            result = $"Compiled XAML loaded.{Environment.NewLine}" +
                $"Media Foundation video capture devices: {deviceCount}.{Environment.NewLine}" +
                $"Direct3D 11 submitted a synthetic frame: {renderer}.";
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or
            UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            result = $"Native probe failed (0x{ex.HResult:X8}): {ex.Message}";
            Environment.ExitCode = 1;
        }

        Status.Text = result;
        if (resultFile is not null)
        {
            File.WriteAllText(resultFile, result);
            Application.Current.Exit();
        }
    }
}
