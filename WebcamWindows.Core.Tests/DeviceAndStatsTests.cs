using Xunit;

namespace WebcamWindows.Core.Tests;

public class DeviceTests
{
    [Fact]
    public void DeviceIdentitySurvivesReorderingAndDoesNotFallBackToDuplicateName()
    {
        var devices = new[]
        {
            new CameraDeviceInfo("Webcam", "second", 0),
            new CameraDeviceInfo("Webcam", "first", 1)
        };

        Assert.Equal(1, CameraDeviceInfo.FindIndex(devices, "FIRST", "Webcam"));
        Assert.Equal(-1, CameraDeviceInfo.FindIndex(devices, "missing", "Webcam"));
        Assert.Equal(0, CameraDeviceInfo.FindIndex(devices, null, "Webcam"));
    }

    [Fact]
    public void MissingIdGetsAStableIndexBasedIdentity()
    {
        Assert.Equal("index:2:Cam", new CameraDeviceInfo("Cam", "", 2).Id);
    }
}

public class DeviceLeaseTests
{
    [Fact]
    public async Task SameDeviceCannotBeLeasedTwiceUntilReleased()
    {
        var manager = new DeviceLeaseManager();
        IDisposable first = await manager.AcquireAsync("camera-one");

        try
        {
            ValueTask<IDisposable> pending = manager.AcquireAsync("CAMERA-ONE");
            Assert.False(pending.IsCompleted);
            first.Dispose();

            using IDisposable second = await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            first.Dispose();
        }
    }

    [Fact]
    public async Task DifferentDevicesCanBeLeasedConcurrently()
    {
        var manager = new DeviceLeaseManager();

        using IDisposable first = await manager.AcquireAsync("camera-one");
        using IDisposable second = await manager.AcquireAsync("camera-two").AsTask().WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task WaitingLeaseCanBeCancelledWithoutReleasingTheCurrentOwner()
    {
        var manager = new DeviceLeaseManager();
        using IDisposable first = await manager.AcquireAsync("camera-one");
        using var cancellation = new CancellationTokenSource();

        Task<IDisposable> waiting = manager.AcquireAsync("camera-one", cancellation.Token).AsTask();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public async Task DisposingALeaseTwiceReleasesOnlyOnce()
    {
        var manager = new DeviceLeaseManager();
        IDisposable first = await manager.AcquireAsync("camera-one");
        first.Dispose();
        first.Dispose();
        using IDisposable second = await manager.AcquireAsync("camera-one");
        await Assert.ThrowsAsync<TimeoutException>(
            () => manager.AcquireAsync("camera-one").AsTask().WaitAsync(TimeSpan.FromMilliseconds(100)));
    }

    [Fact]
    public async Task LeaseRequiresAStableDeviceIdentifier()
    {
        var manager = new DeviceLeaseManager();

        await Assert.ThrowsAsync<ArgumentException>(() => manager.AcquireAsync(" ").AsTask());
    }
}

public class RateCounterTests
{
    [Fact]
    public void SteadyThirtyFramesPerSecondReadsThirty()
    {
        var counter = new RateCounter();
        long interval = TimeSpan.TicksPerSecond / 30;
        long now = 0;
        for (int i = 0; i < 90; i++)
        {
            now = i * interval;
            counter.Record(now);
        }
        Assert.InRange(counter.Rate(now), 29.5, 30.5);
        Assert.Equal(90, counter.Total);
    }

    [Fact]
    public void RateDropsToZeroWhenFramesStop()
    {
        var counter = new RateCounter();
        for (int i = 0; i < 10; i++)
            counter.Record(i * TimeSpan.TicksPerSecond / 30);
        Assert.Equal(0, counter.Rate(10 * TimeSpan.TicksPerSecond));
    }

    [Fact]
    public void ResetClearsTheWindowAndTotal()
    {
        var counter = new RateCounter();
        counter.Record(0);
        counter.Record(TimeSpan.TicksPerSecond / 10);
        counter.Reset();
        Assert.Equal(0, counter.Total);
        Assert.Equal(0, counter.Rate(TimeSpan.TicksPerSecond / 10));
    }
}

public class FormatChooserTests
{
    private static readonly CameraFormat[] Formats =
    [
        new(1920, 1080, 30, "MJPG"),
        new(640, 480, 30, "YUY2"),
        new(640, 480, 30, "NV12"),
        new(640, 480, 15, "YUY2"),
        new(1280, 720, 60, "NV12"),
        new(1280, 720, 30, "YUY2")
    ];

    [Fact]
    public void DefaultsToTheSmallestResolutionAndTheCheapestFormat()
    {
        CameraFormat? chosen = FormatChooser.Choose(Formats, SizeI.Empty, 30);
        Assert.Equal(new CameraFormat(640, 480, 30, "NV12"), chosen);
    }

    [Fact]
    public void HonorsTheSavedResolutionWhenAvailable()
    {
        CameraFormat? chosen = FormatChooser.Choose(Formats, new SizeI(1280, 720), 60);
        Assert.Equal(new CameraFormat(1280, 720, 60, "NV12"), chosen);
    }

    [Fact]
    public void FallsBackToTheSmallestWhenTheSavedResolutionIsGone()
    {
        CameraFormat? chosen = FormatChooser.Choose(Formats, new SizeI(3840, 2160), 30);
        Assert.Equal(new SizeI(640, 480), chosen?.Size);
    }

    [Fact]
    public void PrefersARateThatReachesTheTarget()
    {
        CameraFormat? chosen = FormatChooser.Choose(Formats, new SizeI(1280, 720), 30);
        Assert.Equal(30, chosen?.FrameRate);
        CameraFormat? slow = FormatChooser.Choose(
            [new CameraFormat(640, 480, 15, "YUY2"), new CameraFormat(640, 480, 24, "YUY2")], default, 30);
        Assert.Equal(24, slow?.FrameRate);
    }

    [Fact]
    public void NoFormatsMeansNoChoice()
    {
        Assert.Null(FormatChooser.Choose([], new SizeI(640, 480), 30));
    }

    [Fact]
    public void ResolutionsAreDistinctAndSortedByArea()
    {
        Assert.Equal(
            [new SizeI(640, 480), new SizeI(1280, 720), new SizeI(1920, 1080)],
            FormatChooser.Resolutions(Formats));
    }
}
