using System;
using System.Drawing;
using System.Text.Json;
using WebcamWindows;
using Xunit;

namespace WebcamWindows.Tests
{
    public class DualViewerTests
    {
        [Fact]
        public void FailedResolutionChangeRecoversAndReportsBothFailures()
        {
            var changeError = new InvalidOperationException("change failed");
            var recoveryError = new InvalidOperationException("recovery failed");
            bool recovered = false;
            var result = MainForm.TryResolutionChange(() => throw changeError, () => recovered = true);
            Assert.True(recovered);
            Assert.Same(changeError, result.ChangeError);
            Assert.Null(result.RecoveryError);

            result = MainForm.TryResolutionChange(() => throw changeError, () => throw recoveryError);
            Assert.Same(changeError, result.ChangeError);
            Assert.Same(recoveryError, result.RecoveryError);
        }

        [Fact]
        public void SuccessfulResolutionChangeDoesNotRecover()
        {
            bool recovered = false;
            var result = MainForm.TryResolutionChange(() => { }, () => recovered = true);
            Assert.False(recovered);
            Assert.Null(result.ChangeError);
            Assert.Null(result.RecoveryError);
        }

        [Fact]
        public void InsetKeepsNormalizedPositionAndAspectAcrossWindowSizes()
        {
            Rectangle large = CameraLayout.Inset(new Size(1200, 900), 0.2, 0.3, 0.25, 4.0 / 3);
            Rectangle small = CameraLayout.Inset(new Size(600, 450), 0.2, 0.3, 0.25, 4.0 / 3);

            Assert.Equal(new Rectangle(240, 270, 300, 225), large);
            Assert.Equal(new Rectangle(120, 135, 150, 112), small);
        }

        [Theory]
        [InlineData(100, 40, 0.99, 0.99, 0.8, 16.0 / 9)]
        [InlineData(1, 1, -3, 2, 0.5, 4.0 / 3)]
        [InlineData(300, 500, -0.5, 3, 4, 9.0 / 16)]
        public void InsetStaysInsideSmallAndExtremeWindows(
            int width, int height, double x, double y, double requestedWidth, double aspect)
        {
            Rectangle inset = CameraLayout.Inset(new Size(width, height), x, y, requestedWidth, aspect);
            Assert.True(inset.Width > 0 && inset.Height > 0);
            Assert.True(inset.X >= 0 && inset.Y >= 0);
            Assert.True(inset.Right <= width && inset.Bottom <= height);
            Assert.InRange(Math.Abs(inset.Height - inset.Width / aspect), 0, 1.0);
        }

        [Fact]
        public void EmptyWindowHasNoInset()
        {
            Assert.Equal(Rectangle.Empty, CameraLayout.Inset(Size.Empty, 0, 0, 0.3, 1));
        }

        [Theory]
        [InlineData(double.MaxValue)]
        [InlineData(double.Epsilon)]
        public void ExtremeAspectRatiosRemainWithinBounds(double aspect)
        {
            Rectangle inset = CameraLayout.Inset(new Size(1200, 900), 0.8, 0.8, 0.25, aspect);
            Assert.True(inset.Width > 0 && inset.Height > 0);
            Assert.True(inset.X >= 0 && inset.Y >= 0);
            Assert.True(inset.Right <= 1200 && inset.Bottom <= 900);
        }

        [Fact]
        public void DeviceIdentitySurvivesReorderingAndDoesNotFallBackToDuplicateName()
        {
            var devices = new[]
            {
                new CameraDevice("Webcam", "second", 0),
                new CameraDevice("Webcam", "first", 1)
            };

            Assert.Equal(1, CameraDevice.FindIndex(devices, "FIRST", "Webcam"));
            Assert.Equal(-1, CameraDevice.FindIndex(devices, "missing", "Webcam"));
            Assert.Equal(0, CameraDevice.FindIndex(devices, null, "Webcam"));
        }

        [Fact]
        public void OldSettingsDefaultToSingleCameraMode()
        {
            using var json = JsonDocument.Parse("""{"LastWebcamName":"Webcam","ResolutionWidth":640}""");
            DualViewerSettings settings = DualViewerSettings.Read(json.RootElement);
            Assert.Equal(CameraLayoutMode.Single, settings.Layout);
            Assert.Equal(CameraLayoutMode.SideBySide, settings.LastDualLayout);
            Assert.Null(settings.SecondaryDeviceId);
            Assert.Equal(0.28, settings.InsetWidth);
        }

        [Fact]
        public void DualSettingsRestoreSelectionsAndClampInvalidGeometry()
        {
            using var json = JsonDocument.Parse("""
                {"PrimaryDeviceId":"one","SecondaryDeviceId":"two","SecondaryWebcamName":"Cam",
                 "SecondaryResolutionWidth":1280,"SecondaryResolutionHeight":720,
                 "CameraLayout":"PictureInPicture","InsetX":2,"InsetY":-1,"InsetWidth":0.4}
                """);
            DualViewerSettings settings = DualViewerSettings.Read(json.RootElement);
            Assert.Equal("one", settings.PrimaryDeviceId);
            Assert.Equal("two", settings.SecondaryDeviceId);
            Assert.Equal("Cam", settings.SecondaryName);
            Assert.Equal(new Size(1280, 720), settings.SecondaryResolution);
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
            using var json = JsonDocument.Parse($$"""{"CameraLayout":"Single","LastDualLayout":"{{savedLayout}}"}""");
            DualViewerSettings settings = DualViewerSettings.Read(json.RootElement);
            Assert.Equal(CameraLayoutMode.Single, settings.Layout);
            Assert.Equal(expected, settings.LastDualLayout.ToString());
        }

        [Fact]
        public void InvalidNewSettingsDoNotBreakLegacyConfiguration()
        {
            using var json = JsonDocument.Parse("""
                {"CameraLayout":"unknown","InsetX":"invalid","InsetY":null,"InsetWidth":-1,
                 "SecondaryResolutionWidth":"invalid","SecondaryResolutionHeight":720}
                """);
            DualViewerSettings settings = DualViewerSettings.Read(json.RootElement);
            Assert.Equal(CameraLayoutMode.Single, settings.Layout);
            Assert.Equal(0.68, settings.InsetX);
            Assert.Equal(0.65, settings.InsetY);
            Assert.Equal(0.28, settings.InsetWidth);
            Assert.Equal(Size.Empty, settings.SecondaryResolution);
        }
    }
}
