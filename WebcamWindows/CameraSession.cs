using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;
using OpenCvSharp.Extensions;

namespace WebcamWindows
{
    internal enum CameraSessionState
    {
        Starting,
        Running,
        Stopping,
        Stopped,
        Failed
    }

    internal interface ICameraCapture : IDisposable
    {
        System.Drawing.Size Resolution { get; }
        IReadOnlyList<System.Drawing.Size> SupportedResolutions { get; }
        bool TryRead(out Bitmap frame);
    }

    internal sealed class OpenCvCameraCapture : ICameraCapture
    {
        internal const string CameraHelp = "Check Windows camera and desktop app permissions, make sure the camera is connected and not in use by another app, then refresh or reselect it to retry.";
        private readonly VideoCapture capture;

        public OpenCvCameraCapture(int deviceIndex, System.Drawing.Size? requestedResolution,
            VideoCaptureAPIs backend, bool detectFallbackResolutions)
        {
            capture = new VideoCapture();
            try
            {
                if (!capture.Open(deviceIndex, backend))
                {
                    throw new InvalidOperationException($"The camera could not be opened. {CameraHelp}");
                }

                capture.Set(VideoCaptureProperties.Fps, 30);
                SupportedResolutions = detectFallbackResolutions
                    ? GetFallbackResolutions(capture) : Array.Empty<System.Drawing.Size>();
                if (SupportedResolutions.Count > 0 &&
                    (!requestedResolution.HasValue || !SupportedResolutions.Contains(requestedResolution.Value)))
                {
                    requestedResolution = SupportedResolutions.OrderBy(r => (long)r.Width * r.Height).First();
                }
                if (requestedResolution.HasValue)
                {
                    capture.Set(VideoCaptureProperties.FrameWidth, requestedResolution.Value.Width);
                    capture.Set(VideoCaptureProperties.FrameHeight, requestedResolution.Value.Height);
                }

                Resolution = new System.Drawing.Size(
                    (int)capture.Get(VideoCaptureProperties.FrameWidth),
                    (int)capture.Get(VideoCaptureProperties.FrameHeight));
            }
            catch
            {
                capture.Dispose();
                throw;
            }
        }

        public System.Drawing.Size Resolution { get; }
        public IReadOnlyList<System.Drawing.Size> SupportedResolutions { get; }

        internal static List<System.Drawing.Size> GetFallbackResolutions(VideoCapture capture)
        {
            var resolutions = new HashSet<System.Drawing.Size>();
            if (capture == null || !capture.IsOpened())
                return resolutions.ToList();

            int originalWidth = (int)capture.Get(VideoCaptureProperties.FrameWidth);
            int originalHeight = (int)capture.Get(VideoCaptureProperties.FrameHeight);
            if (originalWidth > 0 && originalHeight > 0)
                resolutions.Add(new System.Drawing.Size(originalWidth, originalHeight));

            var candidates = new[]
            {
                new System.Drawing.Size(1920, 1080), new System.Drawing.Size(1280, 720),
                new System.Drawing.Size(800, 600), new System.Drawing.Size(640, 480),
                new System.Drawing.Size(320, 240)
            };
            foreach (System.Drawing.Size candidate in candidates)
            {
                try
                {
                    capture.Set(VideoCaptureProperties.FrameWidth, candidate.Width);
                    capture.Set(VideoCaptureProperties.FrameHeight, candidate.Height);
                    Thread.Sleep(50);
                    int width = (int)capture.Get(VideoCaptureProperties.FrameWidth);
                    int height = (int)capture.Get(VideoCaptureProperties.FrameHeight);
                    if (Math.Abs(width - candidate.Width) <= 10 && Math.Abs(height - candidate.Height) <= 10)
                        resolutions.Add(new System.Drawing.Size(width, height));
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Unable to probe resolution {candidate}: {ex.Message}");
                }
            }
            if (originalWidth > 0 && originalHeight > 0)
            {
                capture.Set(VideoCaptureProperties.FrameWidth, originalWidth);
                capture.Set(VideoCaptureProperties.FrameHeight, originalHeight);
            }
            return resolutions.OrderBy(r => (long)r.Width * r.Height).ToList();
        }

        public bool TryRead(out Bitmap frame)
        {
            using (var mat = new Mat())
            {
                if (!capture.Read(mat) || mat.Empty())
                {
                    frame = null;
                    return false;
                }

                frame = BitmapConverter.ToBitmap(mat);
                return true;
            }
        }

        public void Dispose()
        {
            capture.Dispose();
        }
    }

    internal sealed class CameraSession : IAsyncDisposable
    {
        private const int MaximumConsecutiveReadFailures = 3;
        private readonly object sync = new object();
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private readonly Task worker;
        private Bitmap latestFrame;
        private CameraSessionState state = CameraSessionState.Starting;
        private string error;
        private System.Drawing.Size resolution;
        private IReadOnlyList<System.Drawing.Size> supportedResolutions = Array.Empty<System.Drawing.Size>();
        private long lastFrameTimestamp = Stopwatch.GetTimestamp();
        private bool stopRequested;
        private bool disposed;

        public CameraSession(int deviceIndex, System.Drawing.Size? requestedResolution,
            VideoCaptureAPIs backend, bool detectFallbackResolutions)
            : this(() => new OpenCvCameraCapture(deviceIndex, requestedResolution, backend, detectFallbackResolutions))
        {
        }

        internal CameraSession(Func<ICameraCapture> openCapture)
        {
            ArgumentNullException.ThrowIfNull(openCapture);
            worker = Task.Factory.StartNew(() => CaptureLoop(openCapture),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public CameraSessionState State
        {
            get { lock (sync) return state; }
        }

        public string Error
        {
            get { lock (sync) return error; }
        }

        public System.Drawing.Size Resolution
        {
            get { lock (sync) return resolution; }
        }

        public IReadOnlyList<System.Drawing.Size> SupportedResolutions
        {
            get { lock (sync) return supportedResolutions; }
        }

        public TimeSpan TimeSinceLastFrame
        {
            get
            {
                lock (sync)
                    return lastFrameTimestamp == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(lastFrameTimestamp);
            }
        }

        // The caller owns the returned bitmap.
        public Bitmap TakeLatestFrame()
        {
            lock (sync)
            {
                Bitmap frame = latestFrame;
                latestFrame = null;
                return frame;
            }
        }

        public Task StopAsync()
        {
            lock (sync)
            {
                if (!stopRequested)
                {
                    stopRequested = true;
                    if (state == CameraSessionState.Starting || state == CameraSessionState.Running)
                    {
                        state = CameraSessionState.Stopping;
                    }
                    cancellation.Cancel();
                }
            }

            return worker;
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync().ConfigureAwait(false);
            lock (sync)
            {
                if (!disposed)
                {
                    disposed = true;
                    cancellation.Dispose();
                }
            }
        }

        private void CaptureLoop(Func<ICameraCapture> openCapture)
        {
            try
            {
                if (cancellation.IsCancellationRequested)
                    return;

                using (ICameraCapture capture = openCapture())
                {
                    if (capture == null)
                        throw new InvalidOperationException("The camera capture could not be created.");

                    lock (sync)
                    {
                        resolution = capture.Resolution;
                        supportedResolutions = capture.SupportedResolutions.ToArray();
                        if (!stopRequested)
                        {
                            lastFrameTimestamp = Stopwatch.GetTimestamp();
                            state = CameraSessionState.Running;
                        }
                    }

                    int failures = 0;
                    while (!cancellation.IsCancellationRequested)
                    {
                        long start = Stopwatch.GetTimestamp();
                        bool success = capture.TryRead(out Bitmap frame);
                        if (cancellation.IsCancellationRequested)
                        {
                            frame?.Dispose();
                            break;
                        }

                        if (!success || frame == null)
                        {
                            frame?.Dispose();
                            if (++failures >= MaximumConsecutiveReadFailures)
                                throw new InvalidOperationException($"The camera stopped delivering frames. {OpenCvCameraCapture.CameraHelp}");

                            if (cancellation.Token.WaitHandle.WaitOne(33))
                                break;
                            continue;
                        }

                        failures = 0;
                        lock (sync)
                        {
                            if (stopRequested)
                            {
                                frame.Dispose();
                            }
                            else
                            {
                                latestFrame?.Dispose();
                                latestFrame = frame;
                                lastFrameTimestamp = Stopwatch.GetTimestamp();
                            }
                        }

                        TimeSpan remaining = TimeSpan.FromMilliseconds(33) - Stopwatch.GetElapsedTime(start);
                        if (remaining > TimeSpan.Zero && cancellation.Token.WaitHandle.WaitOne(remaining))
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                lock (sync)
                {
                    error = ex.Message;
                    state = CameraSessionState.Failed;
                }
                System.Diagnostics.Debug.WriteLine($"Camera capture failed: {ex}");
            }
            finally
            {
                lock (sync)
                {
                    latestFrame?.Dispose();
                    latestFrame = null;
                    if (state != CameraSessionState.Failed)
                        state = CameraSessionState.Stopped;
                }
            }
        }
    }
}
