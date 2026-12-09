using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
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
        double FramesPerSecond => 0;
        string BackendName => "unknown";
        bool FrameRateRequestAccepted => false;
    }

    internal interface IPreviewCameraCapture : ICameraCapture
    {
        bool ReadSource();
        Bitmap ConvertFrame(CameraViewSettings view, System.Drawing.Size displaySize, CameraBitmapPool pool);
    }

    internal sealed class OpenCvCameraCapture : IPreviewCameraCapture
    {
        internal const string CameraHelp = "Check Windows camera and desktop app permissions, make sure the camera is connected and not in use by another app, then refresh or reselect it to retry.";
        private readonly VideoCapture capture;
        private readonly Mat frameBuffer = new Mat();
        private readonly Mat resizedBuffer = new Mat();
        private readonly string backendName;
        private bool frameRateRequestAccepted;

        public OpenCvCameraCapture(int deviceIndex, System.Drawing.Size? requestedResolution,
            VideoCaptureAPIs backend, bool detectFallbackResolutions, double requestedFrameRate = 30)
        {
            capture = new VideoCapture();
            backendName = backend.ToString();
            try
            {
                if (!capture.Open(deviceIndex, backend))
                {
                    throw new InvalidOperationException($"The camera could not be opened. {CameraHelp}");
                }

                SupportedResolutions = detectFallbackResolutions
                    ? GetFallbackResolutions(capture) : Array.Empty<System.Drawing.Size>();
                if (SupportedResolutions.Count > 0 &&
                    (!requestedResolution.HasValue || !SupportedResolutions.Contains(requestedResolution.Value)))
                {
                    requestedResolution = SupportedResolutions.OrderBy(r => (long)r.Width * r.Height).First();
                }
                if (requestedResolution.HasValue &&
                    ((int)capture.Get(VideoCaptureProperties.FrameWidth) != requestedResolution.Value.Width ||
                     (int)capture.Get(VideoCaptureProperties.FrameHeight) != requestedResolution.Value.Height))
                {
                    capture.Set(VideoCaptureProperties.FrameWidth, requestedResolution.Value.Width);
                    capture.Set(VideoCaptureProperties.FrameHeight, requestedResolution.Value.Height);
                }

                frameRateRequestAccepted = capture.Set(VideoCaptureProperties.Fps, requestedFrameRate);
                if (!frameRateRequestAccepted)
                    Debug.WriteLine($"Camera driver did not accept the requested {requestedFrameRate:F0} FPS.");

                Resolution = new System.Drawing.Size(
                    (int)capture.Get(VideoCaptureProperties.FrameWidth),
                    (int)capture.Get(VideoCaptureProperties.FrameHeight));
            }
            catch
            {
                capture.Dispose();
                frameBuffer.Dispose();
                resizedBuffer.Dispose();
                throw;
            }
        }

        public System.Drawing.Size Resolution { get; }
        public double FramesPerSecond => capture.Get(VideoCaptureProperties.Fps);
        public string BackendName => backendName;
        public bool FrameRateRequestAccepted => frameRateRequestAccepted;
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
            if (!ReadSource())
            {
                frame = null;
                return false;
            }

            frame = BitmapConverter.ToBitmap(frameBuffer);
            return true;
        }

        public bool ReadSource() => capture.Read(frameBuffer) && !frameBuffer.Empty();

        public Bitmap ConvertFrame(CameraViewSettings view, System.Drawing.Size displaySize, CameraBitmapPool pool)
            => ConvertFrame(frameBuffer, resizedBuffer, view, displaySize, pool);

        internal static Bitmap ConvertFrame(Mat source, Mat resized, CameraViewSettings view,
            System.Drawing.Size displaySize, CameraBitmapPool pool)
        {
            Rectangle rectangle = view.SourceRectangle(new System.Drawing.Size(source.Width, source.Height));
            using var cropped = new Mat(source, new Rect(rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height));
            Mat output = cropped;
            if (displaySize.Width > 0 && displaySize.Height > 0)
            {
                double scale = Math.Min(1, Math.Min((double)displaySize.Width / cropped.Width,
                    (double)displaySize.Height / cropped.Height));
                // Small reductions cost more than they save; WinForms already scales when painting.
                if (scale <= 0.5)
                {
                    Cv2.Resize(cropped, resized, new OpenCvSharp.Size(
                        Math.Max(1, (int)Math.Round(cropped.Width * scale)),
                        Math.Max(1, (int)Math.Round(cropped.Height * scale))), 0, 0, InterpolationFlags.Linear);
                    output = resized;
                }
            }
            PixelFormat format = output.Channels() switch
            {
                1 => PixelFormat.Format8bppIndexed,
                3 => PixelFormat.Format24bppRgb,
                4 => PixelFormat.Format32bppArgb,
                _ => throw new InvalidOperationException("The camera returned an unsupported pixel format.")
            };
            Bitmap bitmap = pool.Rent(new System.Drawing.Size(output.Width, output.Height), format);
            if (bitmap == null) return null;
            try
            {
                BitmapConverter.ToBitmap(output, bitmap);
                return bitmap;
            }
            catch
            {
                pool.Return(bitmap);
                throw;
            }
        }

        public void Dispose()
        {
            try
            {
                frameBuffer.Dispose();
                resizedBuffer.Dispose();
            }
            finally
            {
                capture.Dispose();
            }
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
        private double framesPerSecond;
        private string backendName = "unknown";
        private bool frameRateRequestAccepted;
        private double measuredFramesPerSecond;
        private double lastReadMilliseconds;
        private long framesCaptured;
        private long framesReplaced;
        private long framesTaken;
        private long framesPresented;
        private long fpsSampleStart;
        private long fpsSampleFrames;
        private readonly TimeSpan sourceInterval;
        private readonly CameraBitmapPool bitmapPool = new CameraBitmapPool();
        private CameraViewSettings previewSettings;
        private CameraViewSettings latestView;
        private System.Drawing.Size displaySize;
        private int previewGeneration;
        private bool pooledFrames;
        private long framesConverted;
        private double lastConversionMilliseconds;
        private long latestFrameTimestamp;
        private long takenFrameTimestamp;
        private IReadOnlyList<System.Drawing.Size> supportedResolutions = Array.Empty<System.Drawing.Size>();
        private long lastFrameTimestamp = Stopwatch.GetTimestamp();
        private bool stopRequested;
        private bool disposed;

        public CameraSession(int deviceIndex, System.Drawing.Size? requestedResolution,
            VideoCaptureAPIs backend, bool detectFallbackResolutions, double requestedFrameRate = 30)
            : this(() => new OpenCvCameraCapture(deviceIndex, requestedResolution, backend,
                detectFallbackResolutions, NormalizeFrameRate(requestedFrameRate)), requestedFrameRate)
        {
        }

        internal CameraSession(Func<ICameraCapture> openCapture, double requestedFrameRate = 30)
        {
            ArgumentNullException.ThrowIfNull(openCapture);
            sourceInterval = TimeSpan.FromSeconds(1d / NormalizeFrameRate(requestedFrameRate));
            previewSettings = new CameraViewSettings { PreviewFrameRate = requestedFrameRate };
            worker = Task.Factory.StartNew(() => CaptureLoop(openCapture),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public Task Completion => worker;
        public long FramesConverted { get { lock (sync) return framesConverted; } }
        public long BitmapAllocations { get { lock (sync) return bitmapPool.Allocations; } }
        public double LastConversionMilliseconds { get { lock (sync) return lastConversionMilliseconds; } }
        public double LastPresentedFrameAgeMilliseconds { get; private set; }

        public void ConfigurePreview(CameraViewSettings settings, System.Drawing.Size targetSize)
        {
            ArgumentNullException.ThrowIfNull(settings);
            settings = settings.Validate();
            if (targetSize.Width < 0 || targetSize.Height < 0 || targetSize.Width > 16384 || targetSize.Height > 16384)
                throw new ArgumentOutOfRangeException(nameof(targetSize));
            lock (sync)
            {
                if (settings == previewSettings && targetSize == displaySize) return;
                previewSettings = settings;
                displaySize = targetSize;
                previewGeneration++;
                ReturnFrame(latestFrame);
                latestFrame = null;
            }
        }

        public void ReturnFrame(Bitmap frame)
        {
            if (frame == null) return;
            if (pooledFrames) bitmapPool.Return(frame);
            else frame.Dispose();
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

        public double FramesPerSecond
        {
            get { lock (sync) return framesPerSecond; }
        }

        public string BackendName
        {
            get { lock (sync) return backendName; }
        }

        public bool FrameRateRequestAccepted
        {
            get { lock (sync) return frameRateRequestAccepted; }
        }

        public double MeasuredFramesPerSecond
        {
            get { lock (sync) return measuredFramesPerSecond; }
        }

        public double LastReadMilliseconds
        {
            get { lock (sync) return lastReadMilliseconds; }
        }

        public long FramesCaptured
        {
            get { lock (sync) return framesCaptured; }
        }

        public long FramesReplaced
        {
            get { lock (sync) return framesReplaced; }
        }

        public long FramesTaken
        {
            get { lock (sync) return framesTaken; }
        }

        public long FramesPresented
        {
            get { lock (sync) return framesPresented; }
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

        // Return a presented bitmap with ReturnFrame; native frames belong to this session's bounded pool.
        public Bitmap TakeLatestFrame()
            => TakeLatestFrame(out _);

        public Bitmap TakeLatestFrame(out CameraViewSettings view)
        {
            lock (sync)
            {
                Bitmap frame = latestFrame;
                view = latestView;
                latestFrame = null;
                if (frame != null)
                {
                    framesTaken++;
                    takenFrameTimestamp = latestFrameTimestamp;
                }
                return frame;
            }
        }

        public void MarkFramePresented()
        {
            lock (sync)
            {
                framesPresented++;
                LastPresentedFrameAgeMilliseconds = takenFrameTimestamp == 0 ? 0 :
                    Stopwatch.GetElapsedTime(takenFrameTimestamp).TotalMilliseconds;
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
                        pooledFrames = capture is IPreviewCameraCapture;
                        resolution = capture.Resolution;
                        framesPerSecond = capture.FramesPerSecond;
                        backendName = capture.BackendName;
                        frameRateRequestAccepted = capture.FrameRateRequestAccepted;
                        fpsSampleStart = Stopwatch.GetTimestamp();
                        supportedResolutions = capture.SupportedResolutions.ToArray();
                        if (!stopRequested)
                        {
                            lastFrameTimestamp = Stopwatch.GetTimestamp();
                            state = CameraSessionState.Running;
                        }
                    }

                    int failures = 0;
                    long nextConversion = 0;
                    double scheduledRate = 0;
                    while (!cancellation.IsCancellationRequested)
                    {
                        long start = Stopwatch.GetTimestamp();
                        Bitmap frame = null;
                        var previewCapture = capture as IPreviewCameraCapture;
                        bool success = previewCapture != null ? previewCapture.ReadSource() : capture.TryRead(out frame);
                        long completedRead = Stopwatch.GetTimestamp();
                        double readMilliseconds = Stopwatch.GetElapsedTime(start, completedRead).TotalMilliseconds;
                        if (cancellation.IsCancellationRequested)
                        {
                            ReturnFrame(frame);
                            break;
                        }

                        if (!success || (previewCapture == null && frame == null))
                        {
                            ReturnFrame(frame);
                            if (++failures >= MaximumConsecutiveReadFailures)
                                throw new InvalidOperationException($"The camera stopped delivering frames. {OpenCvCameraCapture.CameraHelp}");

                            if (cancellation.Token.WaitHandle.WaitOne(33))
                                break;
                            continue;
                        }

                        failures = 0;
                        CameraViewSettings view;
                        System.Drawing.Size targetSize;
                        int generation;
                        bool convert;
                        lock (sync)
                        {
                            lastReadMilliseconds = readMilliseconds;
                            framesCaptured++;
                            fpsSampleFrames++;
                            TimeSpan sampleDuration = Stopwatch.GetElapsedTime(fpsSampleStart, completedRead);
                            if (sampleDuration >= TimeSpan.FromSeconds(1))
                            {
                                measuredFramesPerSecond = fpsSampleFrames / sampleDuration.TotalSeconds;
                                fpsSampleFrames = 0;
                                fpsSampleStart = completedRead;
                            }
                            lastFrameTimestamp = completedRead;
                            view = previewSettings;
                            targetSize = displaySize;
                            generation = previewGeneration;
                            convert = scheduledRate != view.PreviewFrameRate || completedRead >= nextConversion;
                        }
                        if (convert)
                        {
                            long conversionStart = Stopwatch.GetTimestamp();
                            if (previewCapture != null)
                                frame = previewCapture.ConvertFrame(view, targetSize, bitmapPool);
                            if (frame != null)
                            {
                                long intervalTicks = Math.Max(1, (long)(Stopwatch.Frequency / view.PreviewFrameRate));
                                nextConversion = scheduledRate != view.PreviewFrameRate
                                    ? completedRead + intervalTicks
                                    : nextConversion + ((completedRead - nextConversion) / intervalTicks + 1) * intervalTicks;
                                scheduledRate = view.PreviewFrameRate;
                                lock (sync)
                                {
                                    framesConverted++;
                                    lastConversionMilliseconds = Stopwatch.GetElapsedTime(conversionStart).TotalMilliseconds;
                                    if (stopRequested || generation != previewGeneration)
                                        ReturnFrame(frame);
                                    else
                                    {
                                        if (latestFrame != null) framesReplaced++;
                                        ReturnFrame(latestFrame);
                                        latestFrame = frame;
                                        latestView = view;
                                        latestFrameTimestamp = completedRead;
                                    }
                                }
                            }
                        }
                        else ReturnFrame(frame);

                        TimeSpan remaining = sourceInterval - Stopwatch.GetElapsedTime(start);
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
                    ReturnFrame(latestFrame);
                    latestFrame = null;
                    bitmapPool.Dispose();
                    if (state != CameraSessionState.Failed)
                        state = CameraSessionState.Stopped;
                }
            }
        }

        internal static double NormalizeFrameRate(double framesPerSecond)
        {
            if (!double.IsFinite(framesPerSecond) || framesPerSecond < 1 || framesPerSecond > 120)
                throw new ArgumentOutOfRangeException(nameof(framesPerSecond), "Frame rate must be between 1 and 120 FPS.");
            return framesPerSecond;
        }
    }
}
