using System.Diagnostics;
using System.Globalization;
using System.Text;
using WebcamWindows.Core;

namespace WebcamWindows.WinUI;

// The soak option of the benchmark: for the whole run the viewer keeps changing layout, window size, zoom and
// crop while the sources play, and the process memory is sampled so growth shows up in the report.
public sealed partial class MainWindow
{
    private static readonly TimeSpan SoakStep = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan SoakSampleInterval = TimeSpan.FromSeconds(15);
    private const int SoakStepsPerLayout = 8;

    private readonly record struct MemorySample(double Seconds, double WorkingSetMb, double PrivateMb, double ManagedMb, int Handles, int Threads);

    private async Task<List<MemorySample>> RunSoakAsync(TimeSpan duration)
    {
        CameraLayoutMode[] layouts = CanDual
            ? [CameraLayoutMode.SideBySide, CameraLayoutMode.Vertical, CameraLayoutMode.PictureInPicture, CameraLayoutMode.Single]
            : [CameraLayoutMode.Single];
        SizeI[] clients = [new(800, 450), new(1000, 560), new(640, 360), new(960, 540)];

        var samples = new List<MemorySample>();
        long start = Stopwatch.GetTimestamp();
        long nextSample = 0;
        for (int step = 0; ; step++)
        {
            TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
            if (elapsed >= duration)
                break;
            if (elapsed.Ticks >= nextSample)
            {
                samples.Add(TakeMemorySample(elapsed));
                nextSample += SoakSampleInterval.Ticks;
            }

            int phase = step % SoakStepsPerLayout;
            switch (phase)
            {
                case 0:
                    SetLayout(layouts[step / SoakStepsPerLayout % layouts.Length]);
                    break;
                case 1:
                    SizeI client = clients[step / SoakStepsPerLayout % clients.Length];
                    ResizeClient(client.Width, client.Height);
                    break;
                case 2:
                case 3:
                    ZoomTile(0, 1.5);
                    break;
                case 4:
                    CropTile(0);
                    break;
                case 5:
                    ZoomTile(Math.Min(1, ExpectedTiles - 1), 1.25);
                    break;
                case 6:
                    ResetView(0);
                    break;
                default:
                    ResetView(Math.Min(1, ExpectedTiles - 1));
                    break;
            }
            await Task.Delay(SoakStep);
        }
        samples.Add(TakeMemorySample(Stopwatch.GetElapsedTime(start)));
        return samples;
    }

    private void CropTile(int index)
    {
        Tile tile = tiles[index];
        if (!tile.HasPicture || tile.Image.IsEmpty)
            return;
        RectI area = tile.Image;
        var selection = new RectI(area.X + area.Width / 4, area.Y + area.Height / 4, area.Width / 2, area.Height / 2);
        StoreView(tile.Key, tile.View.Select(selection, area));
        RefreshScene();
    }

    private static MemorySample TakeMemorySample(TimeSpan elapsed)
    {
        using Process process = Process.GetCurrentProcess();
        const double Mb = 1024.0 * 1024.0;
        return new MemorySample(elapsed.TotalSeconds, process.WorkingSet64 / Mb, process.PrivateMemorySize64 / Mb,
            GC.GetTotalMemory(false) / Mb, process.HandleCount, process.Threads.Count);
    }

    // Compares the second quarter of the run with the last quarter, so start-up growth does not count.
    private static void AppendSoakReport(StringBuilder report, List<MemorySample> samples)
    {
        report.AppendLine("Soak: layout, window size, zoom and crop changed every 0.4 s");
        report.AppendLine("  time s | working set MB | private MB | managed MB | handles | threads");
        foreach (MemorySample sample in samples)
        {
            report.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"  {sample.Seconds,6:0} | {sample.WorkingSetMb,14:0.0} | {sample.PrivateMb,10:0.0} | {sample.ManagedMb,10:0.0} | {sample.Handles,7} | {sample.Threads,7}"));
        }

        double total = samples[^1].Seconds;
        MemorySample[] early = samples.Where(sample => sample.Seconds >= total * 0.25 && sample.Seconds < total * 0.5).ToArray();
        MemorySample[] late = samples.Where(sample => sample.Seconds >= total * 0.75).ToArray();
        if (early.Length == 0 || late.Length == 0)
        {
            report.AppendLine("Soak growth: too few samples to compare");
            return;
        }
        double privateGrowth = late.Average(sample => sample.PrivateMb) - early.Average(sample => sample.PrivateMb);
        double workingSetGrowth = late.Average(sample => sample.WorkingSetMb) - early.Average(sample => sample.WorkingSetMb);
        double handleGrowth = late.Average(sample => sample.Handles) - early.Average(sample => sample.Handles);
        report.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"Soak growth (second quarter to last quarter): private {privateGrowth:+0.0;-0.0} MB, working set {workingSetGrowth:+0.0;-0.0} MB, handles {handleGrowth:+0;-0}"));
    }
}
