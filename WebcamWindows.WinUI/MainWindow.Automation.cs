using System.Diagnostics;
using System.Text;
using WebcamWindows.Core;

namespace WebcamWindows.WinUI;

// Automated runs for the publish checks: a smoke test that proves the packaged viewer draws the expected
// picture, and a benchmark that measures the pipeline. Both write a plain text result file.
public sealed partial class MainWindow
{
    private static readonly TimeSpan AutomationTimeout = TimeSpan.FromSeconds(30);
    private const int SamplesNeeded = 2;
    private const int WarmUpSeconds = 2;

    private async void BeginAutomation()
    {
        try
        {
            if (options.IsBenchmark)
                await RunBenchmarkAsync();
            else
                await RunSmokeAsync();
        }
        catch (Exception ex)
        {
            FinishAutomation(false, $"The automated run failed: {ex.Message}");
        }
    }

    private int ExpectedTiles => effectiveLayout == CameraLayoutMode.Single ? 1 : 2;

    private bool AllTilesLive()
    {
        for (int i = 0; i < ExpectedTiles; i++)
        {
            if (!tiles[i].HasPicture)
                return false;
        }
        return true;
    }

    private async Task<bool> WaitForPicturesAsync()
    {
        long deadline = Environment.TickCount64 + (long)AutomationTimeout.TotalMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            if (AllTilesLive() && compositor.PresentRate.Total >= SamplesNeeded)
                return true;
            // A source that already failed will not recover during a short automated run.
            if (slots.Take(ExpectedTiles).Any(slot => slot.Phase == SlotPhase.Failed))
                return false;
            await Task.Delay(100);
        }
        return false;
    }

    private async Task RunSmokeAsync()
    {
        if (!await WaitForPicturesAsync())
        {
            FinishAutomation(false, $"The sources did not deliver video. {DescribeState()}");
            return;
        }

        // Let the compositor draw the final layout before reading it back.
        await Task.Delay(300);
        RefreshScene();
        await Task.Delay(200);
        CapturedImage image = await compositor.CaptureAsync();

        var report = new StringBuilder();
        report.AppendLine($"Presented frames: {compositor.PresentRate.Total}");
        report.AppendLine($"Window: {image.Width} x {image.Height} px (scale {Surface.CompositionScaleX:0.##})");
        report.AppendLine($"Layout: {effectiveLayout}");
        report.AppendLine($"Renderer: {compositor.Description}");
        double scale = Surface.CompositionScaleX;
        for (int i = 0; i < ExpectedTiles; i++)
        {
            Tile tile = tiles[i];
            int left = (int)Math.Round(tile.Image.X * scale);
            int top = (int)Math.Round(tile.Image.Y * scale);
            int width = (int)Math.Round(tile.Image.Width * scale);
            int height = (int)Math.Round(tile.Image.Height * scale);
            int centerX = left + width / 2;
            string upper = Sample(image, centerX, top + height / 4);
            string lower = Sample(image, centerX, top + height * 3 / 4);
            report.AppendLine($"Tile {(char)('A' + i)}: image {left},{top},{width}x{height} px; top BGR={upper}; bottom BGR={lower}");
        }
        FinishAutomation(true, report.ToString());
    }

    private static string Sample(CapturedImage image, int x, int y)
    {
        x = Math.Clamp(x, 0, image.Width - 1);
        y = Math.Clamp(y, 0, image.Height - 1);
        int offset = (y * image.Width + x) * 4;
        return $"{image.Bgra[offset]:X2}{image.Bgra[offset + 1]:X2}{image.Bgra[offset + 2]:X2}";
    }

    private async Task RunBenchmarkAsync()
    {
        if (!await WaitForPicturesAsync())
        {
            FinishAutomation(false, $"The sources did not deliver video. {DescribeState()}");
            return;
        }

        await Task.Delay(TimeSpan.FromSeconds(WarmUpSeconds));
        using Process process = Process.GetCurrentProcess();
        long ticksStart = Clock.Ticks;
        TimeSpan cpuStart = process.TotalProcessorTime;
        long[] captured = slots.Select(slot => slot.Session?.FramesCaptured ?? 0).ToArray();
        long presentStart = compositor.PresentRate.Total;
        await Task.Delay(TimeSpan.FromSeconds(options.Seconds));

        process.Refresh();
        double seconds = (double)(Clock.Ticks - ticksStart) / Stopwatch.Frequency;
        double cpu = (process.TotalProcessorTime - cpuStart).TotalSeconds / seconds * 100;
        var report = new StringBuilder();
        report.AppendLine($"Seconds: {seconds:0.0}");
        report.AppendLine($"Layout: {effectiveLayout}");
        report.AppendLine($"Pipeline: {options.Output}");
        report.AppendLine($"Renderer: {compositor.Description}");
        for (int i = 0; i < ExpectedTiles; i++)
        {
            CameraSession? session = slots[i].Session;
            long frames = (session?.FramesCaptured ?? 0) - captured[i];
            report.AppendLine($"Tile {(char)('A' + i)}: {tiles[i].Picture.Width}x{tiles[i].Picture.Height} {FormatName(session?.Output)} " +
                $"capture {frames / seconds:0.0} fps, shown {slots[i].Mailbox.DisplayRate.Rate(Clock.Ticks):0.0} fps");
        }
        report.AppendLine($"Present: {(compositor.PresentRate.Total - presentStart) / seconds:0.0} fps");
        report.AppendLine($"CPU: {cpu:0.0} % of one core");
        report.AppendLine($"Working set: {process.WorkingSet64 / (1024.0 * 1024.0):0.0} MB");
        FinishAutomation(true, report.ToString());
    }

    private string DescribeState()
    {
        var text = new StringBuilder();
        for (int i = 0; i < ExpectedTiles; i++)
            text.Append($"Tile {(char)('A' + i)}: {slots[i].Phase} {slots[i].FailureText}. ");
        text.Append($"Frames presented: {compositor.PresentRate.Total}. Renderer: {compositor.Description}.");
        if (compositor.LastError is { } error)
            text.Append($" Renderer error: {error}");
        return text.ToString();
    }

    private async void FinishAutomation(bool success, string report)
    {
        if (options.ResultFile is { } file)
        {
            try
            {
                File.WriteAllText(file, report);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceError($"Could not write {file}: {ex}");
                success = false;
            }
        }
        Environment.ExitCode = success ? 0 : 1;
        if (options.HoldSeconds > 0)
            await Task.Delay(TimeSpan.FromSeconds(options.HoldSeconds));
        RequestExit();
    }
}
