namespace WebcamWindows.Core;

public sealed record CameraFormat(int Width, int Height, double FrameRate, string Subtype)
{
    public SizeI Size => new(Width, Height);
    public long Pixels => (long)Width * Height;
}

// Chooses the capture format. The default is the smallest size, like the WinForms viewer.
public static class FormatChooser
{
    public static IReadOnlyList<SizeI> Resolutions(IEnumerable<CameraFormat> formats) =>
        formats.Select(f => f.Size).Distinct().OrderBy(s => (long)s.Width * s.Height).ThenBy(s => s.Width).ToList();

    public static CameraFormat? Choose(IReadOnlyList<CameraFormat> formats, SizeI preferred, double targetFrameRate)
    {
        if (formats.Count == 0)
            return null;
        CameraFormat[] candidates = formats.Where(f => f.Size == preferred).ToArray();
        if (candidates.Length == 0)
        {
            long smallest = formats.Min(f => f.Pixels);
            candidates = formats.Where(f => f.Pixels == smallest).ToArray();
        }
        return candidates
            .OrderBy(f => f.FrameRate + 0.5 >= targetFrameRate ? 0 : 1)
            .ThenBy(f => Math.Abs(f.FrameRate - targetFrameRate))
            .ThenBy(f => SubtypeRank(f.Subtype))
            .First();
    }

    // Cheaper formats to convert come first.
    public static int SubtypeRank(string subtype) => subtype.ToUpperInvariant() switch
    {
        "NV12" => 0,
        "YUY2" => 1,
        "RGB32" or "ARGB32" => 2,
        "MJPG" => 3,
        _ => 4
    };
}
