using Xunit;

namespace WebcamWindows.Core.Tests;

public class CameraViewTests
{
    [Fact]
    public void FocusSelectionMapsThroughLetterboxingAndExistingCrop()
    {
        RectI bounds = CameraViewSettings.ImageBounds(new SizeI(400, 800), new SizeI(800, 400));
        Assert.Equal(new RectI(0, 300, 400, 200), bounds);
        var view = new CameraViewSettings { X = 0.25, Y = 0.25, Width = 0.5, Height = 0.5 };
        CameraViewSettings selected = view.Select(new RectI(100, 250, 200, 150), bounds);
        Assert.Equal(new RectI(300, 100, 200, 100), selected.SourceRectangle(new SizeI(800, 400)));
        Assert.Throws<ArgumentException>(() => view.Select(new RectI(0, 0, 40, 40), bounds));
    }

    [Fact]
    public void PanningPreservesPixelDimensionsAndStaysInsideSource()
    {
        var source = new SizeI(640, 480);
        var view = new CameraViewSettings { Width = 0.5, Height = 0.5 };
        foreach (double offset in new[] { 0d, 0.2137, 0.4999, 0.5 })
        {
            RectI crop = (view with { X = offset, Y = offset }).SourceRectangle(source);
            Assert.Equal(new SizeI(320, 240), crop.Size);
            Assert.True(crop.X >= 0 && crop.Y >= 0 && crop.Right <= source.Width && crop.Bottom <= source.Height);
        }
    }

    [Fact]
    public void DraggingMovesTheVisibleAreaOppositeToTheDragAndClamps()
    {
        var view = new CameraViewSettings { X = 0.25, Y = 0.25, Width = 0.5, Height = 0.5 };
        var image = new RectI(0, 0, 400, 200);
        CameraViewSettings moved = view.Pan(-100, 0, image);
        Assert.Equal(0.375, moved.X, 6);
        Assert.Equal(0.25, moved.Y, 6);
        CameraViewSettings clamped = view.Pan(100000, 100000, image);
        Assert.Equal(0, clamped.X);
        Assert.Equal(0, clamped.Y);
    }

    [Fact]
    public void FocusZoomKeepsThePointerAnchoredAndClampsToSourcePixels()
    {
        var view = new CameraViewSettings();
        var source = new SizeI(1280, 720);
        CameraViewSettings zoomed = view.Zoom(0.5, 0.75, 0.25, source);
        Assert.Equal(0.375, zoomed.X);
        Assert.Equal(0.125, zoomed.Y);
        Assert.Equal(0.5, zoomed.Width);
        Assert.Equal(0.5, zoomed.Height);
        CameraViewSettings minimum = zoomed.Zoom(0.0000001, 0.5, 0.5, source);
        RectI pixels = minimum.SourceRectangle(source);
        Assert.True(pixels.Width >= 1 && pixels.Height >= 1);
        Assert.Equal(view, zoomed.Zoom(100, 0.5, 0.5, source));
        var tiny = new CameraViewSettings { Width = double.Epsilon, Height = double.Epsilon };
        Assert.False(tiny.Zoom(2, 0.5, 0.5, source).SourceRectangle(source).IsEmpty);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    public void InvalidZoomFactorIsRejected(double factor)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CameraViewSettings().Zoom(factor, 0.5, 0.5, new SizeI(640, 480)));
    }

    [Fact]
    public void ValidationRejectsNonFiniteValuesAndClampsTheCrop()
    {
        Assert.Throws<InvalidDataException>(() => new CameraViewSettings { Width = 0 }.Validate());
        Assert.Throws<InvalidDataException>(() => new CameraViewSettings { X = double.NaN }.Validate());
        Assert.Throws<InvalidDataException>(() => new CameraViewSettings { PreviewFrameRate = 500 }.Validate());
        CameraViewSettings clamped = new CameraViewSettings { X = 0.9, Y = -2, Width = 0.5, Height = 4 }.Validate();
        Assert.Equal(0.5, clamped.X);
        Assert.Equal(0, clamped.Y);
        Assert.Equal(1, clamped.Height);
    }

    [Fact]
    public void VisibleAspectUsesTheCroppedArea()
    {
        var view = new CameraViewSettings { Width = 0.5, Height = 1 };
        Assert.Equal(0.5 * 16 / 9, view.VisibleAspect(new SizeI(1280, 720)), 3);
        Assert.Equal(4d / 3, view.VisibleAspect(SizeI.Empty));
    }
}

public class CameraLayoutTests
{
    [Fact]
    public void InsetKeepsNormalizedPositionAndAspectAcrossWindowSizes()
    {
        RectI large = CameraLayout.Inset(new SizeI(1200, 900), 0.2, 0.3, 0.25, 4.0 / 3);
        RectI small = CameraLayout.Inset(new SizeI(600, 450), 0.2, 0.3, 0.25, 4.0 / 3);

        Assert.Equal(new RectI(240, 270, 300, 225), large);
        Assert.Equal(new RectI(120, 135, 150, 112), small);
    }

    [Theory]
    [InlineData(100, 40, 0.99, 0.99, 0.8, 16.0 / 9)]
    [InlineData(1, 1, -3, 2, 0.5, 4.0 / 3)]
    [InlineData(300, 500, -0.5, 3, 4, 9.0 / 16)]
    public void InsetStaysInsideSmallAndExtremeWindows(
        int width, int height, double x, double y, double requestedWidth, double aspect)
    {
        RectI inset = CameraLayout.Inset(new SizeI(width, height), x, y, requestedWidth, aspect);
        Assert.True(inset.Width > 0 && inset.Height > 0);
        Assert.True(inset.X >= 0 && inset.Y >= 0);
        Assert.True(inset.Right <= width && inset.Bottom <= height);
        Assert.InRange(Math.Abs(inset.Height - inset.Width / aspect), 0, 1.0);
    }

    [Fact]
    public void EmptyWindowHasNoInset()
    {
        Assert.Equal(RectI.Empty, CameraLayout.Inset(SizeI.Empty, 0, 0, 0.3, 1));
    }

    [Theory]
    [InlineData(double.MaxValue)]
    [InlineData(double.Epsilon)]
    public void ExtremeAspectRatiosRemainWithinBounds(double aspect)
    {
        RectI inset = CameraLayout.Inset(new SizeI(1200, 900), 0.8, 0.8, 0.25, aspect);
        Assert.True(inset.Width > 0 && inset.Height > 0);
        Assert.True(inset.X >= 0 && inset.Y >= 0);
        Assert.True(inset.Right <= 1200 && inset.Bottom <= 900);
    }

    [Fact]
    public void SideBySideSplitsTheWidthByAspectRatio()
    {
        DualArrangement a = CameraLayout.Arrange(CameraLayoutMode.SideBySide, new SizeI(1400, 600), 16d / 9, 4d / 3);
        Assert.Equal(new RectI(0, 0, 800, 600), a.Primary);
        Assert.Equal(new RectI(800, 0, 600, 600), a.Secondary);
    }

    [Fact]
    public void VerticalSplitsTheHeightByAspectRatio()
    {
        DualArrangement a = CameraLayout.Arrange(CameraLayoutMode.Vertical, new SizeI(800, 900), 16d / 9, 4d / 3);
        Assert.Equal(800, a.Primary.Width);
        Assert.Equal(800, a.Secondary.Width);
        Assert.Equal(900, a.Primary.Height + a.Secondary.Height);
        Assert.Equal(a.Primary.Bottom, a.Secondary.Top);
    }

    [Fact]
    public void PictureInPictureFillsWithThePrimaryAndInsetsTheSecondary()
    {
        var container = new SizeI(1200, 900);
        DualArrangement a = CameraLayout.Arrange(CameraLayoutMode.PictureInPicture, container, 4d / 3, 4d / 3, 0.2, 0.3, 0.25);
        Assert.Equal(new RectI(0, 0, 1200, 900), a.Primary);
        Assert.Equal(new RectI(240, 270, 300, 225), a.Secondary);
    }

    [Fact]
    public void SingleModeHasNoSecondaryTile()
    {
        DualArrangement a = CameraLayout.Arrange(CameraLayoutMode.Single, new SizeI(800, 600), 1, 1);
        Assert.Equal(new RectI(0, 0, 800, 600), a.Primary);
        Assert.True(a.Secondary.IsEmpty);
    }

    [Fact]
    public void FitAspectRemovesBarsForEachLayout()
    {
        Assert.Equal(16d / 9 + 4d / 3, CameraLayout.FitAspect(CameraLayoutMode.SideBySide, 16d / 9, 4d / 3), 9);
        Assert.Equal(1 / (9d / 16 + 3d / 4), CameraLayout.FitAspect(CameraLayoutMode.Vertical, 16d / 9, 4d / 3), 9);
        Assert.Equal(16d / 9, CameraLayout.FitAspect(CameraLayoutMode.PictureInPicture, 16d / 9, 4d / 3), 9);
        Assert.Equal(4d / 3, CameraLayout.FitAspect(CameraLayoutMode.Single, double.NaN, 1), 9);
    }

    [Fact]
    public void FitCentersTheLargestRectangleWithTheAspect()
    {
        Assert.Equal(new RectI(0, 100, 800, 400), CameraLayout.Fit(new SizeI(800, 600), 2));
        Assert.Equal(new RectI(200, 0, 400, 600), CameraLayout.Fit(new SizeI(800, 600), 2d / 3));
    }
}

public class PictureInPictureTests
{
    [Fact]
    public void HitTestSeparatesHandleHeaderBorderAndContent()
    {
        var tile = new SizeI(300, 200);
        Assert.Equal(PipRegion.Resize, PictureInPicture.HitTest(tile, new PointI(295, 195), true));
        Assert.Equal(PipRegion.Move, PictureInPicture.HitTest(tile, new PointI(100, 10), true));
        Assert.Equal(PipRegion.Move, PictureInPicture.HitTest(tile, new PointI(2, 100), true));
        Assert.Equal(PipRegion.Content, PictureInPicture.HitTest(tile, new PointI(100, 100), true));
        Assert.Equal(PipRegion.Move, PictureInPicture.HitTest(tile, new PointI(100, 100), false));
        Assert.Equal(PipRegion.None, PictureInPicture.HitTest(tile, new PointI(-1, 5), true));
    }

    [Fact]
    public void MoveTranslatesToContainerFractions()
    {
        (double x, double y) = PictureInPicture.Move(new RectI(240, 270, 300, 225), 60, -90, new SizeI(1200, 900));
        Assert.Equal(0.25, x, 9);
        Assert.Equal(0.2, y, 9);
    }

    [Fact]
    public void ResizeKeepsAspectAndStaysInsideTheContainer()
    {
        var container = new SizeI(1200, 900);
        var start = new RectI(240, 270, 300, 225);
        Assert.Equal(400d / 1200, PictureInPicture.Resize(start, 100, 0, container, 4d / 3), 9);
        double huge = PictureInPicture.Resize(start, 100000, 100000, container, 4d / 3);
        Assert.True(huge * container.Width + start.X <= container.Width + 0.001);
        Assert.True(huge * container.Width / (4d / 3) + start.Y <= container.Height + 0.001);
        double tiny = PictureInPicture.Resize(start, -100000, -100000, container, 4d / 3);
        Assert.Equal(80d / 1200, tiny, 9);
    }
}
