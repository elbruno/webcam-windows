using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using WebcamWindows;
using Xunit;

namespace WebcamWindows.Tests
{
    public class CameraSessionTests
    {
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
    }
}
