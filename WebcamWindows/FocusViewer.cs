using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace WebcamWindows
{
    public partial class MainForm
    {
        private Dictionary<string, CameraViewSettings> cameraViews =
            new Dictionary<string, CameraViewSettings>(StringComparer.OrdinalIgnoreCase);
        private CameraSlot focusSlot;
        private bool selectingFocus;
        private bool draggingFocus;
        private Point focusStart;
        private Point focusEnd;
        private CameraViewSettings gestureView;
        private Rectangle gestureImageBounds;
        private bool visibilitySuspended;
        private bool viewerLoaded;

        private CameraViewSettings ViewSettings(CameraSlot slot)
        {
            return slot.DeviceId != null && cameraViews.TryGetValue(slot.DeviceId, out var view)
                ? view : new CameraViewSettings { PreviewFrameRate = captureFrameRate };
        }

        private Control FeedControl(CameraSlot slot) =>
            slot == primarySlot && layoutMode == CameraLayoutMode.Single ? videoPanel : slot.View;

        private Size SourceSize(CameraSlot slot) => slot.Session?.Resolution is Size size &&
            size.Width > 0 && size.Height > 0 ? size : slot.PreferredResolution;

        private double FocusAspect(CameraSlot slot)
        {
            Size size = SourceSize(slot);
            Size focused = ViewSettings(slot).SourceRectangle(size).Size;
            return focused.Width > 0 && focused.Height > 0 ? (double)focused.Width / focused.Height : 4d / 3;
        }

        private void UpdatePreview(CameraSlot slot)
        {
            Control control = FeedControl(slot);
            Size size = control == null ? Size.Empty : control.ClientSize;
            slot.Session?.ConfigurePreview(ViewSettings(slot), size);
        }

        private void UpdatePreviewLayout()
        {
            UpdatePreview(primarySlot);
            if (layoutMode != CameraLayoutMode.Single) UpdatePreview(secondarySlot);
        }

        private void SetViewSettings(CameraSlot slot, CameraViewSettings settings, bool save = true)
        {
            if (string.IsNullOrEmpty(slot.DeviceId)) return;
            cameraViews[slot.DeviceId] = settings.Validate();
            UpdatePreview(slot);
            ArrangeDualViews();
            UpdatePreviewTimer();
            if (save)
            {
                SaveSettings();
                UpdateTrayMenu();
            }
        }

        private void UpdatePreviewTimer()
        {
            double rate = ViewSettings(primarySlot).PreviewFrameRate;
            if (layoutMode != CameraLayoutMode.Single)
                rate = Math.Max(rate, ViewSettings(secondarySlot).PreviewFrameRate);
            frameTimer.Interval = Math.Max(1, (int)Math.Floor(1000d / rate));
        }

        private string DescribePreviewDiagnostics(CameraSlot slot)
        {
            CameraSession session = slot.Session;
            if (session == null) return "";
            Rectangle crop = ViewSettings(slot).SourceRectangle(session.Resolution);
            return $"  Preview target: {ViewSettings(slot).PreviewFrameRate:0.##} FPS\r\n" +
                $"  Focus source rectangle: {crop.X},{crop.Y} {crop.Width}x{crop.Height}\r\n" +
                $"  Display bitmap: {slot.DisplayedBitmap?.Width ?? 0}x{slot.DisplayedBitmap?.Height ?? 0}\r\n" +
                $"  Frames converted: {session.FramesConverted}; display bitmap allocations: {session.BitmapAllocations}\r\n" +
                $"  Last conversion: {session.LastConversionMilliseconds:F2} ms\r\n" +
                $"  Last presented frame app-side age: {session.LastPresentedFrameAgeMilliseconds:F1} ms (not sensor latency)\r\n";
        }

        private ToolStripMenuItem CreateFocusMenu(string title, CameraSlot slot)
        {
            var menu = new ToolStripMenuItem(title);
            var select = new ToolStripMenuItem("Select focus area...");
            select.Click += (s, e) => BeginFocusSelection(slot);
            var reset = new ToolStripMenuItem("Reset view");
            reset.Click += (s, e) =>
            {
                CancelFocusGesture();
                SetViewSettings(slot, ViewSettings(slot) with { X = 0, Y = 0, Width = 1, Height = 1 });
            };
            var bot = new ToolStripMenuItem("Bot preset (15 FPS + select area)");
            bot.Click += (s, e) =>
            {
                SetViewSettings(slot, ViewSettings(slot) with { PreviewFrameRate = 15 });
                BeginFocusSelection(slot);
            };
            menu.DropDownItems.Add(select);
            menu.DropDownItems.Add(reset);
            menu.DropDownItems.Add(bot);
            menu.Enabled = slot.Session?.State == CameraSessionState.Running && !visibilitySuspended;
            return menu;
        }

        private ToolStripMenuItem CreatePreviewRateMenu(string title, CameraSlot slot)
        {
            var menu = new ToolStripMenuItem(title) { Enabled = slot.DeviceId != null };
            double selected = ViewSettings(slot).PreviewFrameRate;
            foreach (double rate in new[] { 10d, 15d, 30d, 60d, selected }.Distinct().OrderBy(r => r))
            {
                var item = new ToolStripMenuItem($"{rate:0.##} FPS") { Checked = selected == rate };
                item.Click += (s, e) => SetViewSettings(slot, ViewSettings(slot) with { PreviewFrameRate = rate });
                menu.DropDownItems.Add(item);
            }
            return menu;
        }

        private void AddFocusMenus()
        {
            bool single = layoutMode == CameraLayoutMode.Single;
            trayContextMenu.Items.Add(CreateFocusMenu(single ? "Focus area" : "Primary Focus area", primarySlot));
            trayContextMenu.Items.Add(CreatePreviewRateMenu(single ? "Preview Frame Rate" : "Primary Preview Frame Rate", primarySlot));
            if (!single)
            {
                trayContextMenu.Items.Add(CreateFocusMenu("Secondary Focus area", secondarySlot));
                trayContextMenu.Items.Add(CreatePreviewRateMenu("Secondary Preview Frame Rate", secondarySlot));
            }
            var fit = new ToolStripMenuItem("Fit window to view") { Enabled = !isFullScreen &&
                WindowState == FormWindowState.Normal };
            fit.Click += (s, e) => FitWindowToView();
            trayContextMenu.Items.Add(fit);
        }

        private void InitializeFocusViewer()
        {
            videoPanel.MouseMove += (s, e) => FocusMouseMove(primarySlot, videoPanel, e);
            videoPanel.MouseUp += (s, e) => FocusMouseUp(primarySlot, videoPanel, e);
            videoPanel.MouseWheel += (s, e) => RouteFocusWheel(videoPanel, e);
            videoPanel.MouseCaptureChanged += (s, e) => FinishLostFocusCapture(videoPanel);
            videoPanel.Paint += (s, e) => PaintFocus(primarySlot, videoPanel, e);
            videoPanel.Resize += (s, e) => UpdatePreviewLayout();
            VisibleChanged += (s, e) => UpdateVisibilitySuspension();
        }

        private void BeginFocusSelection(CameraSlot slot)
        {
            CancelFocusGesture();
            if (slot.Session?.State != CameraSessionState.Running) return;
            focusSlot = slot;
            selectingFocus = true;
            Control control = FeedControl(slot);
            control.Cursor = Cursors.Cross;
            control.Focus();
            control.Invalidate();
        }

        private Rectangle DisplayedImageBounds(CameraSlot slot, Control control)
        {
            Size source = SourceSize(slot);
            CameraViewSettings view = slot.DisplayedView ?? ViewSettings(slot);
            return CameraViewSettings.ImageBounds(control.ClientSize, view.SourceRectangle(source).Size);
        }

        private bool FocusMouseDown(CameraSlot slot, Control source, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || slot.Session?.State != CameraSessionState.Running) return false;
            Control control = FeedControl(slot);
            Point location = control.PointToClient(source.PointToScreen(e.Location));
            bool selection = selectingFocus && focusSlot == slot;
            bool insetHandle = slot == secondarySlot && layoutMode == CameraLayoutMode.PictureInPicture &&
                (location.X < 6 || location.X >= control.Width - 6 || location.Y < 24 ||
                 location.Y >= control.Height - 6 ||
                 (location.X >= control.Width - 18 && location.Y >= control.Height - 18));
            if (!selection && (insetHandle || ViewSettings(slot).IsFullFrame)) return false;
            Rectangle bounds = DisplayedImageBounds(slot, control);
            if (!bounds.Contains(location)) return false;
            focusSlot = slot;
            draggingFocus = true;
            gestureView = selection ? slot.DisplayedView ?? ViewSettings(slot) : ViewSettings(slot);
            gestureImageBounds = bounds;
            focusStart = focusEnd = location;
            source.Capture = true;
            return true;
        }

        private void FocusMouseMove(CameraSlot slot, Control source, MouseEventArgs e)
        {
            if (!draggingFocus || focusSlot != slot) return;
            Control control = FeedControl(slot);
            focusEnd = control.PointToClient(source.PointToScreen(e.Location));
            if (!selectingFocus)
            {
                SetViewSettings(slot, gestureView with
                {
                    X = gestureView.X - (double)(focusEnd.X - focusStart.X) / gestureImageBounds.Width * gestureView.Width,
                    Y = gestureView.Y - (double)(focusEnd.Y - focusStart.Y) / gestureImageBounds.Height * gestureView.Height,
                    PreviewFrameRate = ViewSettings(slot).PreviewFrameRate
                }, false);
            }
            control.Invalidate();
        }

        private void FocusMouseUp(CameraSlot slot, Control source, MouseEventArgs e)
        {
            if (!draggingFocus || focusSlot != slot || e.Button != MouseButtons.Left) return;
            FocusMouseMove(slot, source, e);
            if (selectingFocus)
            {
                var selection = Rectangle.FromLTRB(Math.Min(focusStart.X, focusEnd.X), Math.Min(focusStart.Y, focusEnd.Y),
                    Math.Max(focusStart.X, focusEnd.X), Math.Max(focusStart.Y, focusEnd.Y));
                Rectangle clipped = Rectangle.Intersect(selection, gestureImageBounds);
                if (clipped.Width >= 3 && clipped.Height >= 3)
                    SetViewSettings(slot, gestureView.Select(selection, gestureImageBounds) with
                        { PreviewFrameRate = ViewSettings(slot).PreviewFrameRate });
            }
            draggingFocus = false;
            selectingFocus = false;
            source.Capture = false;
            FeedControl(slot).Cursor = Cursors.Default;
            FeedControl(slot).Invalidate();
            SaveSettings();
            UpdateTrayMenu();
        }

        private void FocusMouseWheel(CameraSlot slot, Control source, MouseEventArgs e)
        {
            if (selectingFocus || draggingFocus || slot.Session?.State != CameraSessionState.Running) return;
            Control control = FeedControl(slot);
            Point point = control.PointToClient(source.PointToScreen(e.Location));
            Rectangle bounds = DisplayedImageBounds(slot, control);
            if (!bounds.Contains(point) || e.Delta == 0) return;
            CameraViewSettings displayed = slot.DisplayedView ?? ViewSettings(slot);
            CameraViewSettings view = ViewSettings(slot);
            double sourceX = displayed.X + (double)(point.X - bounds.X) / bounds.Width * displayed.Width;
            double sourceY = displayed.Y + (double)(point.Y - bounds.Y) / bounds.Height * displayed.Height;
            SetViewSettings(slot, view.Zoom(Math.Pow(1.15, -e.Delta / 120d),
                (sourceX - view.X) / view.Width, (sourceY - view.Y) / view.Height,
                SourceSize(slot)));
        }

        private void RouteFocusWheel(Control source, MouseEventArgs e)
        {
            CameraSlot slot = primarySlot;
            if (layoutMode != CameraLayoutMode.Single)
            {
                Point point = videoPanel.PointToClient(source.PointToScreen(e.Location));
                if (secondarySlot.View.Bounds.Contains(point)) slot = secondarySlot;
                else if (!primarySlot.View.Bounds.Contains(point)) return;
            }
            FocusMouseWheel(slot, source, e);
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
        }

        private void PaintFocus(CameraSlot slot, Control control, PaintEventArgs e)
        {
            if (!selectingFocus || focusSlot != slot) return;
            e.Graphics.DrawString("Drag around the subject. Escape cancels.", menuBaseFont, Brushes.Yellow, 8, 28);
            if (!draggingFocus) return;
            using var pen = new Pen(Color.Yellow, 2);
            Rectangle selection = Rectangle.Intersect(gestureImageBounds,
                Rectangle.FromLTRB(Math.Min(focusStart.X, focusEnd.X), Math.Min(focusStart.Y, focusEnd.Y),
                    Math.Max(focusStart.X, focusEnd.X), Math.Max(focusStart.Y, focusEnd.Y)));
            if (selection.Width > 0 && selection.Height > 0)
                e.Graphics.DrawRectangle(pen, selection);
        }

        private void FinishLostFocusCapture(Control source)
        {
            if (source.Capture || !draggingFocus) return;
            CancelFocusGesture();
        }

        private void CancelFocusGesture()
        {
            CameraSlot slot = focusSlot;
            bool wasDragging = draggingFocus;
            bool wasSelecting = selectingFocus;
            draggingFocus = selectingFocus = false;
            focusSlot = null;
            if (slot == null) return;
            if (wasDragging && !wasSelecting && gestureView != null)
                SetViewSettings(slot, gestureView with { PreviewFrameRate = ViewSettings(slot).PreviewFrameRate }, false);
            Control control = FeedControl(slot);
            if (control == null || control.IsDisposed) return;
            control.Capture = false;
            control.Cursor = Cursors.Default;
            control.Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape && (selectingFocus || draggingFocus))
            {
                CancelFocusGesture();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void FitWindowToView()
        {
            if (isFullScreen || WindowState != FormWindowState.Normal) return;
            double primaryAspect = FocusAspect(primarySlot);
            double secondaryAspect = FocusAspect(secondarySlot);
            double aspect = layoutMode switch
            {
                CameraLayoutMode.SideBySide => primaryAspect + secondaryAspect,
                CameraLayoutMode.Vertical => 1 / (1 / primaryAspect + 1 / secondaryAspect),
                _ => primaryAspect
            };
            Rectangle work = Screen.FromControl(this).WorkingArea;
            Size chrome = new Size(Width - ClientSize.Width, Height - ClientSize.Height);
            int maximumWidth = Math.Max(1, work.Width - chrome.Width);
            int maximumHeight = Math.Max(1, work.Height - chrome.Height);
            int width = Math.Clamp(ClientSize.Width, 1, maximumWidth);
            int height = Math.Max(1, (int)Math.Min(int.MaxValue, Math.Round(width / aspect)));
            if (height > maximumHeight)
            {
                height = maximumHeight;
                width = Math.Clamp((int)Math.Round(height * aspect), 1, maximumWidth);
            }
            ClientSize = new Size(width, height);
            Location = new Point(Math.Clamp(Left, work.Left, Math.Max(work.Left, work.Right - Width)),
                Math.Clamp(Top, work.Top, Math.Max(work.Top, work.Bottom - Height)));
        }

        private void UpdateVisibilitySuspension()
        {
            if (!viewerLoaded || isDisposing || IsDisposed) return;
            bool suspended = !Visible || WindowState == FormWindowState.Minimized;
            if (visibilitySuspended == suspended) return;
            visibilitySuspended = suspended;
            CancelFocusGesture();
            if (suspended)
            {
                StopSlot(primarySlot);
                StopSlot(secondarySlot);
                ClearVideoPanel();
                frameTimer.Stop();
                clockTimer.Stop();
            }
            else
            {
                clockTimer.Start();
                if (isWebcamEnabled)
                {
                    frameTimer.Start();
                    _ = RestartSlotAsync(primarySlot);
                    if (layoutMode != CameraLayoutMode.Single) _ = RestartSlotAsync(secondarySlot);
                }
            }
            UpdateTrayMenu();
        }

        private static void ReleaseDisplayedFrame(CameraSlot slot, Image image)
        {
            if (image == null) return;
            if (!ReferenceEquals(slot.DisplayedBitmap, image))
            {
                image.Dispose();
                return;
            }
            CameraSession owner = slot.DisplayedOwner;
            slot.DisplayedOwner = null;
            slot.DisplayedBitmap = null;
            slot.DisplayedView = null;
            if (image is Bitmap bitmap && owner != null) owner.ReturnFrame(bitmap);
            else image?.Dispose();
        }
    }
}
