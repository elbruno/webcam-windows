using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using WebcamWindows;
using Xunit;
using Timer = System.Windows.Forms.Timer;

namespace WebcamWindows.Tests
{
    public class DualViewerIntegrationTests
    {
        [Fact]
        public async Task ViewerDisplaysIndependentFeedsAndSupportsPictureInPicture()
            => await RunOnUiThread(ExerciseViewer);

        private static async Task RunOnUiThread(Func<Task> exercise)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                using var context = new ApplicationContext();
                using var timer = new Timer { Interval = 1 };
                timer.Tick += async (sender, args) =>
                {
                    timer.Stop();
                    try
                    {
                        await exercise();
                        completion.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        completion.TrySetException(ex);
                    }
                    finally
                    {
                        context.ExitThread();
                    }
                };
                timer.Start();
                Application.Run(context);
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(45));
        }

        [Fact]
        public async Task FocusControlsPersistPerDeviceAndVisibilityDoesNotChangeUserIntent()
        {
            await RunOnUiThread(async () =>
            {
                string path = Path.Combine(Path.GetTempPath(), $"webcam-focus-test-{Guid.NewGuid():N}.json");
                using var form = new MainForm(path);
                var captures = new ConcurrentBag<FakeCapture>();
                Field<NotifyIcon>(form, "trayIcon").Visible = false;
                SetField(form, "isLoadingSettings", true);
                SetField(form, "cameraDevices", new List<CameraDevice>
                {
                    new CameraDevice("First", "first", 0, false),
                    new CameraDevice("Second", "second", 1, false)
                });
                SetField(form, "availableWebcams", new List<string> { "First", "Second" });
                SetField(form, "cameraSessionFactory", new Func<CameraDevice, Size?, bool, CameraSession>((device, size, fallback) =>
                {
                    var capture = new FakeCapture(size ?? new Size(640, 480));
                    captures.Add(capture);
                    return new CameraSession(() => capture);
                }));
                try
                {
                    Invoke(form, "StartWebcam", 0);
                    object slot = Field<object>(form, "primarySlot");
                    await WaitUntil(() => Field<CameraSession>(slot, "Session")?.State == CameraSessionState.Running);
                    CameraSession original = Field<CameraSession>(slot, "Session");
                    Invoke(form, "SetViewSettings", slot,
                        new CameraViewSettings { X = 0.3, Y = 0.2, Width = 0.3, Height = 0.6, PreviewFrameRate = 15 }, true);
                    Assert.Same(original, Field<CameraSession>(slot, "Session"));
                    Panel panel = Field<Panel>(form, "videoPanel");
                    Rectangle imageBounds = (Rectangle)Invoke(form, "DisplayedImageBounds", slot, panel);
                    var start = new Point(imageBounds.X + imageBounds.Width / 4, imageBounds.Y + imageBounds.Height / 4);
                    var end = new Point(imageBounds.X + imageBounds.Width * 3 / 4, imageBounds.Y + imageBounds.Height * 3 / 4);
                    Invoke(form, "BeginFocusSelection", slot);
                    Assert.True((bool)Invoke(form, "FocusMouseDown", slot, panel,
                        new MouseEventArgs(MouseButtons.Left, 1, start.X, start.Y, 0)));
                    Invoke(form, "FocusMouseUp", slot, panel,
                        new MouseEventArgs(MouseButtons.Left, 1, end.X, end.Y, 0));
                    var selected = (CameraViewSettings)Invoke(form, "ViewSettings", slot);
                    Assert.InRange(selected.Width, 0.149, 0.151);
                    Assert.InRange(selected.Height, 0.299, 0.301);
                    Assert.Equal(15, selected.PreviewFrameRate);
                    Invoke(form, "BeginFocusSelection", slot);
                    Invoke(form, "CancelFocusGesture");
                    Assert.Equal(selected, Invoke(form, "ViewSettings", slot));
                    Invoke(form, "FitWindowToView");
                    double aspect = (double)selected.SourceRectangle(original.Resolution).Width /
                        selected.SourceRectangle(original.Resolution).Height;
                    Assert.InRange(Math.Abs((double)form.ClientSize.Width / form.ClientSize.Height - aspect), 0, 0.005);
                    Assert.Same(original, Field<CameraSession>(slot, "Session"));
                    SetField(slot, "DisplayedView", selected with { PreviewFrameRate = 30 });
                    Rectangle zoomBounds = (Rectangle)Invoke(form, "DisplayedImageBounds", slot, panel);
                    var wheel = new MouseEventArgs(MouseButtons.None, 0,
                        zoomBounds.X + zoomBounds.Width / 2, zoomBounds.Y + zoomBounds.Height / 2, 120);
                    Invoke(form, "FocusMouseWheel", slot, panel, wheel);
                    Invoke(form, "FocusMouseWheel", slot, panel, wheel);
                    var zoomed = (CameraViewSettings)Invoke(form, "ViewSettings", slot);
                    Assert.Equal(15, zoomed.PreviewFrameRate);
                    Assert.True(zoomed.Width < selected.Width / 1.15);
                    Invoke(form, "SetViewSettings", slot, selected, true);
                    Assert.True((bool)Invoke(form, "FocusMouseDown", slot, panel,
                        new MouseEventArgs(MouseButtons.Left, 1, wheel.X, wheel.Y, 0)));
                    Invoke(form, "SetViewSettings", slot, selected with { PreviewFrameRate = 10 }, false);
                    Invoke(form, "FocusMouseMove", slot, panel,
                        new MouseEventArgs(MouseButtons.Left, 0, wheel.X + 10, wheel.Y, 0));
                    Assert.Equal(10, ((CameraViewSettings)Invoke(form, "ViewSettings", slot)).PreviewFrameRate);
                    Invoke(form, "CancelFocusGesture");
                    Assert.Equal(selected with { PreviewFrameRate = 10 }, Invoke(form, "ViewSettings", slot));
                    Invoke(form, "BeginFocusSelection", slot);
                    Invoke(form, "FocusMouseDown", slot, panel,
                        new MouseEventArgs(MouseButtons.Left, 1, wheel.X, wheel.Y, 0));
                    Invoke(form, "FocusMouseUp", slot, panel,
                        new MouseEventArgs(MouseButtons.Left, 1, wheel.X + 10, wheel.Y + 10, 0));
                    Assert.Equal(10, ((CameraViewSettings)Invoke(form, "ViewSettings", slot)).PreviewFrameRate);
                    Invoke(form, "SetViewSettings", slot, selected, true);
                    SetField(slot, "DisplayedView", null);
                    var menu = Field<ContextMenuStrip>(form, "trayContextMenu");
                    var previewMenu = menu.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == "Preview Frame Rate");
                    Assert.True(previewMenu.DropDownItems.OfType<ToolStripMenuItem>().Single(i => i.Text == "10 FPS").Enabled);
                    SetField(form, "isLoadingSettings", false);
                    Invoke(form, "SaveSettings");
                    using (var restored = new MainForm(path))
                    {
                        Field<NotifyIcon>(restored, "trayIcon").Visible = false;
                        Invoke(restored, "LoadSettings");
                        var views = Field<Dictionary<string, CameraViewSettings>>(restored, "cameraViews");
                        Assert.Equal(15, views["first"].PreviewFrameRate);
                        Assert.Equal(selected.Width, views["first"].Width);
                        Assert.False(views.ContainsKey("second"));
                    }

                    FakeCapture old = captures.Single();
                    await WaitUntil(() => old.IsWaiting);
                    SetField(form, "viewerLoaded", true);
                    Invoke(form, "UpdateVisibilitySuspension");
                    Assert.True(Field<bool>(form, "visibilitySuspended"));
                    Assert.True(Field<bool>(form, "isWebcamEnabled"));
                    Assert.Null(Field<CameraSession>(slot, "Session"));
                    Assert.False(Field<Task>(slot, "Stopping").IsCompleted);
                    Invoke(form, "DisableWebcam");
                    Assert.False(Field<bool>(form, "isWebcamEnabled"));
                    old.Finish();
                    await Field<Task>(slot, "Stopping").WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Contains("\"IsWebcamEnabled\": false", File.ReadAllText(path));

                    SetField(form, "viewerLoaded", false);
                    SetField(form, "visibilitySuspended", false);
                    Invoke(form, "EnableWebcam");
                    await WaitUntil(() => captures.Count == 2);
                    Assert.True(Field<bool>(form, "isWebcamEnabled"));
                    Assert.Equal(15, ((CameraViewSettings)Invoke(form, "ViewSettings", slot)).PreviewFrameRate);
                }
                finally
                {
                    foreach (FakeCapture capture in captures) capture.Finish();
                    if (File.Exists(path)) File.Delete(path);
                }
            });
        }

        private static async Task ExerciseViewer()
        {
            var captures = new ConcurrentDictionary<int, FakeCapture>();
            using var finishSecondaryOpening = new ManualResetEventSlim();
            string settingsPath = Path.Combine(Path.GetTempPath(), $"webcam-viewer-test-{Guid.NewGuid():N}.json");
            using var form = new MainForm(settingsPath);
            var trayIcon = Field<NotifyIcon>(form, "trayIcon");
            trayIcon.Visible = false;
            SetField(form, "isLoadingSettings", true);
            SetField(form, "cameraDevices", new List<CameraDevice>
            {
                new CameraDevice("First", "first", 0, false),
                new CameraDevice("Second", "second", 1, false),
                new CameraDevice("Third", "third", 2, false)
            });
            SetField(form, "availableWebcams", new List<string> { "First", "Second", "Third" });
            SetField(form, "currentWebcamName", "First");
            SetField(form, "currentDeviceIndex", 0);
            SetField(form, "cameraSessionFactory", new Func<CameraDevice, Size?, bool, CameraSession>((device, resolution, useFallback) =>
            {
                var capture = new FakeCapture(resolution ?? new Size(320, 240));
                captures[device.CaptureIndex] = capture;
                return new CameraSession(() =>
                {
                    if (device.CaptureIndex == 1)
                        finishSecondaryOpening.Wait();
                    return capture;
                });
            }));

            try
            {
                SetField(form, "isWebcamEnabled", true);
                object secondarySlotForSingle = Field<object>(form, "secondarySlot");
                SetField(secondarySlotForSingle, "DeviceId", "first");
                SetField(secondarySlotForSingle, "DeviceName", "First");
                Assert.True((bool)Invoke(form, "StartWebcam", 0));
                await WaitUntil(() => captures.ContainsKey(0));
                captures[0].Add(Color.Yellow);
                object primarySlotForSingle = Field<object>(form, "primarySlot");
                await WaitUntil(() =>
                {
                    CameraSession activeSession = Field<CameraSession>(primarySlotForSingle, "Session");
                    return activeSession != null && activeSession.FramesPresented > 0;
                });
                Assert.NotNull(Field<Panel>(form, "videoPanel").BackgroundImage);
                CameraSession singleSession = Field<CameraSession>(primarySlotForSingle, "Session");
                Assert.True(singleSession.FramesCaptured > 0);
                Assert.True(singleSession.FramesPresented > 0);
                FakeCapture stoppingCapture = captures[0];
                await WaitUntil(() => stoppingCapture.IsWaiting);
                Invoke(form, "DisableWebcam");
                Assert.False(Field<Task>(primarySlotForSingle, "Stopping").IsCompleted);
                Invoke(form, "EnableWebcam");
                Assert.Same(stoppingCapture, captures[0]);
                stoppingCapture.Finish();
                await WaitUntil(() => !ReferenceEquals(stoppingCapture, captures[0]));
                captures[0].Add(Color.Blue);
                await WaitUntil(() => Field<Panel>(form, "videoPanel").BackgroundImage is Bitmap image &&
                    image.GetPixel(0, 0).ToArgb() == Color.Blue.ToArgb());
                FakeCapture switchingCapture = captures[0];
                await WaitUntil(() => switchingCapture.IsWaiting);
                Invoke(form, "WebcamMenuItem_Click", 2);
                await WaitUntil(() => Field<int>(form, "currentDeviceIndex") == 2 &&
                    Field<bool>(form, "isWebcamEnabled"));
                Assert.False(captures.ContainsKey(2));
                switchingCapture.Finish();
                await WaitUntil(() => captures.ContainsKey(2));
                captures[2].Add(Color.Green);
                await WaitUntil(() => Field<Panel>(form, "videoPanel").BackgroundImage is Bitmap image &&
                    image.GetPixel(0, 0).ToArgb() == Color.Green.ToArgb());
                Invoke(form, "StopWebcam");
                captures[2].Finish();
                await Field<Task>(primarySlotForSingle, "Stopping").WaitAsync(TimeSpan.FromSeconds(5));
                captures.TryRemove(2, out _);
                Assert.True((bool)Invoke(form, "StartWebcam", 0));
                await WaitUntil(() => !ReferenceEquals(switchingCapture, captures[0]));
                Invoke(form, "StopWebcam");
                captures[0].Finish();
                await Field<Task>(primarySlotForSingle, "Stopping").WaitAsync(TimeSpan.FromSeconds(5));
                SetField(secondarySlotForSingle, "DeviceId", null);
                SetField(secondarySlotForSingle, "DeviceName", null);

                Invoke(form, "HandleSingleCameraReadResult", false);
                Invoke(form, "HandleSingleCameraReadResult", false);
                Invoke(form, "HandleSingleCameraReadResult", true);
                Assert.Equal(0, Field<int>(form, "consecutiveReadFailures"));
                Invoke(form, "HandleSingleCameraReadResult", false);
                Invoke(form, "HandleSingleCameraReadResult", false);
                Assert.Empty(Field<HashSet<int>>(form, "failedWebcamIndices"));
                Invoke(form, "HandleSingleCameraReadResult", false);
                Assert.Contains(0, Field<HashSet<int>>(form, "failedWebcamIndices"));
                Assert.NotNull(Field<Panel>(form, "videoPanel").BackgroundImage);
                var failedCameraMenu = Field<ContextMenuStrip>(form, "trayContextMenu").Items.Cast<ToolStripItem>()
                    .OfType<ToolStripMenuItem>().Single(item => item.Text == "Select Webcam");
                Assert.True(failedCameraMenu.DropDownItems.Cast<ToolStripItem>()
                    .Single(item => item.Text.Contains("[ERROR]")).Enabled);
                Field<HashSet<int>>(form, "failedWebcamIndices").Clear();

                await InvokeTask(form, "SetLayoutAsync", CameraLayoutMode.SideBySide);
                Assert.Equal(2, captures.Count);
                captures[0].Add(Color.Red);
                object primary = Field<object>(form, "primarySlot");
                object secondary = Field<object>(form, "secondarySlot");
                Panel firstView = Field<Panel>(primary, "View");
                Panel secondView = Field<Panel>(secondary, "View");
                Label secondaryStatus = Field<Label>(secondary, "Status");
                using var startupFeedTimer = new Timer { Interval = 200 };
                startupFeedTimer.Tick += (s, e) => captures[0].Add(Color.Red);
                startupFeedTimer.Start();
                await WaitUntil(() => firstView.BackgroundImage != null);
                await WaitUntil(() => secondaryStatus.Text.Contains("taking too long to start"), 7);
                Assert.NotNull(firstView.BackgroundImage);
                finishSecondaryOpening.Set();
                captures[1].Add(Color.Blue);
                await WaitUntil(() => firstView.BackgroundImage != null && secondView.BackgroundImage != null);
                startupFeedTimer.Stop();
                Assert.Equal(Color.Red.ToArgb(), ((Bitmap)firstView.BackgroundImage).GetPixel(0, 0).ToArgb());
                Assert.Equal(Color.Blue.ToArgb(), ((Bitmap)secondView.BackgroundImage).GetPixel(0, 0).ToArgb());
                Assert.InRange(Math.Abs(firstView.Width - secondView.Width), 0, 1);

                var menu = Field<ContextMenuStrip>(form, "trayContextMenu");
                var modeMenu = menu.Items.Cast<ToolStripItem>()
                    .OfType<ToolStripMenuItem>().Single(item => item.Text == "Camera Mode");
                Assert.True(modeMenu.DropDownItems.Cast<ToolStripMenuItem>()
                    .Single(item => item.Text == "Two cameras").Checked);
                Assert.Contains(menu.Items.Cast<ToolStripItem>(), item => item.Text == "Camera Layout");
                Assert.DoesNotContain(menu.Items.Cast<ToolStripItem>(), item => item.Text == "Select Webcam" || item.Text == "Resolution");
                Assert.Contains(menu.Items.Cast<ToolStripItem>(), item => item.Text == "Primary Camera");
                Assert.Contains(menu.Items.Cast<ToolStripItem>(), item => item.Text == "Secondary Resolution");

                await InvokeTask(form, "SetLayoutAsync", CameraLayoutMode.Vertical);
                Assert.InRange(Math.Abs(firstView.Height - secondView.Height), 0, 1);
                Assert.Equal(firstView.Bottom, secondView.Top);

                await InvokeTask(form, "SetLayoutAsync", CameraLayoutMode.PictureInPicture);
                var secondaryFocus = new CameraViewSettings { X = 0.25, Y = 0.25, Width = 0.5, Height = 0.5 };
                Invoke(form, "SetViewSettings", secondary, secondaryFocus, true);
                Rectangle beforePan = secondView.Bounds;
                int panX = secondView.Width / 2;
                int panY = secondView.Height / 2;
                Invoke(form, "ViewMouseDown", secondary, secondView,
                    new MouseEventArgs(MouseButtons.Left, 1, panX, panY, 0));
                Invoke(form, "ViewMouseMove", secondary, secondView,
                    new MouseEventArgs(MouseButtons.Left, 0, panX + 20, panY, 0));
                Invoke(form, "FocusMouseUp", secondary, secondView,
                    new MouseEventArgs(MouseButtons.Left, 1, panX + 20, panY, 0));
                Assert.Equal(beforePan, secondView.Bounds);
                Assert.True(((CameraViewSettings)Invoke(form, "ViewSettings", secondary)).X < secondaryFocus.X);
                Assert.Equal(0.5, ((CameraViewSettings)Invoke(form, "ViewSettings", secondary)).Width);
                var primaryFocus = (CameraViewSettings)Invoke(form, "ViewSettings", primary);
                Point wheelPoint = firstView.PointToClient(secondView.PointToScreen(new Point(panX, panY)));
                var insetWheel = new HandledMouseEventArgs(MouseButtons.None, 0, wheelPoint.X, wheelPoint.Y, 120);
                Invoke(form, "RouteFocusWheel", firstView, insetWheel);
                Assert.True(insetWheel.Handled);
                Assert.Equal(primaryFocus, Invoke(form, "ViewSettings", primary));
                Assert.True(((CameraViewSettings)Invoke(form, "ViewSettings", secondary)).Width < 0.5);
                Rectangle original = secondView.Bounds;
                Invoke(form, "ViewMouseDown", secondary, secondView,
                    new MouseEventArgs(MouseButtons.Left, 1, 15, 15, 0));
                Invoke(form, "ViewMouseMove", secondary, secondView,
                    new MouseEventArgs(MouseButtons.Left, 0, -185, -85, 0));
                Invoke(form, "ViewMouseUp", secondView,
                    new MouseEventArgs(MouseButtons.Left, 1, -185, -85, 0));
                Assert.True(secondView.Left < original.Left);
                Assert.True(secondView.Top < original.Top);

                int previousWidth = secondView.Width;
                Invoke(form, "ViewMouseDown", secondary, secondView,
                    new MouseEventArgs(MouseButtons.Left, 1, secondView.Width - 2, secondView.Height - 2, 0));
                Invoke(form, "ViewMouseMove", secondary, secondView,
                    new MouseEventArgs(MouseButtons.Left, 0, secondView.Width + 48, secondView.Height - 2, 0));
                Invoke(form, "ViewMouseUp", secondView,
                    new MouseEventArgs(MouseButtons.Left, 1, secondView.Width - 2, secondView.Height - 2, 0));
                Assert.True(secondView.Width > previousWidth);
                Assert.True(secondView.Right <= firstView.Right && secondView.Bottom <= firstView.Bottom);

                captures[1].Finish();
                await WaitUntil(() => secondaryStatus.Text.Contains("Camera error"));
                captures[0].Add(Color.Green);
                await WaitUntil(() => firstView.BackgroundImage is Bitmap image &&
                    image.GetPixel(0, 0).ToArgb() == Color.Green.ToArgb());

                FakeCapture originalPrimary = captures[0];
                var secondaryMenu = menu.Items.Cast<ToolStripItem>()
                    .OfType<ToolStripMenuItem>().Single(item => item.Text == "Secondary Camera");
                secondaryMenu.DropDownItems.Cast<ToolStripItem>().Single(item => item.Text == "Third").PerformClick();
                await WaitUntil(() => captures.ContainsKey(2));
                Assert.Same(originalPrimary, captures[0]);
                FakeCapture thirdCapture = captures[2];
                Assert.Equal(new Size(320, 240), thirdCapture.Resolution);
                await WaitUntil(() => menu.Items.Cast<ToolStripItem>().OfType<ToolStripMenuItem>()
                    .Single(item => item.Text == "Secondary Resolution").DropDownItems.Count == 2);
                var resolutionMenu = menu.Items.Cast<ToolStripItem>()
                    .OfType<ToolStripMenuItem>().Single(item => item.Text == "Secondary Resolution");
                thirdCapture.Finish();
                resolutionMenu.DropDownItems.Cast<ToolStripItem>().Single(item => item.Text == "640x480").PerformClick();
                await WaitUntil(() => !ReferenceEquals(thirdCapture, captures[2]));
                Assert.Equal(new Size(640, 480), captures[2].Resolution);
                Assert.Same(originalPrimary, captures[0]);

                SetField(form, "isLoadingSettings", false);
                Invoke(form, "SaveSettings");
                using (var restored = new MainForm(settingsPath))
                {
                    Field<NotifyIcon>(restored, "trayIcon").Visible = false;
                    Invoke(restored, "LoadSettings");
                    Assert.Equal(CameraLayoutMode.PictureInPicture, Field<CameraLayoutMode>(restored, "layoutMode"));
                    Assert.Equal("first", Field<string>(restored, "savedPrimaryDeviceId"));
                    object restoredSecondary = Field<object>(restored, "secondarySlot");
                    Assert.Equal("third", Field<string>(restoredSecondary, "DeviceId"));
                    Assert.Equal(new Size(640, 480), Field<Size>(restoredSecondary, "PreferredResolution"));
                    Assert.Equal(Field<double>(form, "insetX"), Field<double>(restored, "insetX"), 8);
                    Assert.Equal(Field<double>(form, "insetWidth"), Field<double>(restored, "insetWidth"), 8);
                }

                FakeCapture activeThird = captures[2];
                activeThird.Finish();
                SetField(secondary, "DeviceId", "missing");
                SetField(secondary, "DeviceName", "Third");
                await InvokeTask(form, "RestartSlotAsync", secondary);
                Assert.Contains("not found", secondaryStatus.Text);
                Assert.Same(originalPrimary, captures[0]);
                Assert.Same(activeThird, captures[2]);
                secondaryMenu = menu.Items.Cast<ToolStripItem>()
                    .OfType<ToolStripMenuItem>().Single(item => item.Text == "Secondary Camera");
                secondaryMenu.DropDownItems.Cast<ToolStripItem>().Single(item => item.Text == "Third").PerformClick();
                await WaitUntil(() => !ReferenceEquals(activeThird, captures[2]));

                FakeCapture firstBeforeDisable = captures[0];
                FakeCapture thirdBeforeDisable = captures[2];
                firstBeforeDisable.Finish();
                thirdBeforeDisable.Finish();
                Invoke(form, "DisableWebcam");
                await Task.WhenAll(Field<Task>(primary, "Stopping"), Field<Task>(secondary, "Stopping"))
                    .WaitAsync(TimeSpan.FromSeconds(5));
                Invoke(form, "EnableWebcam");
                await WaitUntil(() => !ReferenceEquals(firstBeforeDisable, captures[0]) &&
                    !ReferenceEquals(thirdBeforeDisable, captures[2]));
                captures[0].Add(Color.Red);
                using var feedTimer = new Timer { Interval = 200 };
                feedTimer.Tick += (s, e) => captures[0].Add(Color.Red);
                feedTimer.Start();
                await WaitUntil(() => firstView.BackgroundImage != null);
                await WaitUntil(() => secondaryStatus.Text.Contains("not delivering frames"), 7);
                Assert.NotNull(firstView.BackgroundImage);
                captures[2].Add(Color.Blue);
                await WaitUntil(() => firstView.BackgroundImage != null && secondView.BackgroundImage != null);
                Assert.False(Field<bool>(secondary, "IsStalled"));
                await WaitUntil(() => Field<bool>(secondary, "IsStalled"), 7);
                Assert.NotNull(firstView.BackgroundImage);
                feedTimer.Stop();

                await WaitUntil(() => captures[0].IsWaiting);
                Task firstTransition = InvokeTask(form, "SetLayoutAsync", CameraLayoutMode.Single);
                Invoke(form, "DisableWebcam");
                await InvokeTask(form, "SetLayoutAsync", CameraLayoutMode.PictureInPicture);
                Task latestTransition = InvokeTask(form, "SetLayoutAsync", CameraLayoutMode.Single);
                captures[0].Finish();
                captures[2].Finish();
                await Task.WhenAll(firstTransition, latestTransition).WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(CameraLayoutMode.Single, Field<CameraLayoutMode>(form, "layoutMode"));
                Assert.False(Field<bool>(form, "isWebcamEnabled"));
                Assert.Null(Field<CameraSession>(primary, "Session"));
                Assert.Null(Field<CameraSession>(secondary, "Session"));
                Assert.Equal(CameraLayoutMode.PictureInPicture, Field<CameraLayoutMode>(form, "lastDualLayout"));
                Assert.DoesNotContain(menu.Items.Cast<ToolStripItem>(), item => item.Text == "Camera Layout" || item.Text == "Primary Camera");
                Assert.Contains(menu.Items.Cast<ToolStripItem>(), item => item.Text == "Select Webcam");
                Invoke(form, "SaveSettings");
                using (var restored = new MainForm(settingsPath))
                {
                    Field<NotifyIcon>(restored, "trayIcon").Visible = false;
                    Invoke(restored, "LoadSettings");
                    Assert.Equal(CameraLayoutMode.Single, Field<CameraLayoutMode>(restored, "layoutMode"));
                    Assert.Equal(CameraLayoutMode.PictureInPicture, Field<CameraLayoutMode>(restored, "lastDualLayout"));
                }
                modeMenu = menu.Items.Cast<ToolStripItem>()
                    .OfType<ToolStripMenuItem>().Single(item => item.Text == "Camera Mode");
                modeMenu.DropDownItems.Cast<ToolStripItem>().Single(item => item.Text == "Two cameras").PerformClick();
                await WaitUntil(() => Field<CameraLayoutMode>(form, "layoutMode") == CameraLayoutMode.PictureInPicture);
            }
            finally
            {
                finishSecondaryOpening.Set();
                foreach (FakeCapture capture in captures.Values)
                    capture.Finish();
                if (File.Exists(settingsPath))
                    File.Delete(settingsPath);
            }
        }

        private static async Task WaitUntil(Func<bool> condition, int timeoutSeconds = 5)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (!condition() && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            Assert.True(condition(), "The viewer did not reach the expected state.");
        }

        private static T Field<T>(object instance, string name)
        {
            return (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic |
                BindingFlags.Public).GetValue(instance);
        }

        private static void SetField(object instance, string name, object value)
        {
            instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic |
                BindingFlags.Public).SetValue(instance, value);
        }

        private static object Invoke(object instance, string name, params object[] arguments)
        {
            return instance.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(instance, arguments);
        }

        private static Task InvokeTask(object instance, string name, params object[] arguments)
        {
            return (Task)Invoke(instance, name, arguments);
        }

        private sealed class FakeCapture : ICameraCapture
        {
            private readonly BlockingCollection<Color> frames = new BlockingCollection<Color>();
            private int finished;
            private int waiting;
            public FakeCapture(Size resolution) => Resolution = resolution;
            public Size Resolution { get; }
            public IReadOnlyList<Size> SupportedResolutions { get; } =
                new[] { new Size(320, 240), new Size(640, 480) };
            public bool IsWaiting => Volatile.Read(ref waiting) != 0 && frames.Count == 0;
            public void Add(Color color) => frames.Add(color);
            public void Finish()
            {
                if (Interlocked.Exchange(ref finished, 1) == 0)
                    frames.CompleteAdding();
            }

            public bool TryRead(out Bitmap frame)
            {
                Interlocked.Exchange(ref waiting, 1);
                Color color;
                bool received;
                try
                {
                    received = frames.TryTake(out color, Timeout.Infinite);
                }
                finally
                {
                    Interlocked.Exchange(ref waiting, 0);
                }
                if (!received)
                {
                    frame = null;
                    return false;
                }
                frame = new Bitmap(1, 1);
                frame.SetPixel(0, 0, color);
                return true;
            }

            public void Dispose() => frames.Dispose();
        }
    }
}
