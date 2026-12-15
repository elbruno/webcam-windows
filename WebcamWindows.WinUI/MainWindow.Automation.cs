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
            FinishAutomation(false, $"The automated run failed: {ex}");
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
        if (options.PhantomCameras)
        {
            await RunPhantomAsync();
            return;
        }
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
        report.AppendLine($"Inset: x {settings.InsetX:0.###}, y {settings.InsetY:0.###}, width {settings.InsetWidth:0.###}");
        report.AppendLine($"Renderer: {compositor.Description}");
        AppendTileLines(report, image, "Tile");
        bool success = true;
        if (options.Recovery)
            success = await RunRecoveryAsync(report, image);
        if (options.Lifecycle)
            success = await RunLifecycleAsync(report) && success;
        if (options.Modes)
            success = await RunModesAsync(report) && success;
        FinishAutomation(success, report.ToString());
    }

    // Loses the graphics device on purpose and checks that the compositor rebuilds it and draws the same picture,
    // including for a source that no longer delivers frames.
    private async Task<bool> RunRecoveryAsync(StringBuilder report, CapturedImage first)
    {
        // A finished test video keeps its last picture but delivers no more frames, so only the redraw can bring it back.
        long deadline = Environment.TickCount64 + (long)AutomationTimeout.TotalMilliseconds;
        while (Environment.TickCount64 < deadline && slots.Take(ExpectedTiles).Any(slot => slot.Phase != SlotPhase.Finished))
            await Task.Delay(50);
        bool finished = slots.Take(ExpectedTiles).All(slot => slot.Phase == SlotPhase.Finished);
        CapturedImage before = finished ? await compositor.CaptureAsync().WaitAsync(AutomationTimeout) : first;

        int lossesBefore = compositor.DeviceLosses;
        compositor.SimulateDeviceLoss();
        while (Environment.TickCount64 < deadline && compositor.DeviceLosses == lossesBefore)
            await Task.Delay(20);
        CapturedImage after = await compositor.CaptureAsync().WaitAsync(AutomationTimeout);

        var expected = new StringBuilder();
        var actual = new StringBuilder();
        AppendTileLines(expected, before, "Tile");
        AppendTileLines(actual, after, "Tile");
        int losses = compositor.DeviceLosses - lossesBefore;
        bool same = expected.ToString() == actual.ToString();
        bool success = finished && losses == 1 && same;
        report.AppendLine(success
            ? $"Recovery: ok (device losses {losses}, renderer {compositor.Description}, finished sources, picture unchanged)"
            : $"Recovery: FAILED (device losses {losses}, sources finished {finished}, picture unchanged {same})\r\n{actual}");
        return success;
    }

    private void AppendTileLines(StringBuilder report, CapturedImage image, string label)
    {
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
            report.AppendLine($"{label} {(char)('A' + i)}: image {left},{top},{width}x{height} px; format {FormatName(slots[i].Output)}; top BGR={upper}; bottom BGR={lower}");
        }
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
        long[] shownStart = slots.Select(slot => slot.Mailbox.DisplayRate.Total).ToArray();
        long allocatedStart = GC.GetTotalAllocatedBytes(false);
        int[] collectionsStart = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
        List<MemorySample>? soakSamples = null;
        if (options.Soak)
            soakSamples = await RunSoakAsync(TimeSpan.FromSeconds(options.Seconds));
        else
            await Task.Delay(TimeSpan.FromSeconds(options.Seconds));

        process.Refresh();
        double seconds = (double)(Clock.Ticks - ticksStart) / Stopwatch.Frequency;
        double cpu = (process.TotalProcessorTime - cpuStart).TotalSeconds / seconds * 100;
        var report = new StringBuilder();
        report.AppendLine($"Seconds: {seconds:0.0}");
        report.AppendLine($"Layout: {effectiveLayout}");
        report.AppendLine($"Pipeline: {options.Output}");
        report.AppendLine($"Renderer: {compositor.Description}");
        if (options.Videos.Count == 0)
            report.AppendLine($"Cameras: {devices.Count} ({string.Join(", ", devices.Select(device => device.Name))})");
        // Layout changes reopen the sources, so per-source counters only mean something without a soak.
        for (int i = 0; i < ExpectedTiles && !options.Soak; i++)
        {
            CameraSession? session = slots[i].Session;
            long frames = (session?.FramesCaptured ?? 0) - captured[i];
            long shown = slots[i].Mailbox.DisplayRate.Total - shownStart[i];
            report.AppendLine($"Tile {(char)('A' + i)}: {tiles[i].Picture.Width}x{tiles[i].Picture.Height} {FormatName(slots[i].Output)} " +
                $"capture {frames / seconds:0.0} fps, shown {shown / seconds:0.0} fps");
            if (options.Videos.Count == 0 && session is not null)
            {
                report.AppendLine($"  Native format: {Describe(session.NativeFormat)}");
                IEnumerable<string> offered = session.Formats
                    .GroupBy(format => $"{format.Width}x{format.Height} {format.Subtype}")
                    .Select(group => $"{group.Key} up to {group.Max(format => format.FrameRate):0.#} fps");
                report.AppendLine($"  Formats offered: {string.Join("; ", offered)}");
            }
        }
        report.AppendLine($"Present: {(compositor.PresentRate.Total - presentStart) / seconds:0.0} fps");
        report.AppendLine($"CPU: {cpu:0.0} % of one core");
        report.AppendLine($"Working set: {process.WorkingSet64 / (1024.0 * 1024.0):0.0} MB");
        report.AppendLine($"Managed allocations: {(GC.GetTotalAllocatedBytes(false) - allocatedStart) / seconds / 1024.0:0} KB/s, " +
            $"collections gen0 {GC.CollectionCount(0) - collectionsStart[0]}, gen1 {GC.CollectionCount(1) - collectionsStart[1]}, gen2 {GC.CollectionCount(2) - collectionsStart[2]}");
        if (soakSamples is not null)
            AppendSoakReport(report, soakSamples);
        if (options.PicturePath is { } picturePath)
            WriteBitmap(picturePath, await compositor.CaptureAsync());
        FinishAutomation(true, report.ToString());
    }

    private static void WriteBitmap(string path, CapturedImage image)
    {
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        int pixelBytes = image.Bgra.Length;
        writer.Write((ushort)0x4D42);
        writer.Write(54 + pixelBytes);
        writer.Write(0);
        writer.Write(54);
        writer.Write(40);
        writer.Write(image.Width);
        writer.Write(-image.Height);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0);
        writer.Write(pixelBytes);
        writer.Write(2835);
        writer.Write(2835);
        writer.Write(0);
        writer.Write(0);
        writer.Write(image.Bgra);
    }

    private string DescribeState()
    {
        var text = new StringBuilder();
        for (int i = 0; i < ExpectedTiles; i++)
            text.Append($"Tile {(char)('A' + i)}: {slots[i].Phase} {slots[i].FailureText}. ");
        text.Append($"Cameras found: {devices.Count} ({string.Join(", ", devices.Select(device => device.Name))}). ");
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
        {
            await Task.Delay(TimeSpan.FromSeconds(options.HoldSeconds));
            await WriteFinalStateAsync(options.ResultFile);
        }
        RequestExit();
    }

    // What an input-driven test did to the window: after the hold, the state the viewer ended up in.
    private async Task WriteFinalStateAsync(string? resultFile)
    {
        if (resultFile is null)
            return;
        try
        {
            RefreshScene();
            await Task.Delay(300);
            CapturedImage image = await compositor.CaptureAsync();
            var state = new StringBuilder();
            state.AppendLine($"Window: {image.Width} x {image.Height} px (scale {Surface.CompositionScaleX:0.##})");
            state.AppendLine($"Layout: {effectiveLayout} (setting {settings.Layout}, last dual {settings.LastDualLayout})");
            state.AppendLine($"Modes: full screen {settings.IsFullScreen}, borderless {settings.IsBorderless}, top most {settings.TopMost}, show FPS {settings.ShowFps}");
            state.AppendLine($"Inset: x {settings.InsetX:0.###}, y {settings.InsetY:0.###}, width {settings.InsetWidth:0.###}");
            state.AppendLine($"Context menu: opened {menusOpened} times, open now {menuOpen}");
            state.AppendLine($"Gestures: {gesturesBegun} begun, {gesturesCommitted} committed, {gesturesCancelled} cancelled");
            state.AppendLine("Slots: " + string.Join(", ", slots.Select((slot, i) =>
                $"{(char)('A' + i)} {slot.Phase}{(slot.FailureText is { } failure ? $" ({failure})" : "")}")));
            for (int i = 0; i < ExpectedTiles; i++)
            {
                CameraViewSettings view = tiles[i].View;
                state.AppendLine($"View {(char)('A' + i)}: x {view.X:0.###}, y {view.Y:0.###}, width {view.Width:0.###}, height {view.Height:0.###}, " +
                    $"preview {view.PreviewFrameRate:0.#} fps; bounds {tiles[i].Bounds.X},{tiles[i].Bounds.Y},{tiles[i].Bounds.Width}x{tiles[i].Bounds.Height}");
            }
            AppendTileLines(state, image, "Tile");
            File.WriteAllText(resultFile + ".final", state.ToString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Trace.TraceError($"Could not write the final state: {ex}");
        }
    }
}
