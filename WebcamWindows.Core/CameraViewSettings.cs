using System.Text.Json;

namespace WebcamWindows.Core;

// Normalized crop rectangle and preview rate for one camera. Mirrors the WinForms behavior.
public sealed record CameraViewSettings
{
    public const int MaximumSavedViews = 64;

    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; } = 1;
    public double Height { get; init; } = 1;
    public double PreviewFrameRate { get; init; } = 30;

    public bool IsFullFrame => X == 0 && Y == 0 && Width == 1 && Height == 1;

    public CameraViewSettings Validate()
    {
        if (!double.IsFinite(X) || !double.IsFinite(Y) || !double.IsFinite(Width) ||
            !double.IsFinite(Height) || Width <= 0 || Height <= 0)
            throw new InvalidDataException("A camera focus area must have finite coordinates and positive dimensions.");
        if (!double.IsFinite(PreviewFrameRate) || PreviewFrameRate < 1 || PreviewFrameRate > 120)
            throw new InvalidDataException("Preview frame rate must be between 1 and 120 FPS.");
        double width = Math.Min(1, Width);
        double height = Math.Min(1, Height);
        return this with
        {
            X = Math.Clamp(X, 0, 1 - width),
            Y = Math.Clamp(Y, 0, 1 - height),
            Width = width,
            Height = height
        };
    }

    public RectI SourceRectangle(SizeI source)
    {
        if (source.Width <= 0 || source.Height <= 0)
            return RectI.Empty;
        int width = Math.Clamp((int)Math.Round(Width * source.Width), 1, source.Width);
        int height = Math.Clamp((int)Math.Round(Height * source.Height), 1, source.Height);
        int left = Math.Clamp((int)Math.Floor(X * source.Width), 0, source.Width - width);
        int top = Math.Clamp((int)Math.Floor(Y * source.Height), 0, source.Height - height);
        return new RectI(left, top, width, height);
    }

    // Aspect ratio of the visible area, or the fallback when the source size is not known yet.
    public double VisibleAspect(SizeI source, double fallback = 4d / 3)
    {
        SizeI visible = SourceRectangle(source).Size;
        return visible.Width > 0 && visible.Height > 0 ? (double)visible.Width / visible.Height : fallback;
    }

    // Largest centered rectangle with the image aspect ratio inside the client area.
    public static RectI ImageBounds(SizeI client, SizeI image)
    {
        if (client.Width <= 0 || client.Height <= 0 || image.Width <= 0 || image.Height <= 0)
            return RectI.Empty;
        double scale = Math.Min((double)client.Width / image.Width, (double)client.Height / image.Height);
        int width = Math.Max(1, (int)Math.Round(image.Width * scale));
        int height = Math.Max(1, (int)Math.Round(image.Height * scale));
        return new RectI((client.Width - width) / 2, (client.Height - height) / 2, width, height);
    }

    // Maps a selection made on the displayed image into this view.
    public CameraViewSettings Select(RectI selection, RectI image)
    {
        RectI clipped = RectI.Intersect(selection, image);
        if (clipped.Width <= 0 || clipped.Height <= 0)
            throw new ArgumentException("Select an area inside the camera image.", nameof(selection));
        return (this with
        {
            X = X + (double)(clipped.X - image.X) / image.Width * Width,
            Y = Y + (double)(clipped.Y - image.Y) / image.Height * Height,
            Width = (double)clipped.Width / image.Width * Width,
            Height = (double)clipped.Height / image.Height * Height
        }).Validate();
    }

    // Moves the visible area opposite to a drag of the displayed image.
    public CameraViewSettings Pan(int deltaX, int deltaY, RectI image)
    {
        if (image.Width <= 0 || image.Height <= 0)
            return this;
        return (this with
        {
            X = X - (double)deltaX / image.Width * Width,
            Y = Y - (double)deltaY / image.Height * Height
        }).Validate();
    }

    public CameraViewSettings Zoom(double factor, double anchorX, double anchorY, SizeI source)
    {
        if (!double.IsFinite(factor) || factor <= 0 || source.Width <= 0 || source.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(factor));
        anchorX = Math.Clamp(anchorX, 0, 1);
        anchorY = Math.Clamp(anchorY, 0, 1);
        double currentWidth = Math.Max(Width, 1d / source.Width);
        double currentHeight = Math.Max(Height, 1d / source.Height);
        double minimumFactor = Math.Max(1d / source.Width / currentWidth, 1d / source.Height / currentHeight);
        double maximumFactor = Math.Min(1 / currentWidth, 1 / currentHeight);
        factor = Math.Clamp(factor, minimumFactor, Math.Max(minimumFactor, maximumFactor));
        double width = Math.Min(1, currentWidth * factor);
        double height = Math.Min(1, currentHeight * factor);
        return (this with
        {
            X = Math.Min(X, 1 - currentWidth) + (currentWidth - width) * anchorX,
            Y = Math.Min(Y, 1 - currentHeight) + (currentHeight - height) * anchorY,
            Width = width,
            Height = height
        }).Validate();
    }

    public CameraViewSettings Reset() => this with { X = 0, Y = 0, Width = 1, Height = 1 };

    internal static CameraViewSettings Read(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Camera view settings must be a JSON object.");
        return new CameraViewSettings
        {
            X = ReadNumber(value, "X", 0),
            Y = ReadNumber(value, "Y", 0),
            Width = ReadNumber(value, "Width", 1),
            Height = ReadNumber(value, "Height", 1),
            PreviewFrameRate = ReadNumber(value, "PreviewFrameRate", 30)
        }.Validate();
    }

    // One bad entry is skipped with a warning so it cannot discard the other cameras' saved views.
    internal static Dictionary<string, CameraViewSettings> ReadAll(JsonElement root, List<string> warnings)
    {
        var result = new Dictionary<string, CameraViewSettings>(StringComparer.OrdinalIgnoreCase);
        if (!root.TryGetProperty("CameraViews", out JsonElement views) || views.ValueKind == JsonValueKind.Null)
            return result;
        if (views.ValueKind != JsonValueKind.Object)
        {
            warnings.Add("CameraViews must contain per-device view settings. The saved views were ignored.");
            return result;
        }
        foreach (JsonProperty property in views.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(property.Name))
            {
                warnings.Add("CameraViews contains an entry without a device ID. It was ignored.");
                continue;
            }
            if (result.Count >= MaximumSavedViews)
            {
                warnings.Add($"CameraViews has more than {MaximumSavedViews} devices. The extra entries were ignored.");
                break;
            }
            try
            {
                result[property.Name] = Read(property.Value);
            }
            catch (InvalidDataException ex)
            {
                warnings.Add($"The saved view for one camera was ignored: {ex.Message}");
            }
        }
        return result;
    }

    internal void Write(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteNumber("X", X);
        writer.WriteNumber("Y", Y);
        writer.WriteNumber("Width", Width);
        writer.WriteNumber("Height", Height);
        writer.WriteNumber("PreviewFrameRate", PreviewFrameRate);
        writer.WriteEndObject();
    }

    private static double ReadNumber(JsonElement element, string name, double fallback)
    {
        if (!element.TryGetProperty(name, out JsonElement value))
            return fallback;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double number))
            throw new InvalidDataException($"The camera view '{name}' setting must be a number.");
        return number;
    }
}
