namespace WebcamWindows.Core;

// Small integer geometry types so the shared logic does not depend on System.Drawing.
public readonly record struct SizeI(int Width, int Height)
{
    public static SizeI Empty => default;

    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public readonly record struct PointI(int X, int Y);

public readonly record struct RectI(int X, int Y, int Width, int Height)
{
    public static RectI Empty => default;

    public int Left => X;
    public int Top => Y;
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public SizeI Size => new(Width, Height);
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public bool Contains(PointI point) =>
        point.X >= X && point.X < Right && point.Y >= Y && point.Y < Bottom;

    public static RectI FromLTRB(int left, int top, int right, int bottom) =>
        new(left, top, right - left, bottom - top);

    public static RectI Intersect(RectI first, RectI second)
    {
        int left = Math.Max(first.Left, second.Left);
        int top = Math.Max(first.Top, second.Top);
        int right = Math.Min(first.Right, second.Right);
        int bottom = Math.Min(first.Bottom, second.Bottom);
        return right > left && bottom > top ? FromLTRB(left, top, right, bottom) : Empty;
    }
}
