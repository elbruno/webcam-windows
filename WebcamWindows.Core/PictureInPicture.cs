namespace WebcamWindows.Core;

public enum PipRegion
{
    None,
    Content,
    Move,
    Resize
}

// Picture in picture hit testing and drag math, kept free of UI types so it can be tested.
public static class PictureInPicture
{
    public const int ResizeHandleSize = 18;
    public const int HeaderHeight = 24;
    public const int BorderSize = 6;

    public static PipRegion HitTest(SizeI tile, PointI point, bool contentPansView)
    {
        if (point.X < 0 || point.Y < 0 || point.X >= tile.Width || point.Y >= tile.Height)
            return PipRegion.None;
        if (point.X >= tile.Width - ResizeHandleSize && point.Y >= tile.Height - ResizeHandleSize)
            return PipRegion.Resize;
        bool inContent = point.X >= BorderSize && point.X < tile.Width - BorderSize &&
            point.Y >= HeaderHeight && point.Y < tile.Height - BorderSize;
        // A cropped view uses content drags to pan, so only the header and border move the inset.
        return inContent && contentPansView ? PipRegion.Content : PipRegion.Move;
    }

    public static (double X, double Y) Move(RectI startBounds, int deltaX, int deltaY, SizeI container)
    {
        if (container.IsEmpty)
            return (CameraLayout.DefaultInsetX, CameraLayout.DefaultInsetY);
        return ((double)(startBounds.X + deltaX) / container.Width,
            (double)(startBounds.Y + deltaY) / container.Height);
    }

    // Aspect-preserving resize from the bottom-right handle. Returns the width as a container fraction.
    public static double Resize(RectI startBounds, int deltaX, int deltaY, SizeI container, double aspect)
    {
        if (container.IsEmpty)
            return CameraLayout.DefaultInsetWidth;
        if (!double.IsFinite(aspect) || aspect <= 0)
            aspect = 4.0 / 3.0;
        double delta = Math.Abs(deltaX) >= Math.Abs(deltaY * aspect) ? deltaX : deltaY * aspect;
        double available = Math.Min(container.Width - startBounds.X,
            (container.Height - startBounds.Y) * aspect);
        double minimum = Math.Min(CameraLayout.MinimumInsetWidth, available);
        return Math.Clamp(startBounds.Width + delta, minimum, Math.Max(minimum, available)) / container.Width;
    }
}
