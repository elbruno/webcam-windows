using Xunit;

namespace WebcamWindows.Core.Tests;

public class ViewerSettingsTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "wcw-core-" + Guid.NewGuid().ToString("N"));

    public ViewerSettingsTests() => Directory.CreateDirectory(directory);

    public void Dispose() => Directory.Delete(directory, true);

    private static ViewerSettings Parse(string json, out List<string> warnings)
    {
        warnings = [];
        return ViewerSettings.Parse(json, warnings);
    }

    [Fact]
    public void OldSettingsDefaultToSingleCameraMode()
    {
        ViewerSettings settings = Parse("""{"LastWebcamName":"Webcam","ResolutionWidth":640,"ResolutionHeight":480}""", out var warnings);
        Assert.Equal(CameraLayoutMode.Single, settings.Layout);
        Assert.Equal(CameraLayoutMode.SideBySide, settings.LastDualLayout);
        Assert.Null(settings.SecondaryDeviceId);
        Assert.Equal(0.28, settings.InsetWidth);
        Assert.Equal(30, settings.CaptureFrameRate);
        Assert.True(settings.IsWebcamEnabled);
        Assert.Equal(ViewerSettings.DefaultBackgroundArgb, settings.BackgroundColorArgb);
        Assert.Equal("Webcam", settings.LastWebcamName);
        Assert.Empty(warnings);
    }

    [Fact]
    public void DualSettingsRestoreSelectionsAndClampInvalidGeometry()
    {
        ViewerSettings settings = Parse("""
            {"PrimaryDeviceId":"one","SecondaryDeviceId":"two","SecondaryWebcamName":"Cam",
             "SecondaryResolutionWidth":1280,"SecondaryResolutionHeight":720,
             "CameraLayout":"PictureInPicture","InsetX":2,"InsetY":-1,"InsetWidth":0.4}
            """, out _);
        Assert.Equal("one", settings.PrimaryDeviceId);
        Assert.Equal("two", settings.SecondaryDeviceId);
        Assert.Equal("Cam", settings.SecondaryWebcamName);
        Assert.Equal(new SizeI(1280, 720), settings.SecondaryResolution);
        Assert.Equal(CameraLayoutMode.PictureInPicture, settings.Layout);
        Assert.Equal(CameraLayoutMode.PictureInPicture, settings.LastDualLayout);
        Assert.Equal(1, settings.InsetX);
        Assert.Equal(0, settings.InsetY);
        Assert.Equal(0.4, settings.InsetWidth);
    }

    [Theory]
    [InlineData("Vertical", "Vertical")]
    [InlineData("Single", "SideBySide")]
    [InlineData("invalid", "SideBySide")]
    public void SingleModeRestoresOnlyValidTwoCameraLayouts(string savedLayout, string expected)
    {
        ViewerSettings settings = Parse($$"""{"CameraLayout":"Single","LastDualLayout":"{{savedLayout}}"}""", out _);
        Assert.Equal(CameraLayoutMode.Single, settings.Layout);
        Assert.Equal(expected, settings.LastDualLayout.ToString());
    }

    [Fact]
    public void InvalidValuesFallBackIndividuallyAndKeepTheRest()
    {
        ViewerSettings settings = Parse("""
            {"LastWebcamName":"Keep","CameraLayout":"unknown","InsetX":"invalid","InsetY":null,"InsetWidth":-1,
             "SecondaryResolutionWidth":"invalid","SecondaryResolutionHeight":720,
             "CaptureFrameRate":500,"IsFullScreen":"yes","TopMost":true}
            """, out var warnings);
        Assert.Equal("Keep", settings.LastWebcamName);
        Assert.True(settings.TopMost);
        Assert.False(settings.IsFullScreen);
        Assert.Equal(CameraLayoutMode.Single, settings.Layout);
        Assert.Equal(0.68, settings.InsetX);
        Assert.Equal(0.65, settings.InsetY);
        Assert.Equal(0.28, settings.InsetWidth);
        Assert.True(settings.SecondaryResolution.IsEmpty);
        Assert.Equal(30, settings.CaptureFrameRate);
        Assert.NotEmpty(warnings);
    }

    [Fact]
    public void UnsafeResolutionsAreIgnored()
    {
        ViewerSettings settings = Parse(
            """{"ResolutionWidth":20000,"ResolutionHeight":100,"SecondaryResolutionWidth":16384,"SecondaryResolutionHeight":16384}""",
            out var warnings);
        Assert.True(settings.PrimaryResolution.IsEmpty);
        Assert.True(settings.SecondaryResolution.IsEmpty);
        Assert.Equal(2, warnings.Count);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2,3]")]
    [InlineData("")]
    public void UnusableDocumentsYieldDefaultsWithAWarning(string json)
    {
        ViewerSettings settings = Parse(json, out var warnings);
        Assert.Single(warnings);
        Assert.Equal(CameraLayoutMode.Single, settings.Layout);
    }

    [Fact]
    public void OversizedDocumentsAreRejected()
    {
        string json = "{\"LastWebcamName\":\"" + new string('x', ViewerSettings.MaximumFileBytes) + "\"}";
        ViewerSettings settings = Parse(json, out var warnings);
        Assert.Null(settings.LastWebcamName);
        Assert.Single(warnings);
    }

    [Fact]
    public void BadCameraViewEntriesAreSkippedWithoutLosingGoodOnes()
    {
        ViewerSettings settings = Parse("""
            {"CameraViews":{"good":{"X":0.25,"Y":0.25,"Width":0.5,"Height":0.5,"PreviewFrameRate":15},
                            "bad":{"Width":0},"worse":"text"}}
            """, out var warnings);
        Assert.Single(settings.CameraViews);
        CameraViewSettings view = settings.ViewFor("GOOD");
        Assert.Equal(0.5, view.Width);
        Assert.Equal(15, view.PreviewFrameRate);
        Assert.Equal(2, warnings.Count);
    }

    [Fact]
    public void TooManyCameraViewsAreCapped()
    {
        string entries = string.Join(",", Enumerable.Range(0, 70).Select(i => $"\"cam{i}\":{{}}"));
        ViewerSettings settings = Parse("{\"CameraViews\":{" + entries + "}}", out var warnings);
        Assert.Equal(CameraViewSettings.MaximumSavedViews, settings.CameraViews.Count);
        Assert.Single(warnings);
    }

    [Fact]
    public void ViewForUnknownDeviceUsesTheCaptureRate()
    {
        var settings = new ViewerSettings { CaptureFrameRate = 15 };
        Assert.True(settings.ViewFor("none").IsFullFrame);
        Assert.Equal(15, settings.ViewFor(null).PreviewFrameRate);
    }

    [Fact]
    public void WindowBoundsRoundTripAndRejectImplausibleValues()
    {
        ViewerSettings good = Parse("""{"WindowX":10,"WindowY":20,"WindowWidth":800,"WindowHeight":600}""", out _);
        Assert.Equal((10, 20, 800, 600), (good.WindowX, good.WindowY, good.WindowWidth, good.WindowHeight));
        ViewerSettings bad = Parse("""{"WindowX":10,"WindowY":20,"WindowWidth":5,"WindowHeight":600}""", out _);
        Assert.Null(bad.WindowWidth);
        Assert.Null(bad.WindowX);
    }

    [Fact]
    public void SerializationRoundTripsEveryField()
    {
        var original = new ViewerSettings
        {
            LastWebcamName = "Cam A",
            ResolutionWidth = 1280,
            ResolutionHeight = 720,
            IsWebcamEnabled = false,
            IsFullScreen = true,
            TopMost = true,
            MinimizeToTrayEnabled = true,
            IsBorderless = true,
            BackgroundColorArgb = unchecked((int)0xFF202020),
            PrimaryDeviceId = "primary",
            SecondaryDeviceId = "secondary",
            SecondaryWebcamName = "Cam B",
            SecondaryResolutionWidth = 640,
            SecondaryResolutionHeight = 480,
            Layout = CameraLayoutMode.Vertical,
            LastDualLayout = CameraLayoutMode.PictureInPicture,
            InsetX = 0.1,
            InsetY = 0.2,
            InsetWidth = 0.3,
            CaptureFrameRate = 15,
            ShowFps = true,
            WindowX = -5,
            WindowY = 7,
            WindowWidth = 1000,
            WindowHeight = 700
        };
        original.CameraViews["primary"] = new CameraViewSettings
        {
            X = 0.1, Y = 0.2, Width = 0.5, Height = 0.4, PreviewFrameRate = 60
        };

        ViewerSettings copy = Parse(original.ToJson(), out var warnings);

        Assert.Empty(warnings);
        Assert.Equal(original.ToJson(), copy.ToJson());
        Assert.Equal(CameraLayoutMode.Vertical, copy.Layout);
        Assert.Equal(CameraLayoutMode.PictureInPicture, copy.LastDualLayout);
        Assert.Equal(original.CameraViews["primary"], copy.CameraViews["PRIMARY"]);
        Assert.Equal(ViewerSettings.CurrentSchemaVersion, copy.SchemaVersion);
    }

    [Fact]
    public void StoreSavesAtomicallyAndLoadsBack()
    {
        string path = Path.Combine(directory, "nested", "WebcamWindows.WinUI.json");
        SettingsStore.Save(path, new ViewerSettings { LastWebcamName = "Saved" });
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));

        SettingsLoadResult result = SettingsStore.Load(path);
        Assert.Equal("Saved", result.Settings.LastWebcamName);
        Assert.False(result.ImportedLegacy);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void StoreImportsTheWinFormsFileOnceWithoutChangingIt()
    {
        string legacy = Path.Combine(directory, "WebcamWindows.json");
        string current = Path.Combine(directory, "WebcamWindows.WinUI.json");
        const string content = """{"LastWebcamName":"Legacy","CameraLayout":"SideBySide","CameraViews":{"id":{"Width":0.5}}}""";
        File.WriteAllText(legacy, content);

        SettingsLoadResult first = SettingsStore.Load(current, legacy);
        Assert.True(first.ImportedLegacy);
        Assert.Equal("Legacy", first.Settings.LastWebcamName);
        Assert.Equal(CameraLayoutMode.SideBySide, first.Settings.Layout);
        Assert.Equal(0.5, first.Settings.ViewFor("id").Width);

        SettingsStore.Save(current, first.Settings);
        SettingsLoadResult second = SettingsStore.Load(current, legacy);
        Assert.False(second.ImportedLegacy);
        Assert.Equal(content, File.ReadAllText(legacy));
    }

    [Fact]
    public void StoreReportsCorruptAndOversizedFilesAndUsesDefaults()
    {
        string path = Path.Combine(directory, "settings.json");
        File.WriteAllText(path, "{ broken");
        SettingsLoadResult corrupt = SettingsStore.Load(path);
        Assert.Single(corrupt.Warnings);
        Assert.Equal(CameraLayoutMode.Single, corrupt.Settings.Layout);

        File.WriteAllText(path, new string(' ', ViewerSettings.MaximumFileBytes + 1));
        SettingsLoadResult big = SettingsStore.Load(path);
        Assert.Single(big.Warnings);
    }

    [Fact]
    public void MissingFilesYieldDefaultsWithoutWarnings()
    {
        SettingsLoadResult result = SettingsStore.Load(Path.Combine(directory, "none.json"), Path.Combine(directory, "none2.json"));
        Assert.Empty(result.Warnings);
        Assert.False(result.ImportedLegacy);
        Assert.Equal(new ViewerSettings().ToJson(), result.Settings.ToJson());
    }
}
