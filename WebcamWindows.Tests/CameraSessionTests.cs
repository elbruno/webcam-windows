using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using WebcamWindows;
using Xunit;

namespace WebcamWindows.Tests
{
    public class CameraSessionTests
    {
        [Fact]
        public void CropsBeforeConversionAndNeverUpscalesTheSource()
        {
            using var source = new OpenCvSharp.Mat(80, 120, OpenCvSharp.MatType.CV_8UC3, new OpenCvSharp.Scalar(0, 0, 255));
            using (var blue = new OpenCvSharp.Mat(source, new OpenCvSharp.Rect(40, 20, 40, 40)))
                blue.SetTo(new OpenCvSharp.Scalar(255, 0, 0));
            using var resized = new OpenCvSharp.Mat();
            using var pool = new CameraBitmapPool();
            var view = new CameraViewSettings { X = 1d / 3, Y = 0.25, Width = 1d / 3, Height = 0.5 };
            Bitmap bitmap = OpenCvCameraCapture.ConvertFrame(source, resized, view, new Size(400, 400), pool);
            Assert.Equal(new Size(40, 40), bitmap.Size);
            Assert.Equal(Color.Blue.ToArgb(), bitmap.GetPixel(0, 0).ToArgb());
            pool.Return(bitmap);
            Bitmap smaller = OpenCvCameraCapture.ConvertFrame(source, resized, view, new Size(20, 10), pool);
            Assert.Equal(new Size(10, 10), smaller.Size);
            Assert.Equal(Color.Blue.ToArgb(), smaller.GetPixel(0, 0).ToArgb());
            pool.Return(smaller);
        }

        [Fact]
        public void BitmapPoolBoundsOwnershipAndRetiresOutstandingFramesSafely()
        {
            var pool = new CameraBitmapPool();
            Bitmap first = pool.Rent(new Size(10, 10), PixelFormat.Format24bppRgb);
            Bitmap second = pool.Rent(new Size(10, 10), PixelFormat.Format24bppRgb);
            Bitmap third = pool.Rent(new Size(10, 10), PixelFormat.Format24bppRgb);
            Assert.Null(pool.Rent(new Size(10, 10), PixelFormat.Format24bppRgb));
            pool.Return(second);
            Assert.Throws<InvalidOperationException>(() => pool.Return(second));
            Assert.Same(second, pool.Rent(new Size(10, 10), PixelFormat.Format24bppRgb));
            pool.Return(second);
            Bitmap resized = pool.Rent(new Size(20, 20), PixelFormat.Format24bppRgb);
            Assert.NotSame(second, resized);
            first.SetPixel(0, 0, Color.Blue);
            pool.Return(resized);
            pool.Dispose();
            Assert.Equal(Color.Blue.ToArgb(), first.GetPixel(0, 0).ToArgb());
            pool.Return(first);
            pool.Return(third);
            Assert.ThrowsAny<Exception>(() => first.GetPixel(0, 0));
        }

        [Fact]
        public async Task PreviewPacingSkipsConversionWithoutReopeningOrQueuingStaleFrames()
        {
            var capture = new PreviewCapture();
            await using var session = new CameraSession(() => capture, 120);
            session.ConfigurePreview(new CameraViewSettings { PreviewFrameRate = 15 }, new Size(20, 20));
            var sample = Stopwatch.StartNew();
            long firstConverted = 0;
            while (session.FramesCaptured < 50)
            {
                Assert.True(sample.Elapsed < TimeSpan.FromSeconds(5));
                Bitmap frame = session.TakeLatestFrame();
                if (frame != null)
                {
                    Assert.InRange(capture.Reads - frame.GetPixel(0, 0).R, 0, 12);
                    session.MarkFramePresented();
                    session.ReturnFrame(frame);
                }
                firstConverted = session.FramesConverted;
                await Task.Delay(2);
            }
            Assert.True(firstConverted < session.FramesCaptured / 2);
            Assert.InRange(firstConverted, 2, (long)Math.Ceiling(sample.Elapsed.TotalSeconds * 15) + 1);
            Assert.InRange(session.BitmapAllocations, 1, 3);
            Assert.InRange(session.LastPresentedFrameAgeMilliseconds, 0, 100);
            long before = session.FramesConverted;
            session.ConfigurePreview(new CameraViewSettings { PreviewFrameRate = 60 }, new Size(20, 20));
            Assert.True(SpinWait.SpinUntil(() => session.FramesConverted >= before + 5, TimeSpan.FromSeconds(2)));
            Assert.Equal(CameraSessionState.Running, session.State);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(15)]
        [InlineData(30)]
        [InlineData(60)]
        [InlineData(120)]
        public void FrameRateAcceptsSupportedBounds(double frameRate)
        {
            Assert.Equal(frameRate, CameraSession.NormalizeFrameRate(frameRate));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(120.1)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void FrameRateRejectsInvalidValues(double frameRate)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => CameraSession.NormalizeFrameRate(frameRate));
        }

        [Fact]
        public async Task FailureOfOneSessionDoesNotStopTheOther()
        {
            var firstCapture = new FakeCapture();
            var secondCapture = new FakeCapture();
            await using var first = new CameraSession(() => firstCapture);
            await using var second = new CameraSession(() => secondCapture);

            try
            {
                Assert.True(SpinWait.SpinUntil(() => first.State == CameraSessionState.Running &&
                    second.State == CameraSessionState.Running, TimeSpan.FromSeconds(5)));
                firstCapture.Finish();
                Assert.True(SpinWait.SpinUntil(() => first.State == CameraSessionState.Failed, TimeSpan.FromSeconds(5)));
                Assert.Contains("stopped delivering frames", first.Error);

                secondCapture.Add(Color.Blue);
                using Bitmap frame = WaitForFrame(second);
                Assert.Equal(Color.Blue.ToArgb(), frame.GetPixel(0, 0).ToArgb());
                Assert.Equal(CameraSessionState.Running, second.State);
            }
            finally
            {
                firstCapture.Finish();
                secondCapture.Finish();
            }
        }

        [Fact]
        public async Task ReturnsOnlyTheLatestFrameAndDisposesTheCapture()
        {
            var capture = new FakeCapture();
            await using var session = new CameraSession(() => capture);

            try
            {
                capture.Add(Color.Red);
                capture.Add(Color.Blue);
                Assert.True(SpinWait.SpinUntil(() => capture.ReadAttempts >= 3, TimeSpan.FromSeconds(5)));
                Assert.ThrowsAny<Exception>(() => capture.FirstFrame.GetPixel(0, 0));
                Assert.Equal(2, session.FramesCaptured);
                Assert.Equal(1, session.FramesReplaced);
                using Bitmap frame = session.TakeLatestFrame();
                Assert.NotNull(frame);
                Assert.Equal(Color.Blue.ToArgb(), frame.GetPixel(0, 0).ToArgb());
                Assert.Equal(1, session.FramesTaken);
                session.MarkFramePresented();
                Assert.Equal(1, session.FramesPresented);
                Assert.Null(session.TakeLatestFrame());
                Task stopping = session.StopAsync();
                capture.Finish();
                await stopping.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(capture.Disposed);
                Assert.Equal(CameraSessionState.Stopped, session.State);
            }
            finally
            {
                capture.Finish();
            }
        }

        [Fact]
        public async Task OpeningErrorIsReported()
        {
            await using var session = new CameraSession(() => throw new InvalidOperationException("Camera busy"));
            Assert.True(SpinWait.SpinUntil(() => session.State == CameraSessionState.Failed, TimeSpan.FromSeconds(5)));
            Assert.Equal("Camera busy", session.Error);
        }

        [Fact]
        public async Task StopWhileOpeningReleasesCaptureWithoutReading()
        {
            using var opening = new ManualResetEventSlim();
            using var finishOpening = new ManualResetEventSlim();
            var capture = new FakeCapture();
            await using var session = new CameraSession(() =>
            {
                opening.Set();
                finishOpening.Wait();
                return capture;
            });

            try
            {
                Assert.True(opening.Wait(TimeSpan.FromSeconds(5)));
                Task stopping = session.StopAsync();
                Assert.Equal(CameraSessionState.Stopping, session.State);
                capture.Finish();
                finishOpening.Set();
                await stopping.WaitAsync(TimeSpan.FromSeconds(5));
                await session.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(capture.Disposed);
                Assert.Equal(0, capture.ReadAttempts);
                Assert.Equal(CameraSessionState.Stopped, session.State);
            }
            finally
            {
                capture.Finish();
                finishOpening.Set();
            }
        }

        [Fact]
        public async Task ABlockedCaptureDoesNotBlockAnotherSession()
        {
            var blockedCapture = new FakeCapture();
            var healthyCapture = new FakeCapture();
            await using var blocked = new CameraSession(() => blockedCapture);
            await using var healthy = new CameraSession(() => healthyCapture);

            try
            {
                Assert.True(SpinWait.SpinUntil(() => blockedCapture.ReadAttempts >= 1, TimeSpan.FromSeconds(5)));
                Task stopping = blocked.StopAsync();
                Assert.False(stopping.IsCompleted);

                healthyCapture.Add(Color.Blue);
                using Bitmap frame = WaitForFrame(healthy);
                Assert.Equal(Color.Blue.ToArgb(), frame.GetPixel(0, 0).ToArgb());
                Assert.Equal(CameraSessionState.Running, healthy.State);

                blockedCapture.Finish();
                await stopping.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                blockedCapture.Finish();
                healthyCapture.Finish();
            }
        }

        [Fact]
        public async Task StopDisposesAnUnclaimedFrame()
        {
            var capture = new FakeCapture();
            await using var session = new CameraSession(() => capture);
            try
            {
                capture.Add(Color.Red);
                Assert.True(SpinWait.SpinUntil(() => capture.ReadAttempts >= 2, TimeSpan.FromSeconds(5)));
                Task stopping = session.StopAsync();
                capture.Finish();
                await stopping.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Null(session.TakeLatestFrame());
                Assert.ThrowsAny<Exception>(() => capture.FirstFrame.GetPixel(0, 0));
            }
            finally
            {
                capture.Finish();
            }
        }

        private static Bitmap WaitForFrame(CameraSession session)
        {
            Bitmap result = null;
            bool received = SpinWait.SpinUntil(() =>
            {
                Bitmap frame = session.TakeLatestFrame();
                if (frame == null)
                    return false;
                result = frame;
                return true;
            }, TimeSpan.FromSeconds(5));
            Assert.True(received, "The camera did not produce the expected frame.");
            return result;
        }

        private sealed class FakeCapture : ICameraCapture
        {
            private readonly BlockingCollection<Color> frames = new BlockingCollection<Color>();
            private int readAttempts;
            private int finished;
            public bool Disposed { get; private set; }
            public int ReadAttempts => Volatile.Read(ref readAttempts);
            public Bitmap FirstFrame { get; private set; }
            public Size Resolution => new Size(1, 1);
            public IReadOnlyList<Size> SupportedResolutions => Array.Empty<Size>();

            public void Add(Color color) => frames.Add(color);
            public void Finish()
            {
                if (Interlocked.Exchange(ref finished, 1) == 0)
                    frames.CompleteAdding();
            }

            public bool TryRead(out Bitmap frame)
            {
                int attempt = Interlocked.Increment(ref readAttempts);
                if (!frames.TryTake(out Color color, Timeout.Infinite))
                {
                    frame = null;
                    return false;
                }
                frame = new Bitmap(1, 1);
                frame.SetPixel(0, 0, color);
                if (attempt == 1)
                    FirstFrame = frame;
                return true;
            }

            public void Dispose()
            {
                Disposed = true;
                frames.Dispose();
            }
        }

        private sealed class PreviewCapture : IPreviewCameraCapture
        {
            private int reads;
            public int Reads => Volatile.Read(ref reads);
            public Size Resolution => new Size(20, 20);
            public IReadOnlyList<Size> SupportedResolutions => Array.Empty<Size>();
            public bool ReadSource() { Interlocked.Increment(ref reads); return true; }
            public Bitmap ConvertFrame(CameraViewSettings view, Size displaySize, CameraBitmapPool pool)
            {
                Bitmap bitmap = pool.Rent(Resolution, PixelFormat.Format24bppRgb);
                if (bitmap != null) bitmap.SetPixel(0, 0, Color.FromArgb(Reads % 256, 0, 0));
                return bitmap;
            }
            public bool TryRead(out Bitmap frame) => throw new InvalidOperationException("The native preview path should be used.");
            public void Dispose() { }
        }
    }
}
