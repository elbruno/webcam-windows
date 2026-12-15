namespace WebcamWindows.Core;

public enum CameraLayoutMode
{
    Single,
    SideBySide,
    Vertical,
    PictureInPicture
}

public readonly record struct DualArrangement(RectI Primary, RectI Secondary);

public static class CameraLayout
{
    public const double DefaultInsetX = 0.68;
    public const double DefaultInsetY = 0.65;
    public const double DefaultInsetWidth = 0.28;
    public const int MinimumInsetWidth = 80;

    public static RectI Inset(SizeI container, double x, double y, double width, double aspect)
    {
        if (container.Width <= 0 || container.Height <= 0)
            return RectI.Empty;

        if (!double.IsFinite(aspect) || aspect <= 0)
            aspect = 4.0 / 3.0;
        if (!double.IsFinite(x)) x = DefaultInsetX;
        if (!double.IsFinite(y)) y = DefaultInsetY;
        if (!double.IsFinite(width) || width <= 0) width = DefaultInsetWidth;

        int maximumWidth = Math.Max(1, (int)Math.Min(container.Width, Math.Floor(container.Height * aspect)));
        int minimumWidth = Math.Min(MinimumInsetWidth, maximumWidth);
        int insetWidth = (int)Math.Clamp(Math.Round(width * container.Width), minimumWidth, maximumWidth);
        int insetHeight = (int)Math.Clamp(Math.Round(insetWidth / aspect), 1, container.Height);
        int left = (int)Math.Clamp(Math.Round(x * container.Width), 0, container.Width - insetWidth);
        int top = (int)Math.Clamp(Math.Round(y * container.Height), 0, container.Height - insetHeight);
        return new RectI(left, top, insetWidth, insetHeight);
    }

    // Tile rectangles inside the client area. Aspect ratios are those of each camera's visible area.
    public static DualArrangement Arrange(CameraLayoutMode mode, SizeI container, double aspectA, double aspectB,
        double insetX = DefaultInsetX, double insetY = DefaultInsetY, double insetWidth = DefaultInsetWidth)
    {
        aspectA = SanitizeAspect(aspectA);
        aspectB = SanitizeAspect(aspectB);
        var full = new RectI(0, 0, Math.Max(0, container.Width), Math.Max(0, container.Height));
        switch (mode)
        {
            case CameraLayoutMode.SideBySide:
                {
                    int firstWidth = (int)Math.Round(full.Width * aspectA / (aspectA + aspectB));
                    return new DualArrangement(
                        new RectI(0, 0, firstWidth, full.Height),
                        new RectI(firstWidth, 0, full.Width - firstWidth, full.Height));
                }
            case CameraLayoutMode.Vertical:
                {
                    int firstHeight = (int)Math.Round(full.Height * aspectB / (aspectA + aspectB));
                    return new DualArrangement(
                        new RectI(0, 0, full.Width, firstHeight),
                        new RectI(0, firstHeight, full.Width, full.Height - firstHeight));
                }
            case CameraLayoutMode.PictureInPicture:
                return new DualArrangement(full, Inset(container, insetX, insetY, insetWidth, aspectB));
            default:
                return new DualArrangement(full, RectI.Empty);
        }
    }

    // Aspect ratio the window should have so that the layout wastes no space.
    public static double FitAspect(CameraLayoutMode mode, double aspectA, double aspectB)
    {
        aspectA = SanitizeAspect(aspectA);
        aspectB = SanitizeAspect(aspectB);
        return mode switch
        {
            CameraLayoutMode.SideBySide => aspectA + aspectB,
            CameraLayoutMode.Vertical => 1 / (1 / aspectA + 1 / aspectB),
            _ => aspectA
        };
    }

    // The largest image rectangle with the given aspect that fits the area, centered.
    public static RectI Fit(SizeI area, double aspect)
    {
        aspect = SanitizeAspect(aspect);
        if (area.Width <= 0 || area.Height <= 0)
            return RectI.Empty;
        int width = area.Width;
        int height = Math.Max(1, (int)Math.Round(width / aspect));
        if (height > area.Height)
        {
            height = area.Height;
            width = Math.Max(1, (int)Math.Round(height * aspect));
        }
        return new RectI((area.Width - width) / 2, (area.Height - height) / 2, width, height);
    }

    // Layouts that need two cameras to make sense, in menu order.
    public static IReadOnlyList<CameraLayoutMode> DualModes { get; } =
        [CameraLayoutMode.SideBySide, CameraLayoutMode.Vertical, CameraLayoutMode.PictureInPicture];

    public static string DisplayName(CameraLayoutMode mode) => mode switch
    {
        CameraLayoutMode.SideBySide => "Side by side",
        CameraLayoutMode.Vertical => "Top and bottom",
        CameraLayoutMode.PictureInPicture => "Picture in picture",
        _ => "Single camera"
    };

    private static double SanitizeAspect(double aspect) =>
        double.IsFinite(aspect) && aspect > 0 ? aspect : 4.0 / 3.0;
}
