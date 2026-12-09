using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WebcamWindows
{
    internal enum CameraLayoutMode
    {
        Single,
        SideBySide,
        Vertical,
        PictureInPicture
    }

    internal static class CameraLayout
    {
        public static Rectangle Inset(Size container, double x, double y, double width, double aspect)
        {
            if (container.Width <= 0 || container.Height <= 0)
                return Rectangle.Empty;

            if (!double.IsFinite(aspect) || aspect <= 0)
                aspect = 4.0 / 3.0;
            if (!double.IsFinite(x)) x = 0.68;
            if (!double.IsFinite(y)) y = 0.65;
            if (!double.IsFinite(width) || width <= 0) width = 0.28;

            int maximumWidth = Math.Max(1, (int)Math.Min(container.Width, Math.Floor(container.Height * aspect)));
            int minimumWidth = Math.Min(80, maximumWidth);
            int insetWidth = (int)Math.Clamp(Math.Round(width * container.Width), minimumWidth, maximumWidth);
            int insetHeight = (int)Math.Clamp(Math.Round(insetWidth / aspect), 1, container.Height);
            int left = (int)Math.Clamp(Math.Round(x * container.Width), 0, container.Width - insetWidth);
            int top = (int)Math.Clamp(Math.Round(y * container.Height), 0, container.Height - insetHeight);
            return new Rectangle(left, top, insetWidth, insetHeight);
        }
    }

    internal sealed class CameraDevice
    {
        public CameraDevice(string name, string id, int captureIndex, bool usesDirectShow = true)
        {
            Name = name;
            Id = string.IsNullOrEmpty(id) ? $"index:{captureIndex}:{name}" : id;
            CaptureIndex = captureIndex;
            UsesDirectShow = usesDirectShow;
        }

        public string Name { get; }
        public string Id { get; }
        public int CaptureIndex { get; }
        public bool UsesDirectShow { get; }

        public static int FindIndex(IReadOnlyList<CameraDevice> devices, string id, string name)
        {
            for (int i = 0; i < devices.Count; i++)
            {
                if (!string.IsNullOrEmpty(id))
                {
                    if (string.Equals(devices[i].Id, id, StringComparison.OrdinalIgnoreCase))
                        return i;
                }
                else if (!string.IsNullOrEmpty(name) && devices[i].Name == name)
                {
                    return i;
                }
            }
            return -1;
        }
    }

    internal sealed class DualViewerSettings
    {
        public string PrimaryDeviceId;
        public string SecondaryDeviceId;
        public string SecondaryName;
        public Size SecondaryResolution;
        public CameraLayoutMode Layout = CameraLayoutMode.Single;
        public CameraLayoutMode LastDualLayout = CameraLayoutMode.SideBySide;
        public double InsetX = 0.68;
        public double InsetY = 0.65;
        public double InsetWidth = 0.28;

        public static DualViewerSettings Read(JsonElement root)
        {
            var settings = new DualViewerSettings();
            if (root.TryGetProperty("PrimaryDeviceId", out var primary) && primary.ValueKind == JsonValueKind.String)
                settings.PrimaryDeviceId = primary.GetString();
            if (root.TryGetProperty("SecondaryDeviceId", out var secondary) && secondary.ValueKind == JsonValueKind.String)
                settings.SecondaryDeviceId = secondary.GetString();
            if (root.TryGetProperty("SecondaryWebcamName", out var name) && name.ValueKind == JsonValueKind.String)
                settings.SecondaryName = name.GetString();
            int width = root.TryGetProperty("SecondaryResolutionWidth", out var w) &&
                w.ValueKind == JsonValueKind.Number && w.TryGetInt32(out int sw) ? sw : 0;
            int height = root.TryGetProperty("SecondaryResolutionHeight", out var h) &&
                h.ValueKind == JsonValueKind.Number && h.TryGetInt32(out int sh) ? sh : 0;
            if (width > 0 && height > 0)
            {
                if (width <= 16384 && height <= 16384 && (long)width * height <= 100_000_000)
                    settings.SecondaryResolution = new Size(width, height);
            }
            if (root.TryGetProperty("CameraLayout", out var layout) && layout.ValueKind == JsonValueKind.String &&
                Enum.TryParse(layout.GetString(), out CameraLayoutMode parsed) && Enum.IsDefined(parsed))
                settings.Layout = parsed;
            if (settings.Layout != CameraLayoutMode.Single)
                settings.LastDualLayout = settings.Layout;
            if (root.TryGetProperty("LastDualLayout", out var lastLayout) && lastLayout.ValueKind == JsonValueKind.String &&
                Enum.TryParse(lastLayout.GetString(), out CameraLayoutMode parsedLast) &&
                Enum.IsDefined(parsedLast) && parsedLast != CameraLayoutMode.Single)
                settings.LastDualLayout = parsedLast;
            if (root.TryGetProperty("InsetX", out var x) && x.ValueKind == JsonValueKind.Number &&
                x.TryGetDouble(out double dx) && double.IsFinite(dx))
                settings.InsetX = Math.Clamp(dx, 0, 1);
            if (root.TryGetProperty("InsetY", out var y) && y.ValueKind == JsonValueKind.Number &&
                y.TryGetDouble(out double dy) && double.IsFinite(dy))
                settings.InsetY = Math.Clamp(dy, 0, 1);
            if (root.TryGetProperty("InsetWidth", out var iw) && iw.ValueKind == JsonValueKind.Number &&
                iw.TryGetDouble(out double dw) && double.IsFinite(dw) && dw > 0)
                settings.InsetWidth = Math.Clamp(dw, 0.01, 1);
            return settings;
        }
    }

    internal sealed class CameraViewPanel : Panel
    {
        public CameraViewPanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
        }
    }

    public partial class MainForm
    {
        private sealed class CameraSlot
        {
            public string DeviceId;
            public string DeviceName;
            public Size PreferredResolution;
            public List<Size> Resolutions = new List<Size>();
            public List<VideoFormat> Formats = new List<VideoFormat>();
            public CameraSession Session;
            public Task Stopping = Task.CompletedTask;
            public CancellationTokenSource StartCancellation = new CancellationTokenSource();
            public int Generation;
            public CameraSessionState? LastState;
            public bool IsStalled;
            public bool FrameRateWarningReported;
            public long StopWaitStarted;
            public bool StopWaitWarningReported;
            public Panel View;
            public Label Status;
            public CameraSession DisplayedOwner;
            public Bitmap DisplayedBitmap;
            public CameraViewSettings DisplayedView;
        }

        private List<CameraDevice> cameraDevices = new List<CameraDevice>();
        private readonly Dictionary<string, List<VideoFormat>> videoFormatCache =
            new Dictionary<string, List<VideoFormat>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<Size>> resolutionCache =
            new Dictionary<string, List<Size>>(StringComparer.OrdinalIgnoreCase);
        private Func<CameraDevice, Size?, bool, CameraSession> cameraSessionFactory;
        private readonly CameraDeviceLeaseManager cameraDeviceLeases = new CameraDeviceLeaseManager();
        private readonly CameraSlot primarySlot = new CameraSlot();
        private readonly CameraSlot secondarySlot = new CameraSlot();
        private CameraLayoutMode layoutMode = CameraLayoutMode.Single;
        private CameraLayoutMode lastDualLayout = CameraLayoutMode.SideBySide;
        private string savedPrimaryDeviceId;
        private double insetX = 0.68;
        private double insetY = 0.65;
        private double insetWidth = 0.28;
        private double captureFrameRate = 30;
        private readonly Queue<string> cameraOperationLog = new Queue<string>();
        private readonly object cameraOperationLogLock = new object();
        private bool movingInset;
        private bool resizingInset;
        private int layoutGeneration;
        private Point insetMouseStart;
        private Rectangle insetStartBounds;

        private int FindDeviceIndex(string id, string name)
        {
            return CameraDevice.FindIndex(cameraDevices, id, name);
        }

        private List<VideoFormat> GetCachedVideoFormats(string deviceId)
        {
            return deviceId != null && videoFormatCache.TryGetValue(deviceId, out List<VideoFormat> formats)
                ? formats.ToList() : null;
        }

        private void InvalidateVideoFormatCache(string deviceId = null)
        {
            if (string.IsNullOrEmpty(deviceId))
            {
                videoFormatCache.Clear();
                resolutionCache.Clear();
            }
            else
            {
                videoFormatCache.Remove(deviceId);
                resolutionCache.Remove(deviceId);
            }
        }

        private string GetPrimaryDeviceId()
        {
            if (layoutMode != CameraLayoutMode.Single)
                return primarySlot.DeviceId;
            return currentDeviceIndex >= 0 && currentDeviceIndex < cameraDevices.Count
                ? cameraDevices[currentDeviceIndex].Id : savedPrimaryDeviceId;
        }

        private void InitializeDualViewer()
        {
            if (primarySlot.View != null)
                return;

            CreateView(primarySlot);
            CreateView(secondarySlot);
            videoPanel.Resize += (s, e) => ArrangeDualViews();
            ArrangeDualViews();
        }

        private void CreateView(CameraSlot slot)
        {
            var view = new CameraViewPanel
            {
                Name = slot == primarySlot ? "primaryCameraView" : "secondaryCameraView",
                BackColor = videoPanel.BackColor,
                BackgroundImageLayout = ImageLayout.Zoom,
                Visible = false
            };
            var status = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.White,
                BackColor = Color.FromArgb(48, 48, 48),
                Text = "Starting camera..."
            };
            slot.View = view;
            slot.Status = status;
            view.Controls.Add(status);
            videoPanel.Controls.Add(view);

            view.MouseDown += (s, e) => ViewMouseDown(slot, view, e);
            status.MouseDown += (s, e) => ViewMouseDown(slot, status, e);
            view.MouseMove += (s, e) => ViewMouseMove(slot, view, e);
            status.MouseMove += (s, e) => ViewMouseMove(slot, status, e);
            view.MouseUp += (s, e) => { FocusMouseUp(slot, view, e); ViewMouseUp(s, e); };
            status.MouseUp += (s, e) => { FocusMouseUp(slot, status, e); ViewMouseUp(s, e); };
            view.MouseWheel += (s, e) => RouteFocusWheel(view, e);
            view.MouseCaptureChanged += (s, e) => FinishLostFocusCapture(view);
            view.ContextMenuStrip = trayContextMenu;
            status.ContextMenuStrip = trayContextMenu;
            view.MouseCaptureChanged += (s, e) => EndInsetDrag();
            status.MouseCaptureChanged += (s, e) => EndInsetDrag();
            view.DoubleClick += (s, e) => ViewDoubleClick(slot);
            status.DoubleClick += (s, e) => ViewDoubleClick(slot);
            PaintEventHandler paintHandle = (s, e) =>
            {
                if (slot == secondarySlot && layoutMode == CameraLayoutMode.PictureInPicture)
                {
                    using (var pen = new Pen(Color.White, 2))
                        e.Graphics.DrawRectangle(pen, 1, 1, Math.Max(0, ((Control)s).Width - 3),
                            Math.Max(0, ((Control)s).Height - 3));
                    e.Graphics.FillRectangle(Brushes.White, Math.Max(0, ((Control)s).Width - 12),
                        Math.Max(0, ((Control)s).Height - 12), 10, 10);
                    e.Graphics.FillRectangle(Brushes.DimGray, 2, 2, Math.Max(0, ((Control)s).Width - 4), 22);
                    e.Graphics.DrawString("Move inset", menuBaseFont, Brushes.White, 6, 4);
                }
                PaintFocus(slot, (Control)s, e);
            };
            view.Paint += paintHandle;
            status.Paint += paintHandle;
        }

        private void ViewDoubleClick(CameraSlot slot)
        {
            if (selectingFocus || draggingFocus || !ViewSettings(slot).IsFullFrame) return;
            if (slot == secondarySlot && layoutMode == CameraLayoutMode.PictureInPicture)
                return;
            VideoPanel_DoubleClick(this, EventArgs.Empty);
        }

        private void ViewMouseDown(CameraSlot slot, Control source, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) slot.View.Focus();
            if (e.Button == MouseButtons.Right)
            {
                return;
            }
            if (FocusMouseDown(slot, source, e)) return;
            if (e.Button != MouseButtons.Left || slot != secondarySlot ||
                layoutMode != CameraLayoutMode.PictureInPicture)
                return;

            Point location = slot.View.PointToClient(source.PointToScreen(e.Location));
            resizingInset = location.X >= slot.View.Width - 18 && location.Y >= slot.View.Height - 18;
            if (!resizingInset && location.X >= 6 && location.X < slot.View.Width - 6 &&
                location.Y >= 24 && location.Y < slot.View.Height - 6)
                return;
            movingInset = !resizingInset;
            insetMouseStart = videoPanel.PointToClient(source.PointToScreen(e.Location));
            insetStartBounds = slot.View.Bounds;
            source.Capture = true;
        }

        private void ViewMouseMove(CameraSlot slot, Control source, MouseEventArgs e)
        {
            FocusMouseMove(slot, source, e);
            if (draggingFocus) return;
            if (slot != secondarySlot || (!movingInset && !resizingInset))
                return;
            Point point = videoPanel.PointToClient(source.PointToScreen(e.Location));
            int dx = point.X - insetMouseStart.X;
            int dy = point.Y - insetMouseStart.Y;
            if (videoPanel.Width <= 0 || videoPanel.Height <= 0)
                return;

            if (movingInset)
            {
                insetX = (double)(insetStartBounds.X + dx) / videoPanel.Width;
                insetY = (double)(insetStartBounds.Y + dy) / videoPanel.Height;
            }
            else
            {
                double aspect = SecondaryAspectRatio();
                double delta = Math.Abs(dx) >= Math.Abs(dy * aspect) ? dx : dy * aspect;
                double available = Math.Min(videoPanel.Width - insetStartBounds.X,
                    (videoPanel.Height - insetStartBounds.Y) * aspect);
                double minimum = Math.Min(80, available);
                insetWidth = Math.Clamp(insetStartBounds.Width + delta, minimum, Math.Max(minimum, available))
                    / videoPanel.Width;
            }
            ArrangeDualViews();
            Rectangle bounds = secondarySlot.View.Bounds;
            insetX = (double)bounds.X / videoPanel.Width;
            insetY = (double)bounds.Y / videoPanel.Height;
            insetWidth = (double)bounds.Width / videoPanel.Width;
        }

        private void ViewMouseUp(object sender, MouseEventArgs e)
        {
            ((Control)sender).Capture = false;
            EndInsetDrag();
        }

        private void EndInsetDrag()
        {
            if (movingInset || resizingInset)
            {
                movingInset = false;
                resizingInset = false;
                SaveSettings();
            }
        }

        private double SecondaryAspectRatio()
        {
            return FocusAspect(secondarySlot);
        }

        private void ArrangeDualViews()
        {
            if (primarySlot.View == null || videoPanel.IsDisposed)
                return;
            bool dual = layoutMode != CameraLayoutMode.Single;
            primarySlot.View.Visible = dual;
            secondarySlot.View.Visible = dual;
            if (!dual)
            {
                UpdatePreviewLayout();
                return;
            }

            int width = videoPanel.ClientSize.Width;
            int height = videoPanel.ClientSize.Height;
            if (layoutMode == CameraLayoutMode.SideBySide)
            {
                int firstWidth = (int)Math.Round(width * FocusAspect(primarySlot) /
                    (FocusAspect(primarySlot) + FocusAspect(secondarySlot)));
                primarySlot.View.Bounds = new Rectangle(0, 0, firstWidth, height);
                secondarySlot.View.Bounds = new Rectangle(firstWidth, 0, width - firstWidth, height);
            }
            else if (layoutMode == CameraLayoutMode.Vertical)
            {
                int firstHeight = (int)Math.Round(height * FocusAspect(secondarySlot) /
                    (FocusAspect(primarySlot) + FocusAspect(secondarySlot)));
                primarySlot.View.Bounds = new Rectangle(0, 0, width, firstHeight);
                secondarySlot.View.Bounds = new Rectangle(0, firstHeight, width, height - firstHeight);
            }
            else
            {
                primarySlot.View.Bounds = videoPanel.ClientRectangle;
                secondarySlot.View.Bounds = CameraLayout.Inset(videoPanel.ClientSize,
                    insetX, insetY, insetWidth, SecondaryAspectRatio());
                secondarySlot.View.BringToFront();
            }
            secondarySlot.View.Invalidate();
            UpdatePreviewLayout();
        }

        private void SetDualBackgroundColor(Color color)
        {
            if (primarySlot.View != null)
            {
                primarySlot.View.BackColor = color;
                secondarySlot.View.BackColor = color;
            }
        }

        private void AddDualViewerMenus()
        {
            var mode = new ToolStripMenuItem("Camera Mode");
            var single = new ToolStripMenuItem("One camera") { Checked = layoutMode == CameraLayoutMode.Single };
            single.Click += async (s, e) => await SetLayoutAsync(CameraLayoutMode.Single);
            mode.DropDownItems.Add(single);
            var dual = new ToolStripMenuItem("Two cameras") { Checked = layoutMode != CameraLayoutMode.Single };
            dual.Click += async (s, e) => await SetLayoutAsync(lastDualLayout);
            mode.DropDownItems.Add(dual);
            trayContextMenu.Items.Add(mode);
            AddFrameRateMenu();
            AddFocusMenus();

            if (layoutMode != CameraLayoutMode.Single)
            {
                var layout = new ToolStripMenuItem("Camera Layout");
                AddLayoutItem(layout, "Side by side", CameraLayoutMode.SideBySide);
                AddLayoutItem(layout, "Vertical stack", CameraLayoutMode.Vertical);
                AddLayoutItem(layout, "Picture-in-picture", CameraLayoutMode.PictureInPicture);
                trayContextMenu.Items.Add(layout);
                trayContextMenu.Items.Add(CreateCameraMenu("Primary Camera", primarySlot, secondarySlot));
                trayContextMenu.Items.Add(CreateCameraMenu("Secondary Camera", secondarySlot, primarySlot));
                trayContextMenu.Items.Add(CreateResolutionMenu("Primary Resolution", primarySlot));
                trayContextMenu.Items.Add(CreateResolutionMenu("Secondary Resolution", secondarySlot));
            }
        }

        private void AddFrameRateMenu()
            {
                var menu = new ToolStripMenuItem("Camera Frame Rate");
                foreach (double frameRate in new[] { 15d, 30d, 60d })
                {
                    var item = new ToolStripMenuItem($"{frameRate:0} FPS")
                    {
                        Checked = captureFrameRate == frameRate,
                        Enabled = IsFrameRateSupported(primarySlot, frameRate) &&
                            (layoutMode == CameraLayoutMode.Single || IsFrameRateSupported(secondarySlot, frameRate))
                    };
                    item.Click += async (s, e) => await SetFrameRateAsync(frameRate);
                    menu.DropDownItems.Add(item);
                }
                trayContextMenu.Items.Add(menu);
            }

        private static bool IsFrameRateSupported(CameraSlot slot, double frameRate)
        {
            if (slot.Formats.Count == 0 || slot.PreferredResolution.Width <= 0 ||
                slot.PreferredResolution.Height <= 0)
                return true;

            return slot.Formats.Any(format =>
                format.Width == slot.PreferredResolution.Width &&
                format.Height == slot.PreferredResolution.Height &&
                format.FrameRate > 0 && Math.Abs(format.FrameRate - frameRate) < 1);
        }

        private async Task SetFrameRateAsync(double frameRate)
        {
            if (isDisposing || captureFrameRate == frameRate)
                return;

            CameraSession.NormalizeFrameRate(frameRate);
            foreach (CameraSlot slot in new[] { primarySlot, secondarySlot })
                if (slot.DeviceId != null && !cameraViews.ContainsKey(slot.DeviceId))
                    cameraViews[slot.DeviceId] = ViewSettings(slot);
            captureFrameRate = frameRate;
            UpdatePreviewTimer();
            SaveSettings();
            UpdateTrayMenu();

            if (!isWebcamEnabled || visibilitySuspended)
                return;
            if (layoutMode == CameraLayoutMode.Single)
                await RestartSlotAsync(primarySlot);
            else
                await Task.WhenAll(RestartSlotAsync(primarySlot), RestartSlotAsync(secondarySlot));
        }

        private void AddLayoutItem(ToolStripMenuItem menu, string text, CameraLayoutMode value)
        {
            var item = new ToolStripMenuItem(text) { Checked = layoutMode == value };
            item.Click += async (s, e) => await SetLayoutAsync(value);
            menu.DropDownItems.Add(item);
        }

        private ToolStripMenuItem CreateCameraMenu(string title, CameraSlot slot, CameraSlot other)
        {
            var menu = new ToolStripMenuItem(title);
            if (cameraDevices.Count == 0)
                menu.DropDownItems.Add(new ToolStripMenuItem("No cameras found") { Enabled = false });

            for (int i = 0; i < cameraDevices.Count; i++)
            {
                CameraDevice device = cameraDevices[i];
                int otherIndex = FindDeviceIndex(other.DeviceId, other.DeviceName);
                string text = cameraDevices.Count(d => d.Name == device.Name) > 1
                    ? $"{device.Name} ({i + 1})" : device.Name;
                var item = new ToolStripMenuItem(text)
                {
                    Checked = string.Equals(slot.DeviceId, device.Id, StringComparison.OrdinalIgnoreCase),
                    Enabled = otherIndex < 0 ||
                        !string.Equals(cameraDevices[otherIndex].Id, device.Id, StringComparison.OrdinalIgnoreCase)
                };
                item.Click += async (s, e) =>
                {
                    if (!string.Equals(slot.DeviceId, device.Id, StringComparison.OrdinalIgnoreCase))
                        slot.PreferredResolution = Size.Empty;
                    slot.DeviceId = device.Id;
                    slot.DeviceName = device.Name;
                    if (slot == primarySlot)
                    {
                        currentDeviceIndex = FindDeviceIndex(device.Id, null);
                        currentWebcamName = device.Name;
                        savedPrimaryDeviceId = device.Id;
                        UpdateWindowTitle(device.Name);
                    }
                    SaveSettings();
                    UpdateTrayMenu();
                    await RestartSlotAsync(slot);
                };
                menu.DropDownItems.Add(item);
            }
            return menu;
        }

        private ToolStripMenuItem CreateResolutionMenu(string title, CameraSlot slot)
        {
            var menu = new ToolStripMenuItem(title);
            if (slot.Resolutions.Count == 0)
                menu.DropDownItems.Add(new ToolStripMenuItem("No resolutions detected") { Enabled = false });
            foreach (Size resolution in slot.Resolutions)
            {
                var item = new ToolStripMenuItem($"{resolution.Width}x{resolution.Height}")
                {
                    Checked = slot.Session != null && slot.Session.Resolution == resolution
                };
                item.Click += async (s, e) =>
                {
                    slot.PreferredResolution = resolution;
                    if (slot == primarySlot)
                        currentResolution = new OpenCvSharp.Size(resolution.Width, resolution.Height);
                    SaveSettings();
                    await RestartSlotAsync(slot);
                };
                menu.DropDownItems.Add(item);
            }
            menu.Enabled = isWebcamEnabled;
            return menu;
        }

        private async Task SetLayoutAsync(CameraLayoutMode value)
        {
            if (isDisposing || value == layoutMode)
                return;
            int generation = ++layoutGeneration;
            CancelFocusGesture();
            InitializeDualViewer();
            bool wasSingle = layoutMode == CameraLayoutMode.Single;
            if (wasSingle)
            {
                primarySlot.DeviceId = GetPrimaryDeviceId();
                primarySlot.DeviceName = currentWebcamName;
                primarySlot.PreferredResolution = new Size(currentResolution.Width, currentResolution.Height);
                string name = currentWebcamName;
                StopWebcam();
                currentWebcamName = name;
                if (string.IsNullOrEmpty(secondarySlot.DeviceId) && string.IsNullOrEmpty(secondarySlot.DeviceName))
                {
                    CameraDevice next = cameraDevices.FirstOrDefault(d => d.Id != primarySlot.DeviceId);
                    if (next != null)
                    {
                        secondarySlot.DeviceId = next.Id;
                        secondarySlot.DeviceName = next.Name;
                    }
                }
            }
            layoutMode = value;
            if (value != CameraLayoutMode.Single)
                lastDualLayout = value;
            if (value == CameraLayoutMode.Single)
            {
                savedPrimaryDeviceId = primarySlot.DeviceId;
                currentDeviceIndex = FindDeviceIndex(primarySlot.DeviceId, primarySlot.DeviceName);
            }
            ArrangeDualViews();
            SaveSettings();
            UpdateTrayMenu();

            if (value == CameraLayoutMode.Single)
            {
                StopSlot(primarySlot);
                StopSlot(secondarySlot);
                frameTimer.Stop();
                if (isWebcamEnabled && !primarySlot.Stopping.IsCompleted)
                {
                    ShowStatusScreen("WAITING FOR CAMERA TO RELEASE...", Color.Navy);
                    if (await Task.WhenAny(primarySlot.Stopping, Task.Delay(TimeSpan.FromSeconds(5))) !=
                        primarySlot.Stopping && generation == layoutGeneration)
                    {
                        ShowStatusScreen("THE CAMERA DRIVER IS STILL BLOCKED.\n" +
                            "Its device remains reserved. The viewer will not open it concurrently.", Color.DarkOrange);
                        RecordCameraOperation($"{primarySlot.DeviceName ?? "Camera"}: mode transition waiting over 5 seconds for stop");
                    }
                }
                await primarySlot.Stopping;
                if (isDisposing || layoutMode != CameraLayoutMode.Single || generation != layoutGeneration)
                    return;
                currentDeviceIndex = FindDeviceIndex(primarySlot.DeviceId, primarySlot.DeviceName);
                if (isWebcamEnabled && currentDeviceIndex >= 0)
                {
                    savedWidth = primarySlot.PreferredResolution.Width;
                    savedHeight = primarySlot.PreferredResolution.Height;
                    try { StartWebcam(currentDeviceIndex); }
                    catch (Exception ex) { ShowDisabledScreen(); MessageBox.Show(ex.Message, "Camera Error"); }
                }
                else
                {
                    if (isWebcamEnabled && !visibilitySuspended)
                        ShowStatusScreen("SELECTED CAMERA NOT FOUND", Color.DarkGray);
                    else
                        ShowDisabledScreen();
                }
            }
            else if (wasSingle)
            {
                await StartDualViewerAsync();
            }
        }

        private async Task StartDualViewerAsync()
        {
            InitializeDualViewer();
            if (string.IsNullOrEmpty(primarySlot.DeviceId) && string.IsNullOrEmpty(primarySlot.DeviceName))
            {
                primarySlot.DeviceId = savedPrimaryDeviceId;
                primarySlot.DeviceName = currentWebcamName;
                primarySlot.PreferredResolution = new Size(savedWidth, savedHeight);
            }
            ArrangeDualViews();
            if (isWebcamEnabled && !visibilitySuspended)
            {
                frameTimer.Start();
                await Task.WhenAll(RestartSlotAsync(primarySlot), RestartSlotAsync(secondarySlot));
            }
            else
            {
                ShowSlotStatus(primarySlot, "Camera disabled");
                ShowSlotStatus(secondarySlot, "Camera disabled");
            }
        }

        private async Task RestartSlotAsync(CameraSlot slot)
        {
            StopSlot(slot);
            int generation = slot.Generation;
            CancellationTokenSource startCancellation = slot.StartCancellation;
            CancellationToken cancellationToken = startCancellation.Token;
            slot.Resolutions.Clear();
            ShowSlotStatus(slot, !isWebcamEnabled ? "Camera disabled" :
                slot.Stopping.IsCompleted ? "Starting camera..." : "Waiting for the previous camera to release...");
            if (!isWebcamEnabled || visibilitySuspended || (layoutMode == CameraLayoutMode.Single && slot != primarySlot) || isDisposing)
                return;
            try
            {
                await slot.Stopping;
                if (isDisposing || visibilitySuspended || (layoutMode == CameraLayoutMode.Single && slot != primarySlot) || !isWebcamEnabled ||
                    generation != slot.Generation)
                    return;
                ShowSlotStatus(slot, "Starting camera...");
                int index = FindDeviceIndex(slot.DeviceId, slot.DeviceName);
                if (index < 0)
                {
                    ShowSlotStatus(slot, string.IsNullOrEmpty(slot.DeviceId) && string.IsNullOrEmpty(slot.DeviceName)
                        ? "Select a camera from the menu." : "Camera not found. Refresh or select another camera.");
                    return;
                }
                CameraDevice device = cameraDevices[index];
                CameraSlot other = slot == primarySlot ? secondarySlot : primarySlot;
                int otherIndex = FindDeviceIndex(other.DeviceId, other.DeviceName);
                if (layoutMode != CameraLayoutMode.Single && otherIndex >= 0 &&
                    string.Equals(device.Id, cameraDevices[otherIndex].Id, StringComparison.OrdinalIgnoreCase))
                {
                    ShowSlotStatus(slot, "Select a different camera.");
                    return;
                }

                Task<IDisposable> leaseWait = cameraDeviceLeases.AcquireAsync(device.Id, cancellationToken).AsTask();
                Task leaseWarning = Task.Delay(TimeSpan.FromSeconds(5));
                if (await Task.WhenAny(leaseWait, leaseWarning) != leaseWait)
                {
                    ShowSlotStatus(slot, "Waiting for the previous capture to release this camera. " +
                        "The device remains reserved until its owner exits the native operation.");
                    RecordCameraOperation($"{device.Name}: waiting over 5 seconds for the current device owner");
                }
                IDisposable deviceLease = await leaseWait;
                bool leaseTransferred = false;
                try
                {
                    if (isDisposing || visibilitySuspended || (layoutMode == CameraLayoutMode.Single && slot != primarySlot) ||
                        !isWebcamEnabled || generation != slot.Generation)
                        return;

                List<VideoFormat> formats = null;
                bool cacheMiss = device.UsesDirectShow &&
                    !videoFormatCache.TryGetValue(device.Id, out formats);
                if (!device.UsesDirectShow)
                    formats = new List<VideoFormat>();
                else if (cacheMiss)
                {
                    formats = await Task.Run(() =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!IsDeviceIndexCurrent(device))
                            throw new InvalidOperationException("The camera list changed. Refresh cameras to retry.");
                        var detected = GetSupportedVideoFormats(device.CaptureIndex);
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!IsDeviceIndexCurrent(device))
                            throw new InvalidOperationException("The camera list changed. Refresh cameras to retry.");
                        return detected;
                    });
                    videoFormatCache[device.Id] = formats.ToList();
                }
                else
                    formats = formats.ToList();
                if (isDisposing || visibilitySuspended || (layoutMode == CameraLayoutMode.Single && slot != primarySlot) || !isWebcamEnabled ||
                    generation != slot.Generation)
                    return;
                int currentIndex = FindDeviceIndex(device.Id, null);
                if (currentIndex < 0 || cameraDevices[currentIndex].CaptureIndex != device.CaptureIndex)
                {
                    ShowSlotStatus(slot, "Camera list changed. Refresh or select a camera to retry.");
                    return;
                }
                slot.DeviceId = device.Id;
                slot.DeviceName = device.Name;
                slot.Formats = formats;
                if (slot == primarySlot)
                {
                    currentDeviceIndex = currentIndex;
                    currentWebcamName = device.Name;
                    savedPrimaryDeviceId = device.Id;
                    UpdateWindowTitle(device.Name);
                }
                slot.Resolutions = formats.Select(f => new Size(f.Width, f.Height))
                    .Where(r => r.Width > 0 && r.Height > 0).Distinct()
                    .OrderBy(r => (long)r.Width * r.Height).ToList();
                if (slot.Resolutions.Count == 0 &&
                    resolutionCache.TryGetValue(device.Id, out List<Size> cachedResolutions))
                    slot.Resolutions = cachedResolutions.ToList();
                Size target = slot.PreferredResolution;
                if (slot.Resolutions.Count > 0 && !slot.Resolutions.Contains(target))
                    target = slot.Resolutions[0];
                Size? requested = target.Width > 0 && target.Height > 0 ? target : null;
                if (requested.HasValue)
                    slot.PreferredResolution = requested.Value;
                slot.Session = cameraSessionFactory(device, requested, slot.Resolutions.Count == 0);
                UpdatePreview(slot);
                UpdatePreviewTimer();
                slot.LastState = null;
                slot.FrameRateWarningReported = false;
                slot.StopWaitStarted = 0;
                slot.StopWaitWarningReported = false;
                RecordCameraOperation($"{device.Name}: capture session started");
                leaseTransferred = true;
                _ = ReleaseDeviceLeaseAfterSessionStopsAsync(slot.Session, deviceLease);
                UpdateTrayMenu();
                }
                finally
                {
                    if (!leaseTransferred)
                        deviceLease.Dispose();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error starting camera: {ex}");
                RecordCameraOperation($"{slot.DeviceName ?? "Camera"}: start failed: {ex.Message}");
                if (!isDisposing && generation == slot.Generation)
                    ShowSlotStatus(slot, $"Camera error: {ex.Message}");
            }
        }

        private static bool IsDeviceIndexCurrent(CameraDevice expected)
        {
            if (!expected.UsesDirectShow)
                return true;
            DirectShowLib.DsDevice[] devices = DirectShowLib.DsDevice.GetDevicesOfCat(
                DirectShowLib.FilterCategory.VideoInputDevice);
            try
            {
                if (expected.CaptureIndex < 0 || expected.CaptureIndex >= devices.Length)
                    return false;
                var actual = devices[expected.CaptureIndex];
                var identified = new CameraDevice(actual.Name, actual.DevicePath, expected.CaptureIndex);
                return string.Equals(expected.Id, identified.Id, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                foreach (var device in devices)
                    device.Dispose();
            }
        }

        private void StopSlot(CameraSlot slot)
        {
            if (focusSlot == slot) CancelFocusGesture();
            if (slot == primarySlot && layoutMode == CameraLayoutMode.Single)
                ClearVideoPanel();
            slot.Generation++;
            slot.StartCancellation.Cancel();
            slot.StartCancellation.Dispose();
            slot.StartCancellation = new CancellationTokenSource();
            if (slot.Session != null)
            {
                slot.Stopping = slot.Session.DisposeAsync().AsTask();
                slot.StopWaitStarted = slot.Stopping.IsCompleted ? 0 : Stopwatch.GetTimestamp();
                slot.StopWaitWarningReported = false;
                RecordCameraOperation($"{slot.DeviceName ?? "Camera"}: stop requested");
                slot.Session = null;
            }
            slot.LastState = null;
            slot.IsStalled = false;
            slot.FrameRateWarningReported = false;
            ClearSlotImage(slot);
        }

        private static async Task ReleaseDeviceLeaseAfterSessionStopsAsync(CameraSession session, IDisposable deviceLease)
        {
            try
            {
                await session.Completion.ConfigureAwait(false);
            }
            finally
            {
                deviceLease.Dispose();
            }
        }

        private void RenderDualViewer()
        {
            if (isDisposing || !isWebcamEnabled || visibilitySuspended)
                return;
            RenderSlot(primarySlot);
            RenderSlot(secondarySlot);
        }

        private void RenderSlot(CameraSlot slot)
        {
            CameraSession session = slot.Session;
            if (session == null)
            {
                if (!slot.Stopping.IsCompleted && slot.StopWaitStarted != 0 &&
                    Stopwatch.GetElapsedTime(slot.StopWaitStarted) >= TimeSpan.FromSeconds(5) &&
                    !slot.StopWaitWarningReported)
                {
                    slot.StopWaitWarningReported = true;
                    string status = "The previous camera operation is still blocked. Its device remains reserved; " +
                        "the viewer will not reopen it concurrently. Wait for the driver to return or restart the app.";
                    ShowSlotStatus(slot, status);
                    RecordCameraOperation($"{slot.DeviceName ?? "Camera"}: stop exceeded 5 seconds; device remains reserved");
                }
                return;
            }
            CameraSessionState state = session.State;
            if (state != slot.LastState)
            {
                slot.LastState = state;
                if (state == CameraSessionState.Failed)
                {
                    RecordCameraOperation($"{slot.DeviceName ?? "Camera"}: capture failed: {session.Error}");
                    if (layoutMode == CameraLayoutMode.Single && slot == primarySlot)
                        ShowStatusScreen($"CAMERA ERROR\n{session.Error}\nRefresh or select a camera to retry.", Color.DarkRed);
                    else
                        ShowSlotStatus(slot, $"Camera error: {session.Error}\nRefresh or select a camera to retry.");
                }
                else if (state == CameraSessionState.Running)
                {
                    slot.IsStalled = false;
                    if (slot.Resolutions.Count == 0 && session.SupportedResolutions.Count > 0)
                        slot.Resolutions = session.SupportedResolutions.ToList();
                    if (session.SupportedResolutions.Count > 0)
                        resolutionCache[slot.DeviceId] = session.SupportedResolutions.ToList();
                    Size actual = session.Resolution;
                    double actualFrameRate = session.FramesPerSecond;
                    bool frameRateMismatch = actualFrameRate > 0 &&
                        Math.Abs(actualFrameRate - captureFrameRate) > Math.Max(1, captureFrameRate * 0.05);
                    bool frameRateRequestRejected = session.BackendName != "unknown" &&
                        !session.FrameRateRequestAccepted;
                    if ((frameRateMismatch || frameRateRequestRejected) && !slot.FrameRateWarningReported)
                    {
                        slot.FrameRateWarningReported = true;
                        trayIcon.ShowBalloonTip(4000, "Camera frame rate",
                            frameRateMismatch
                                ? $"{slot.DeviceName} is reporting {actualFrameRate:F1} FPS instead of {captureFrameRate:F0} FPS."
                                : $"{slot.DeviceName} did not confirm the requested {captureFrameRate:F0} FPS setting.",
                            ToolTipIcon.Warning);
                    }
                    if (actual.Width > 0 && actual.Height > 0)
                    {
                        Size requested = slot.PreferredResolution;
                        if (requested.Width > 0 && requested.Height > 0 &&
                            (Math.Abs(requested.Width - actual.Width) > 5 || Math.Abs(requested.Height - actual.Height) > 5))
                        {
                            trayIcon.ShowBalloonTip(4000, "Camera resolution",
                                $"{slot.DeviceName} is using {actual.Width}x{actual.Height} instead of " +
                                $"{requested.Width}x{requested.Height}.", ToolTipIcon.Warning);
                        }
                        slot.PreferredResolution = actual;
                        if (slot == primarySlot)
                            currentResolution = new OpenCvSharp.Size(actual.Width, actual.Height);
                        SaveSettings();
                        ArrangeDualViews();
                        if (layoutMode == CameraLayoutMode.Single && slot == primarySlot)
                        {
                            supportedResolutions = slot.Resolutions
                                .Select(r => new OpenCvSharp.Size(r.Width, r.Height)).ToList();
                        }
                    }
                }
                UpdateTrayMenu();
            }
            if (state == CameraSessionState.Starting && session.TimeSinceLastFrame > TimeSpan.FromSeconds(5) &&
                !slot.IsStalled)
            {
                slot.IsStalled = true;
                ShowSlotStatus(slot, "Camera is taking too long to start.\nWait for the camera, or restart the app if it remains blocked.");
                RecordCameraOperation($"{slot.DeviceName ?? "Camera"}: startup exceeded 5 seconds");
            }
            if (state != CameraSessionState.Running)
                return;
            Bitmap frame = session.TakeLatestFrame(out CameraViewSettings renderedView);
            if (frame == null)
            {
                if (session.TimeSinceLastFrame > TimeSpan.FromSeconds(5) && !slot.IsStalled)
                {
                    slot.IsStalled = true;
                    ShowSlotStatus(slot, "Camera is not delivering frames.\nRefresh or select a camera to retry.");
                    RecordCameraOperation($"{slot.DeviceName ?? "Camera"}: no frame delivered for over 5 seconds");
                }
                return;
            }
            slot.IsStalled = false;
            if (layoutMode == CameraLayoutMode.Single && slot == primarySlot)
            {
                Image oldImage = videoPanel.BackgroundImage;
                videoPanel.BackgroundImage = frame;
                videoPanel.BackgroundImageLayout = ImageLayout.Zoom;
                ReleaseDisplayedFrame(slot, oldImage);
                slot.DisplayedOwner = session;
                slot.DisplayedBitmap = frame;
                slot.DisplayedView = renderedView;
                session.MarkFramePresented();
                return;
            }
            Image old = slot.View.BackgroundImage;
            slot.View.BackgroundImage = frame;
            ReleaseDisplayedFrame(slot, old);
            slot.DisplayedOwner = session;
            slot.DisplayedBitmap = frame;
            slot.DisplayedView = renderedView;
            session.MarkFramePresented();
            slot.Status.Visible = false;
        }

        private void ShowSlotStatus(CameraSlot slot, string text)
        {
            if (layoutMode == CameraLayoutMode.Single && slot == primarySlot)
            {
                if (!isWebcamEnabled)
                    ShowDisabledScreen();
                else
                    ShowStatusScreen(text, Color.DarkGray);
                return;
            }
            if (slot.View == null || slot.View.IsDisposed)
                return;
            ClearSlotImage(slot);
            slot.Status.Text = text;
            slot.Status.Visible = true;
        }

        private void RecordCameraOperation(string message)
        {
            string entry = $"{DateTimeOffset.Now:O} {message}";
            lock (cameraOperationLogLock)
            {
                if (cameraOperationLog.Count == 64)
                    cameraOperationLog.Dequeue();
                cameraOperationLog.Enqueue(entry);
            }
        }

        private string GetCameraOperationLog()
        {
            lock (cameraOperationLogLock)
                return string.Join("\r\n", cameraOperationLog);
        }

        private static void ClearSlotImage(CameraSlot slot)
        {
            if (slot.View == null || slot.View.IsDisposed)
                return;
            Image old = slot.View.BackgroundImage;
            slot.View.BackgroundImage = null;
            if (old != null) ReleaseDisplayedFrame(slot, old);
        }

        private void EnableDualViewer()
        {
            if (isWebcamEnabled)
                return;
            isWebcamEnabled = true;
            UpdateWindowTitle(primarySlot.DeviceName);
            UpdateTrayMenu();
            SaveSettings();
            _ = StartDualViewerAsync();
        }

        private void DisableDualViewer()
        {
            if (!isWebcamEnabled)
                return;
            isWebcamEnabled = false;
            StopSlot(primarySlot);
            StopSlot(secondarySlot);
            frameTimer.Stop();
            ShowSlotStatus(primarySlot, "Camera disabled");
            ShowSlotStatus(secondarySlot, "Camera disabled");
            UpdateWindowTitle(primarySlot.DeviceName);
            UpdateTrayMenu();
            SaveSettings();
        }

        private async Task RefreshDualViewerAsync()
        {
            try
            {
                trayContextMenu.Enabled = false;
                InvalidateVideoFormatCache();
                availableWebcams = await Task.Run(GetWebcamNames);
                if (isDisposing || IsDisposed)
                    return;
                trayContextMenu.Enabled = true;
                failedWebcamIndices.Clear();
                if (isDisposing || layoutMode == CameraLayoutMode.Single)
                    return;
                currentDeviceIndex = FindDeviceIndex(primarySlot.DeviceId, primarySlot.DeviceName);
                UpdateTrayMenu();
                await Task.WhenAll(RestartSlotAsync(primarySlot), RestartSlotAsync(secondarySlot));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error refreshing cameras: {ex}");
                if (!isDisposing)
                    MessageBox.Show($"Error refreshing cameras: {ex.Message}", "Camera Error",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (!isDisposing) trayContextMenu.Enabled = true;
            }
        }

        private void ShowDualDiagnostics()
        {
            string Describe(CameraSlot slot)
            {
                string state = slot.Session?.State.ToString() ??
                    (slot.Stopping.IsCompleted ? "Stopped" : "Stopping (native operation may be blocked)");
                string error = slot.Session?.Error;
                Size resolution = slot.Session?.Resolution ?? slot.PreferredResolution;
                return $"{slot.DeviceName ?? "(not selected)"}\r\n" +
                    $"  State: {state}\r\n  Resolution: {resolution.Width}x{resolution.Height}\r\n" +
                    (slot.Session == null ? "" :
                        $"  Requested backend: {slot.Session.BackendName}\r\n" +
                        $"  Source FPS requested/accepted/reported/read: {captureFrameRate:F0}/{slot.Session.FrameRateRequestAccepted}/" +
                        $"{(slot.Session.FramesPerSecond > 0 ? slot.Session.FramesPerSecond.ToString("F1") : "unknown")}/{slot.Session.MeasuredFramesPerSecond:F1}\r\n" +
                        DescribePreviewDiagnostics(slot) +
                        $"  Frames captured/taken/presented/replaced: {slot.Session.FramesCaptured}/{slot.Session.FramesTaken}/{slot.Session.FramesPresented}/{slot.Session.FramesReplaced}\r\n" +
                        $"  Last capture+conversion: {slot.Session.LastReadMilliseconds:F1} ms\r\n" +
                        $"  Last frame age: {slot.Session.TimeSinceLastFrame.TotalMilliseconds:F0} ms\r\n") +
                    (string.IsNullOrEmpty(error) ? "" : $"  Error: {error}\r\n");
            }

            ShowDiagnosticsDialog("=== TWO-CAMERA DIAGNOSTICS ===\r\n\r\n" +
                $"Primary: {Describe(primarySlot)}\r\nSecondary: {Describe(secondarySlot)}\r\n" +
                $"Available cameras: {cameraDevices.Count}\r\nLayout: {layoutMode}\r\n" +
                $"Recent local camera operations:\r\n{GetCameraOperationLog()}\r\n\r\n" +
                $"OpenCV: {OpenCvSharp.Cv2.GetVersionString()}\r\nOS: {Environment.OSVersion}");
            var choice = MessageBox.Show("Show detailed formats for the primary camera? Select No for the secondary camera.",
                "Detailed Formats", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (choice == DialogResult.Cancel)
                return;
            CameraSlot selected = choice == DialogResult.Yes ? primarySlot : secondarySlot;
            int index = FindDeviceIndex(selected.DeviceId, selected.DeviceName);
            if (index >= 0)
                ShowDetailedVideoFormats(cameraDevices[index]);
            else
                MessageBox.Show("The selected camera is not available.", "Detailed Formats",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void DisposeDualViewer()
        {
            StopSlot(primarySlot);
            StopSlot(secondarySlot);
        }

        private void ApplyDualSettings(DualViewerSettings settings)
        {
            savedPrimaryDeviceId = settings.PrimaryDeviceId;
            secondarySlot.DeviceId = settings.SecondaryDeviceId;
            secondarySlot.DeviceName = settings.SecondaryName;
            secondarySlot.PreferredResolution = settings.SecondaryResolution;
            layoutMode = settings.Layout;
            lastDualLayout = settings.LastDualLayout;
            insetX = settings.InsetX;
            insetY = settings.InsetY;
            insetWidth = settings.InsetWidth;
        }
    }
}
