using System;
using System.Text.Json;
using WebcamWindows;
using Xunit;

namespace WebcamWindows.Tests
{
    public class DualViewerSettingsTests
    {
        [Fact]
        public void RestoresViewByDeviceIdentityWithoutChangingOtherCameras()
        {
            using var document = JsonDocument.Parse("""
                {"CameraViews":{"sony":{"X":0.4,"Y":0.2,"Width":0.2,"Height":0.6,"PreviewFrameRate":15},
                "surface":{"PreviewFrameRate":10}}}
                """);
            var views = CameraViewSettings.Read(document.RootElement);
            Assert.Equal(15, views["SONY"].PreviewFrameRate);
            Assert.Equal(0.2, views["sony"].Width);
            Assert.True(views["surface"].IsFullFrame);
            Assert.Equal(10, views["surface"].PreviewFrameRate);
            using var legacy = JsonDocument.Parse("""{"CaptureFrameRate":60}""");
            Assert.Empty(CameraViewSettings.Read(legacy.RootElement));
        }

        [Theory]
        [InlineData("""{"CameraViews":[]}""")]
        [InlineData("""{"CameraViews":{"camera":null}}""")]
        [InlineData("""{"CameraViews":{"camera":{"Width":0}}}""")]
        [InlineData("""{"CameraViews":{"camera":{"Height":-1}}}""")]
        [InlineData("""{"CameraViews":{"camera":{"PreviewFrameRate":121}}}""")]
        [InlineData("""{"CameraViews":{"camera":{"X":"wrong"}}}""")]
        public void RejectsMalformedFocusSettingsInsteadOfSilentlyResetting(string json)
        {
            using var document = JsonDocument.Parse(json);
            Assert.ThrowsAny<System.Exception>(() => CameraViewSettings.Read(document.RootElement));
        }

        [Fact]
        public void AcceptsSavedSettingsWithoutACameraName()
        {
            using JsonDocument document = JsonDocument.Parse("{\"LastWebcamName\":null}");

            Assert.Null(MainForm.GetStringSetting(document.RootElement, "LastWebcamName"));
        }

        [Theory]
        [InlineData("{\"SecondaryResolutionWidth\":640}")]
        [InlineData("{\"SecondaryResolutionWidth\":-640,\"SecondaryResolutionHeight\":480}")]
        [InlineData("{\"SecondaryResolutionWidth\":20000,\"SecondaryResolutionHeight\":100}")]
        [InlineData("{\"CameraLayout\":42}")]
        [InlineData("{\"LastDualLayout\":\"Single\"}")]
        [InlineData("{\"InsetX\":\"invalid\"}")]
        public void IgnoresMalformedOrUnsafeOptionalDualSettings(string json)
        {
            using JsonDocument document = JsonDocument.Parse(json);

            DualViewerSettings settings = DualViewerSettings.Read(document.RootElement);

            Assert.Equal(CameraLayoutMode.Single, settings.Layout);
            Assert.Equal(CameraLayoutMode.SideBySide, settings.LastDualLayout);
            Assert.Equal(System.Drawing.Size.Empty, settings.SecondaryResolution);
            Assert.Equal(0.68, settings.InsetX);
            Assert.Equal(0.65, settings.InsetY);
            Assert.Equal(0.28, settings.InsetWidth);
        }

        [Fact]
        public void ReadsCompatibleSettingsAndClampsInsetCoordinates()
        {
            using JsonDocument document = JsonDocument.Parse(
                "{\"SecondaryResolutionWidth\":640,\"SecondaryResolutionHeight\":480," +
                "\"CameraLayout\":\"PictureInPicture\",\"InsetX\":2}");

            DualViewerSettings settings = DualViewerSettings.Read(document.RootElement);

            Assert.Equal(640, settings.SecondaryResolution.Width);
            Assert.Equal(480, settings.SecondaryResolution.Height);
            Assert.Equal(CameraLayoutMode.PictureInPicture, settings.Layout);
            Assert.Equal(1, settings.InsetX);
        }
    }
}
