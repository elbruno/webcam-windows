using System.Buffers;
using System.Text;
using System.Text.Json;

namespace WebcamWindows.Core;

// Persisted viewer state. The key names match the WinForms file so one parser reads both.
public sealed class ViewerSettings
{
    public const int CurrentSchemaVersion = 1;
    public const int MaximumFileBytes = 64 * 1024;
    public const int DefaultBackgroundArgb = unchecked((int)0xFF000000);

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string? LastWebcamName { get; set; }
    public int ResolutionWidth { get; set; }
    public int ResolutionHeight { get; set; }
    public bool IsWebcamEnabled { get; set; } = true;
    public bool IsFullScreen { get; set; }
    public bool TopMost { get; set; }
    public bool MinimizeToTrayEnabled { get; set; }
    public bool IsBorderless { get; set; }
    public int BackgroundColorArgb { get; set; } = DefaultBackgroundArgb;
    public string? PrimaryDeviceId { get; set; }
    public string? SecondaryDeviceId { get; set; }
    public string? SecondaryWebcamName { get; set; }
    public int SecondaryResolutionWidth { get; set; }
    public int SecondaryResolutionHeight { get; set; }
    public CameraLayoutMode Layout { get; set; } = CameraLayoutMode.Single;
    public CameraLayoutMode LastDualLayout { get; set; } = CameraLayoutMode.SideBySide;
    public double InsetX { get; set; } = CameraLayout.DefaultInsetX;
    public double InsetY { get; set; } = CameraLayout.DefaultInsetY;
    public double InsetWidth { get; set; } = CameraLayout.DefaultInsetWidth;
    public double CaptureFrameRate { get; set; } = 30;
    public bool ShowFps { get; set; }
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public int? WindowWidth { get; set; }
    public int? WindowHeight { get; set; }
    public Dictionary<string, CameraViewSettings> CameraViews { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public SizeI PrimaryResolution => new(ResolutionWidth, ResolutionHeight);
    public SizeI SecondaryResolution => new(SecondaryResolutionWidth, SecondaryResolutionHeight);

    public CameraViewSettings ViewFor(string? deviceId) =>
        deviceId != null && CameraViews.TryGetValue(deviceId, out CameraViewSettings? view)
            ? view
            : new CameraViewSettings { PreviewFrameRate = CaptureFrameRate };

    // Parses a settings document. Invalid values fall back to defaults and add a warning, so one bad
    // key never loses the rest. A document that is not usable at all yields defaults and a warning.
    public static ViewerSettings Parse(string json, List<string> warnings)
    {
        var settings = new ViewerSettings();
        if (Encoding.UTF8.GetByteCount(json) > MaximumFileBytes)
        {
            warnings.Add("The settings file exceeds the 64 KB safety limit. Defaults were used.");
            return settings;
        }
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
                MaxDepth = 16
            });
        }
        catch (JsonException ex)
        {
            warnings.Add($"The settings file is not valid JSON ({ex.Message}). Defaults were used.");
            return settings;
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                warnings.Add("The settings document must contain a JSON object. Defaults were used.");
                return settings;
            }
            new Reader(root, warnings).Fill(settings);
        }
        return settings;
    }

    public string ToJson()
    {
        var buffer = new ArrayBufferWriter<byte>(2048);
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("SchemaVersion", CurrentSchemaVersion);
            if (LastWebcamName != null) writer.WriteString("LastWebcamName", LastWebcamName);
            writer.WriteNumber("ResolutionWidth", ResolutionWidth);
            writer.WriteNumber("ResolutionHeight", ResolutionHeight);
            writer.WriteBoolean("IsWebcamEnabled", IsWebcamEnabled);
            writer.WriteBoolean("IsFullScreen", IsFullScreen);
            writer.WriteBoolean("TopMost", TopMost);
            writer.WriteBoolean("MinimizeToTrayEnabled", MinimizeToTrayEnabled);
            writer.WriteBoolean("IsBorderless", IsBorderless);
            writer.WriteNumber("BackgroundColorArgb", BackgroundColorArgb);
            if (PrimaryDeviceId != null) writer.WriteString("PrimaryDeviceId", PrimaryDeviceId);
            if (SecondaryDeviceId != null) writer.WriteString("SecondaryDeviceId", SecondaryDeviceId);
            if (SecondaryWebcamName != null) writer.WriteString("SecondaryWebcamName", SecondaryWebcamName);
            writer.WriteNumber("SecondaryResolutionWidth", SecondaryResolutionWidth);
            writer.WriteNumber("SecondaryResolutionHeight", SecondaryResolutionHeight);
            writer.WriteString("CameraLayout", Layout.ToString());
            writer.WriteString("LastDualLayout", LastDualLayout.ToString());
            writer.WriteNumber("InsetX", InsetX);
            writer.WriteNumber("InsetY", InsetY);
            writer.WriteNumber("InsetWidth", InsetWidth);
            writer.WriteNumber("CaptureFrameRate", CaptureFrameRate);
            writer.WriteBoolean("ShowFps", ShowFps);
            if (WindowX is int x) writer.WriteNumber("WindowX", x);
            if (WindowY is int y) writer.WriteNumber("WindowY", y);
            if (WindowWidth is int w) writer.WriteNumber("WindowWidth", w);
            if (WindowHeight is int h) writer.WriteNumber("WindowHeight", h);
            writer.WriteStartObject("CameraViews");
            foreach ((string id, CameraViewSettings view) in CameraViews)
            {
                writer.WritePropertyName(id);
                view.Write(writer);
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        string json = Encoding.UTF8.GetString(buffer.WrittenSpan);
        if (buffer.WrittenCount > MaximumFileBytes)
            throw new InvalidDataException("The viewer settings exceed the 64 KB safety limit.");
        return json;
    }

    public static bool IsValidResolution(int width, int height) =>
        width > 0 && height > 0 && width <= 16384 && height <= 16384 && (long)width * height <= 100_000_000;

    private sealed class Reader(JsonElement root, List<string> warnings)
    {
        public void Fill(ViewerSettings s)
        {
            s.LastWebcamName = String("LastWebcamName", null);
            int width = Int("ResolutionWidth", 0);
            int height = Int("ResolutionHeight", 0);
            if (IsValidResolution(width, height))
            {
                s.ResolutionWidth = width;
                s.ResolutionHeight = height;
            }
            else if (width != 0 || height != 0)
                warnings.Add("The saved primary camera resolution is outside the supported limits and was ignored.");

            s.IsWebcamEnabled = Bool("IsWebcamEnabled", true);
            s.IsFullScreen = Bool("IsFullScreen", false);
            s.TopMost = Bool("TopMost", false);
            s.MinimizeToTrayEnabled = Bool("MinimizeToTrayEnabled", false);
            s.IsBorderless = Bool("IsBorderless", false);
            s.ShowFps = Bool("ShowFps", false);
            s.BackgroundColorArgb = Int("BackgroundColorArgb", DefaultBackgroundArgb);

            double fps = Double("CaptureFrameRate", 30);
            if (double.IsFinite(fps) && fps >= 1 && fps <= 120)
                s.CaptureFrameRate = fps;
            else
                warnings.Add("The saved frame rate must be between 1 and 120 FPS. 30 FPS was used.");

            s.PrimaryDeviceId = String("PrimaryDeviceId", null);
            s.SecondaryDeviceId = String("SecondaryDeviceId", null);
            s.SecondaryWebcamName = String("SecondaryWebcamName", null);
            int secondWidth = Int("SecondaryResolutionWidth", 0);
            int secondHeight = Int("SecondaryResolutionHeight", 0);
            if (IsValidResolution(secondWidth, secondHeight))
            {
                s.SecondaryResolutionWidth = secondWidth;
                s.SecondaryResolutionHeight = secondHeight;
            }
            else if (secondWidth != 0 || secondHeight != 0)
                warnings.Add("The saved secondary camera resolution is outside the supported limits and was ignored.");

            CameraLayoutMode? layout = ReadLayout("CameraLayout");
            if (layout is CameraLayoutMode parsed)
                s.Layout = parsed;
            if (s.Layout != CameraLayoutMode.Single)
                s.LastDualLayout = s.Layout;
            if (ReadLayout("LastDualLayout") is CameraLayoutMode last && last != CameraLayoutMode.Single)
                s.LastDualLayout = last;

            s.InsetX = Clamped("InsetX", CameraLayout.DefaultInsetX, 0, 1);
            s.InsetY = Clamped("InsetY", CameraLayout.DefaultInsetY, 0, 1);
            s.InsetWidth = Clamped("InsetWidth", CameraLayout.DefaultInsetWidth, 0.01, 1, mustBePositive: true);

            ReadWindow(s);
            s.CameraViews = CameraViewSettings.ReadAll(root, warnings);
        }

        private void ReadWindow(ViewerSettings s)
        {
            int? width = OptionalInt("WindowWidth");
            int? height = OptionalInt("WindowHeight");
            int? x = OptionalInt("WindowX");
            int? y = OptionalInt("WindowY");
            if (width is int w && height is int h && w >= 160 && h >= 120 && w <= 32768 && h <= 32768)
            {
                s.WindowWidth = w;
                s.WindowHeight = h;
                if (x is int left && y is int top && Math.Abs(left) <= 100_000 && Math.Abs(top) <= 100_000)
                {
                    s.WindowX = left;
                    s.WindowY = top;
                }
            }
        }

        private string? String(string name, string? fallback)
        {
            if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
                return fallback;
            if (value.ValueKind == JsonValueKind.String)
                return value.GetString();
            warnings.Add($"The '{name}' setting must be a string and was ignored.");
            return fallback;
        }

        private int Int(string name, int fallback) => OptionalInt(name) ?? fallback;

        private int? OptionalInt(string name)
        {
            if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
                return null;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int result))
                return result;
            warnings.Add($"The '{name}' setting must be an integer and was ignored.");
            return null;
        }

        private bool Bool(string name, bool fallback)
        {
            if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
                return fallback;
            if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return value.GetBoolean();
            warnings.Add($"The '{name}' setting must be true or false and was ignored.");
            return fallback;
        }

        private double Double(string name, double fallback)
        {
            if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
                return fallback;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double result))
                return result;
            warnings.Add($"The '{name}' setting must be a number and was ignored.");
            return fallback;
        }

        private double Clamped(string name, double fallback, double min, double max, bool mustBePositive = false)
        {
            double value = Double(name, fallback);
            if (!double.IsFinite(value) || (mustBePositive && value <= 0))
                return fallback;
            return Math.Clamp(value, min, max);
        }

        private CameraLayoutMode? ReadLayout(string name)
        {
            if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String)
                return null;
            return Enum.TryParse(value.GetString(), out CameraLayoutMode parsed) && Enum.IsDefined(parsed)
                ? parsed
                : null;
        }
    }
}
