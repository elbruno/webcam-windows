using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using OpenCvSharp;
using OpenCvSharp.Extensions;
using DirectShowLib;
using Size = OpenCvSharp.Size;
using System.Text.Json;

namespace WebcamWindows
{
    // Structure for video format information
    [StructLayout(LayoutKind.Sequential)]
    public struct VideoFormat
    {
        public int Width;
        public int Height;
        public string PixelFormat;
        public double FrameRate;
        
        public override string ToString()
        {
            return $"{Width}x{Height} @ {FrameRate:F1}fps ({PixelFormat})";
        }
    }

    public partial class MainForm : Form
    {

        private static readonly string version = typeof(MainForm).Assembly.GetName().Version.ToString(2);
        private static readonly JsonSerializerOptions SettingsJsonOptions = new JsonSerializerOptions { WriteIndented = true };
        private readonly Font menuBaseFont = new Font("Segoe UI", 9F, FontStyle.Regular);
        private readonly Font menuBoldFont = new Font("Segoe UI", 9F, FontStyle.Bold);

        // Core components
        private int consecutiveReadFailures;
        private Timer frameTimer;
        private Timer clockTimer;
        
        // Webcam management
        private List<string> availableWebcams;
        private List<Size> supportedResolutions = new List<Size>();
        private Size currentResolution = new Size(640, 480);
        private int currentDeviceIndex = 0;
        private string currentWebcamName = "";
        private HashSet<int> failedWebcamIndices = new HashSet<int>();
        private string savedWebcamName = null;
        private int savedWidth = 0;
        private int savedHeight = 0;
        
        // Window state management
        private bool isWebcamEnabled = true;
        private bool isBorderless = false;
        private bool isFullScreen = false;
        private FormBorderStyle originalBorderStyle;
        private FormWindowState originalWindowState;
        private Rectangle originalBounds;
        
        // Application state
        private bool isDisposing = false;
        private bool minimizeToTrayEnabled = false;
        private bool isLoadingSettings;
        private readonly string settingsFilePath;


        public MainForm() : this(null)
        {
        }

        internal MainForm(string settingsFilePath)
        {
            this.settingsFilePath = settingsFilePath;
            InitializeComponent();
            cameraSessionFactory = (device, resolution, useFallback) => new CameraSession(
                device.CaptureIndex, resolution, device.UsesDirectShow ? VideoCaptureAPIs.DSHOW : VideoCaptureAPIs.ANY,
                useFallback, captureFrameRate);
            
            // Store original window properties
            this.originalBorderStyle = this.FormBorderStyle;
            this.originalWindowState = this.WindowState;
            this.originalBounds = this.Bounds;
            
            // Center the window on screen at startup
            this.StartPosition = FormStartPosition.CenterScreen;
            
            // Initialize timers
            InitializeTimers();
            InitializeFocusViewer();
            videoPanel.ContextMenuStrip = trayContextMenu;
            
            // Initialize webcams after form is created
            this.Load += MainForm_Load;
        }

        private void InitializeTimers()
        {
            // Frame processing timer (~30 FPS)
            frameTimer = new Timer();
            frameTimer.Interval = 33;
            frameTimer.Tick += FrameTimer_Tick;

            // Clock timer for window title updates
            clockTimer = new Timer();
            clockTimer.Interval = 500;
            clockTimer.Tick += ClockTimer_Tick;
            clockTimer.Start();
        }

        private async void MainForm_Load(object sender, EventArgs e)
        {
            LoadSettings();
            InitializeDualViewer();
            SetupTrayIcon();
            await InitializeWebcamAsync();
            viewerLoaded = true;
            UpdateVisibilitySuspension();
        }

        private async Task InitializeWebcamAsync()
        {
            try
            {
                this.Cursor = Cursors.WaitCursor;
                trayContextMenu.Enabled = false;
                ShowSwitchingScreen("INITIALIZING...");
                
                // Discover available webcams
                await Task.Run(() => {
                    availableWebcams = GetWebcamNames();
                });
                if (isDisposing || IsDisposed) return;
                trayContextMenu.Enabled = true;
                UpdateTrayMenu();
                
                if (availableWebcams.Count > 0)
                {
                    int deviceIndex = 0;
                    int savedIndex = FindDeviceIndex(savedPrimaryDeviceId, savedWebcamName);
                    if (savedIndex >= 0)
                    {
                        deviceIndex = savedIndex;
                    }
                    
                    if (layoutMode != CameraLayoutMode.Single)
                    {
                        currentDeviceIndex = savedIndex >= 0 ? savedIndex :
                            string.IsNullOrEmpty(savedPrimaryDeviceId) ? deviceIndex : -1;
                        currentWebcamName = currentDeviceIndex >= 0
                            ? availableWebcams[currentDeviceIndex] : savedWebcamName;
                        InitializeDualViewer();
                        await StartDualViewerAsync();
                    }
                    else if (savedIndex < 0 && !string.IsNullOrEmpty(savedPrimaryDeviceId))
                    {
                        currentDeviceIndex = -1;
                        currentWebcamName = savedWebcamName;
                        ShowStatusScreen("SELECTED CAMERA NOT FOUND", Color.DarkGray);
                        UpdateWindowTitle(currentWebcamName);
                        UpdateTrayMenu();
                    }
                    else if (isWebcamEnabled)
                    {
                        StartWebcam(deviceIndex);
                    }
                    else
                    {
                        currentDeviceIndex = deviceIndex;
                        currentWebcamName = availableWebcams[deviceIndex];
                        ShowDisabledScreen();
                        UpdateWindowTitle(currentWebcamName);
                    }
                }
                else
                {
                    if (layoutMode != CameraLayoutMode.Single)
                        await StartDualViewerAsync();
                    else
                        ShowDisabledScreen();
                    MessageBox.Show("No webcam devices found!\n\nTip: Try 'Refresh Webcams' from the context menu.", 
                                   "No Webcams", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error initializing webcam: {ex}");
                if (!isDisposing)
                {
                    ShowDisabledScreen();
                    MessageBox.Show($"Error initializing webcam: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally
            {
                if (!isDisposing) trayContextMenu.Enabled = true;
                if (!isDisposing) this.Cursor = Cursors.Default;
            }
        }

        // WEBCAM DISCOVERY AND MANAGEMENT
        private List<string> GetWebcamNames()
        {
            var webcams = new List<string>();
            DsDevice[] videoDevices = null;
            try
            {
                videoDevices = DsDevice.GetDevicesOfCat(FilterCategory.VideoInputDevice);
                var devices = new List<CameraDevice>();
                for (int i = 0; i < videoDevices.Length; i++)
                {
                    var device = videoDevices[i];
                    webcams.Add(device.Name);
                    devices.Add(new CameraDevice(device.Name, device.DevicePath, i));
                }
                cameraDevices = devices;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error getting webcam names with DirectShowLib: {ex.Message}");
                return DiscoverWebcamsFallback();
            }
            finally
            {
                if (videoDevices != null)
                    foreach (var device in videoDevices) device.Dispose();
            }
            return webcams;
        }

        private List<string> DiscoverWebcamsFallback()
        {
            var webcams = new List<string>();
            var devices = new List<CameraDevice>();
            
            for (int i = 0; i < 6; i++)
            {
                VideoCapture testCapture = null;
                IDisposable lease = null;
                string deviceId = $"opencv:{i}";
                try
                {
                    using var leaseTimeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5));
                    lease = cameraDeviceLeases.AcquireAsync(deviceId, leaseTimeout.Token)
                        .AsTask().GetAwaiter().GetResult();
                    testCapture = new VideoCapture(i);
                    if (testCapture.IsOpened())
                    {
                        webcams.Add($"Webcam {i}");
                        devices.Add(new CameraDevice($"Webcam {i}", deviceId, i, false));
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Webcam {i} test failed: {ex.Message}");
                    continue;
                }
                finally
                {
                    try { testCapture?.Release(); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Unable to release fallback camera {i}: {ex.Message}"); }
                    try { testCapture?.Dispose(); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Unable to dispose fallback camera {i}: {ex.Message}"); }
                    lease?.Dispose();
                }
            }
            
            cameraDevices = devices;
            return webcams;
        }

        // DIRECTSHOW RESOLUTION DETECTION
        private List<VideoFormat> GetSupportedVideoFormats(int deviceIndex)
        {
            var formats = new List<VideoFormat>();
            DsDevice[] videoDevices = null;
            
            try
            {
                videoDevices = DsDevice.GetDevicesOfCat(FilterCategory.VideoInputDevice);
                
                if (deviceIndex < 0 || deviceIndex >= videoDevices.Length)
                    return formats;
                
                var device = videoDevices[deviceIndex];
                
                IGraphBuilder graphBuilder = null;
                ICaptureGraphBuilder2 captureGraphBuilder = null;
                IBaseFilter sourceFilter = null;
                IPin outputPin = null;
                
                try
                {
                    graphBuilder = (IGraphBuilder)new FilterGraph();
                    captureGraphBuilder = (ICaptureGraphBuilder2)new CaptureGraphBuilder2();
                    
                    int hr = captureGraphBuilder.SetFiltergraph(graphBuilder);
                    DsError.ThrowExceptionForHR(hr);
                    
                    // Create the source filter
                    Guid iid = typeof(IBaseFilter).GUID;
                    object filterObject;
                    device.Mon.BindToObject(null, null, ref iid, out filterObject);
                    sourceFilter = (IBaseFilter)filterObject;
                    
                    hr = graphBuilder.AddFilter(sourceFilter, "Video Source");
                    DsError.ThrowExceptionForHR(hr);
                    
                    hr = captureGraphBuilder.FindPin(sourceFilter, PinDirection.Output, PinCategory.Capture, MediaType.Video, false, 0, out outputPin);
                    
                    if (hr != 0 || outputPin == null)
                    {
                        outputPin = DsFindPin.ByDirection(sourceFilter, PinDirection.Output, 0);
                    }
                    
                    if (outputPin != null)
                    {
                        IAMStreamConfig streamConfig = null;
                        bool ownsStreamConfigReference = false;
                        try
                        {
                            streamConfig = outputPin as IAMStreamConfig;
                            if (streamConfig == null)
                            {
                                IntPtr streamConfigPtr = IntPtr.Zero;
                                Guid streamConfigGuid = typeof(IAMStreamConfig).GUID;
                                IntPtr pinUnknown = Marshal.GetIUnknownForObject(outputPin);
                                try
                                {
                                    hr = Marshal.QueryInterface(pinUnknown, in streamConfigGuid, out streamConfigPtr);
                                }
                                finally
                                {
                                    Marshal.Release(pinUnknown);
                                }
                                if (hr == 0 && streamConfigPtr != IntPtr.Zero)
                                {
                                    try
                                    {
                                        streamConfig = (IAMStreamConfig)Marshal.GetObjectForIUnknown(streamConfigPtr);
                                        ownsStreamConfigReference = true;
                                    }
                                    finally
                                    {
                                        Marshal.Release(streamConfigPtr);
                                    }
                                }
                            }
                            
                            if (streamConfig != null)
                            {
                                int count, size;
                                hr = streamConfig.GetNumberOfCapabilities(out count, out size);
                                
                                if (hr == 0 && count >= 0 && count <= 1024 &&
                                    size >= Marshal.SizeOf(typeof(VideoStreamConfigCaps)) && size <= 64 * 1024)
                                {
                                    for (int i = 0; i < count; i++)
                                    {
                                        IntPtr capsPtr = IntPtr.Zero;
                                        AMMediaType mediaType = null;
                                        try
                                        {
                                            capsPtr = Marshal.AllocHGlobal(size);
                                            hr = streamConfig.GetStreamCaps(i, out mediaType, capsPtr);
                                            if (hr == 0 && mediaType != null && mediaType.majorType == MediaType.Video)
                                            {
                                                VideoFormat? format = TryReadVideoFormat(mediaType);
                                                if (format.HasValue)
                                                    formats.Add(format.Value);
                                            }
                                        }
                                        catch (Exception ex)
                                        {
                                            System.Diagnostics.Debug.WriteLine($"Error processing capability {i}: {ex.Message}");
                                        }
                                        finally
                                        {
                                            if (mediaType != null)
                                                DsUtils.FreeAMMediaType(mediaType);
                                            if (capsPtr != IntPtr.Zero)
                                                Marshal.FreeHGlobal(capsPtr);
                                        }
                                    }
                                }
                            }
                        }
                        finally
                        {
                            if (ownsStreamConfigReference && streamConfig != null && Marshal.IsComObject(streamConfig))
                                Marshal.ReleaseComObject(streamConfig);
                        }
                    }
                }
                finally
                {
                    if (outputPin != null && Marshal.IsComObject(outputPin))
                        Marshal.ReleaseComObject(outputPin);
                    if (sourceFilter != null && Marshal.IsComObject(sourceFilter))
                        Marshal.ReleaseComObject(sourceFilter);
                    if (captureGraphBuilder != null && Marshal.IsComObject(captureGraphBuilder))
                        Marshal.ReleaseComObject(captureGraphBuilder);
                    if (graphBuilder != null && Marshal.IsComObject(graphBuilder))
                        Marshal.ReleaseComObject(graphBuilder);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"DirectShow enumeration error: {ex.Message}");
            }
            finally
            {
                if (videoDevices != null)
                    foreach (var device in videoDevices) device.Dispose();
            }
            
            return formats;
        }

        internal static VideoFormat? TryReadVideoFormat(AMMediaType mediaType)
        {
            if (mediaType.formatPtr == IntPtr.Zero || mediaType.formatSize <= 0)
                return null;

            BitmapInfoHeader bitmapHeader;
            long averageFrameTime;
            if (mediaType.formatType == DirectShowLib.FormatType.VideoInfo)
            {
                if (mediaType.formatSize < Marshal.SizeOf(typeof(VideoInfoHeader)))
                    return null;
                var videoInfo = Marshal.PtrToStructure<VideoInfoHeader>(mediaType.formatPtr);
                bitmapHeader = videoInfo.BmiHeader;
                averageFrameTime = videoInfo.AvgTimePerFrame;
            }
            else if (mediaType.formatType == DirectShowLib.FormatType.VideoInfo2)
            {
                if (mediaType.formatSize < Marshal.SizeOf(typeof(VideoInfoHeader2)))
                    return null;
                var videoInfo = Marshal.PtrToStructure<VideoInfoHeader2>(mediaType.formatPtr);
                bitmapHeader = videoInfo.BmiHeader;
                averageFrameTime = videoInfo.AvgTimePerFrame;
            }
            else
                return null;

            long height = Math.Abs((long)bitmapHeader.Height);
            if (bitmapHeader.Width <= 0 || height <= 0 ||
                bitmapHeader.Width > 16384 || height > 16384 ||
                (long)bitmapHeader.Width * height > 100_000_000)
                return null;

            return new VideoFormat
            {
                Width = bitmapHeader.Width,
                Height = (int)height,
                PixelFormat = GetPixelFormatName(mediaType.subType),
                FrameRate = averageFrameTime > 0 ? 10000000.0 / averageFrameTime : 0
            };
        }

        private static string GetPixelFormatName(Guid subType)
        {
            if (subType == MediaSubType.RGB24) return "RGB24";
            if (subType == MediaSubType.RGB32) return "RGB32";
            if (subType == MediaSubType.ARGB32) return "ARGB32";
            if (subType == MediaSubType.YUY2) return "YUY2";
            if (subType == MediaSubType.UYVY) return "UYVY";
            if (subType == MediaSubType.MJPG) return "MJPEG";
            if (subType == MediaSubType.I420) return "I420";
            if (subType == MediaSubType.YV12) return "YV12";
            if (subType == MediaSubType.NV12) return "NV12";
            
            try
            {
                byte[] bytes = subType.ToByteArray();
                return System.Text.Encoding.ASCII.GetString(bytes, 0, 4);
            }
            catch
            {
                return "Unknown";
            }
        }

        // WEBCAM CONTROL
        private bool StartWebcam(int deviceIndex)
        {
            if (isDisposing || deviceIndex < 0 || deviceIndex >= cameraDevices.Count)
                return false;

            currentDeviceIndex = deviceIndex;
            CameraDevice device = cameraDevices[deviceIndex];
            primarySlot.DeviceId = device.Id;
            primarySlot.DeviceName = device.Name;
            primarySlot.PreferredResolution = savedWidth > 0 && savedHeight > 0
                ? new System.Drawing.Size(savedWidth, savedHeight)
                : new System.Drawing.Size(currentResolution.Width, currentResolution.Height);
            currentWebcamName = device.Name;
            failedWebcamIndices.Remove(deviceIndex);
            consecutiveReadFailures = 0;
            supportedResolutions.Clear();
            ShowSwitchingScreen("STARTING CAMERA...");
            UpdateWindowTitle(device.Name);
            if (!visibilitySuspended) frameTimer.Start();
            _ = RestartSlotAsync(primarySlot);
            SaveSettings();
            return true;
        }

        private void StopWebcam()
        {
            frameTimer?.Stop();
            StopSlot(primarySlot);
            if (!isDisposing)
                ClearVideoPanel();
        }

        // VIDEO DISPLAY
        private void FrameTimer_Tick(object sender, EventArgs e)
        {
            if (layoutMode != CameraLayoutMode.Single)
            {
                RenderDualViewer();
                return;
            }
            if (isDisposing || !isWebcamEnabled || visibilitySuspended)
                return;

            RenderSlot(primarySlot);
        }

        private void HandleSingleCameraReadResult(bool receivedFrame)
        {
            if (receivedFrame)
                consecutiveReadFailures = 0;
            else if (++consecutiveReadFailures >= 3)
            {
                string cameraName = currentWebcamName;
                StopWebcam();
                currentWebcamName = cameraName;
                failedWebcamIndices.Add(currentDeviceIndex);
                UpdateWindowTitle(cameraName);
                UpdateTrayMenu();
                ShowStatusScreen("CAMERA STOPPED DELIVERING FRAMES\nCheck camera permissions and connections.\nClose other apps using the camera.\nUse Refresh Webcams to retry.", Color.DarkRed);
            }
        }

        private void ClearVideoPanel()
        {
            try
            {
                if (videoPanel != null && !videoPanel.IsDisposed)
                {
                    var oldImage = videoPanel.BackgroundImage;
                    videoPanel.BackgroundImage = null;
                    ReleaseDisplayedFrame(primarySlot, oldImage);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error clearing video panel: {ex.Message}");
            }
        }

        private void MainForm_Resize(object sender, EventArgs e)
        {
            if (isDisposing) return;
            
            if (this.WindowState == FormWindowState.Minimized)
            {
                this.Hide();
                trayIcon.Visible = true;
                trayIcon.ShowBalloonTip(2000, "Webcam Viewer", "Application minimized to tray", ToolTipIcon.Info);
            }
            UpdateVisibilitySuspension();
        }

        // WINDOW TITLE AND STATUS
        private void ClockTimer_Tick(object sender, EventArgs e)
        {
            UpdateWindowTitle(currentWebcamName);
        }

        private void UpdateWindowTitle(string webcamName)
        {
            if (isDisposing) return;
            
            try
            {
                currentWebcamName = webcamName;
                string baseTitle = string.IsNullOrEmpty(webcamName) ? "Webcam Viewer" : $"Webcam Viewer - {webcamName}";
                string status = isWebcamEnabled ? string.Empty : " [DISABLED]";
                string clock = DateTime.Now.ToString("[HH:mm:ss] ");
                
                this.Text = $"{clock}{baseTitle}{status} v{version}";
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error updating window title: {ex.Message}");
            }
        }

        private void ShowDisabledScreen()
        {
            ShowStatusScreen("WEBCAM DISABLED", Color.DarkGray);
        }

        private void ShowSwitchingScreen(string message = "SWITCHING WEBCAM...")
        {
            ShowStatusScreen(message, Color.Navy);
        }

        private void ShowStatusScreen(string message, Color backgroundColor)
        {
            if (isDisposing) return;
            
            try
            {
                if (videoPanel.InvokeRequired)
                {
                    videoPanel.BeginInvoke(new Action(() => ShowStatusScreen(message, backgroundColor)));
                    return;
                }

                if (videoPanel != null && !videoPanel.IsDisposed)
                {
                    var oldImage = videoPanel.BackgroundImage;
                    
                    int width = Math.Max(videoPanel.Width, 1);
                    int height = Math.Max(videoPanel.Height, 1);
                    
                    Bitmap statusImage = new Bitmap(width, height);
                    using (Graphics g = Graphics.FromImage(statusImage))
                    {
                        using (SolidBrush brush = new SolidBrush(backgroundColor))
                        {
                            g.FillRectangle(brush, 0, 0, width, height);
                        }
                        
                        using (SolidBrush textBrush = new SolidBrush(Color.White))
                        using (Font font = new Font("Arial", 20, FontStyle.Bold))
                        {
                            SizeF textSize = g.MeasureString(message, font);
                            PointF textLocation = new PointF(
                                (width - textSize.Width) / 2,
                                (height - textSize.Height) / 2
                            );
                            g.DrawString(message, font, textBrush, textLocation);
                        }
                    }
                    
                    videoPanel.BackgroundImage = statusImage;
                    videoPanel.BackgroundImageLayout = ImageLayout.Center;
                    
                    ReleaseDisplayedFrame(primarySlot, oldImage);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error showing status screen: {ex.Message}");
            }
        }

        private void ClearDisabledScreen()
        {
            if (isDisposing) return;
            
            try
            {
                if (videoPanel.InvokeRequired)
                {
                    videoPanel.BeginInvoke(new Action(ClearDisabledScreen));
                    return;
                }

                if (videoPanel != null && !videoPanel.IsDisposed)
                {
                    var oldImage = videoPanel.BackgroundImage;
                    videoPanel.BackgroundImage = null;
                    ReleaseDisplayedFrame(primarySlot, oldImage);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error clearing disabled screen: {ex.Message}");
            }
        }

        // WEBCAM STATE MANAGEMENT
        private void EnableWebcam()
        {
            if (isDisposing) return;
            if (layoutMode != CameraLayoutMode.Single)
            {
                EnableDualViewer();
                return;
            }
            if (!isWebcamEnabled)
            {
                isWebcamEnabled = true;
                UpdateWindowTitle(currentWebcamName);
                
                ClearDisabledScreen();
                
                if (availableWebcams != null && currentDeviceIndex >= 0 && currentDeviceIndex < availableWebcams.Count)
                {
                    try
                    {
                        StartWebcam(currentDeviceIndex);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Error starting webcam: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        isWebcamEnabled = false;
                        ShowDisabledScreen();
                        UpdateWindowTitle(currentWebcamName);
                    }
                }
                
                UpdateTrayMenu();
                SaveSettings();
            }
        }

        private void DisableWebcam()
        {
            if (isDisposing) return;
            if (layoutMode != CameraLayoutMode.Single)
            {
                DisableDualViewer();
                return;
            }
            
            if (isWebcamEnabled)
            {
                isWebcamEnabled = false;
                string webcamName = currentWebcamName;
                StopWebcam();
                currentWebcamName = webcamName;
                UpdateWindowTitle(currentWebcamName);
                ShowDisabledScreen();
                UpdateTrayMenu();
                SaveSettings();
            }
        }

        // TRAY ICON AND MENU
        private void SetupTrayIcon()
        {
            UpdateTrayMenu();
        }

        private void UpdateTrayMenu()
        {
            if (isDisposing) return;
            
            try
            {
                while (trayContextMenu.Items.Count > 0)
                    trayContextMenu.Items[0].Dispose();
                
                trayContextMenu.ImageScalingSize = new System.Drawing.Size(16, 16);
                trayContextMenu.Font = menuBaseFont;

                // Webcam selection submenu
                ToolStripMenuItem webcamMenu = new ToolStripMenuItem("Select Webcam");
                webcamMenu.Font = menuBaseFont;
                
                if (availableWebcams != null && availableWebcams.Count > 0)
                {
                    for (int i = 0; i < availableWebcams.Count; i++)
                    {
                        ToolStripMenuItem webcamItem = new ToolStripMenuItem();
                        
                        bool isCurrentWebcam = (i == currentDeviceIndex && primarySlot.Session != null && !isDisposing);
                        bool isFailed = failedWebcamIndices.Contains(i);
                        
                        string webcamName = availableWebcams[i];
                        
                        if (isFailed)
                        {
                            webcamName += " [ERROR]";
                        }
                        
                        if (isCurrentWebcam)
                        {
                            webcamItem.Text = "✓ " + webcamName;
                            webcamItem.Font = menuBoldFont;
                        }
                        else
                        {
                            webcamItem.Text = "    " + webcamName;
                            webcamItem.Font = menuBaseFont;
                        }
                        
                        if (isFailed)
                        {
                            webcamItem.ForeColor = Color.Gray;
                        }
                        
                        int index = i;
                        webcamItem.Click += (s, e) => WebcamMenuItem_Click(index);
                        webcamMenu.DropDownItems.Add(webcamItem);
                    }
                }
                else
                {
                    ToolStripMenuItem noWebcamItem = new ToolStripMenuItem("No webcams found");
                    noWebcamItem.Enabled = false;
                    noWebcamItem.Font = menuBaseFont;
                    webcamMenu.DropDownItems.Add(noWebcamItem);
                }
                
                if (layoutMode == CameraLayoutMode.Single)
                    trayContextMenu.Items.Add(webcamMenu);

                // Resolution submenu
                ToolStripMenuItem resolutionMenu = new ToolStripMenuItem("Resolution");
                resolutionMenu.Font = menuBaseFont;
                if (primarySlot.Session == null || primarySlot.Session.State != CameraSessionState.Running || !isWebcamEnabled)
                {
                    resolutionMenu.Enabled = false;
                }
                else
                {
                    AddResolutionsToMenu(resolutionMenu);
                }
                if (layoutMode == CameraLayoutMode.Single)
                    trayContextMenu.Items.Add(resolutionMenu);
                AddDualViewerMenus();
                
                // Refresh webcams
                ToolStripMenuItem refreshItem = new ToolStripMenuItem("Refresh Webcams");
                refreshItem.Font = menuBaseFont;
                refreshItem.Click += RefreshMenuItem_Click;
                trayContextMenu.Items.Add(refreshItem);

                trayContextMenu.Items.Add(new ToolStripSeparator());

                // Enable/Disable webcam
                ToolStripMenuItem enableDisableItem = new ToolStripMenuItem(isWebcamEnabled ? "Disable Webcam" : "Enable Webcam");
                enableDisableItem.Font = menuBaseFont;
                enableDisableItem.Click += EnableDisableMenuItem_Click;
                trayContextMenu.Items.Add(enableDisableItem);

                ToolStripMenuItem backgroundMenu = new ToolStripMenuItem("Background Color");
                ToolStripMenuItem blackBackgroundItem = new ToolStripMenuItem("Black") { Checked = videoPanel.BackColor.ToArgb() == Color.Black.ToArgb() };
                blackBackgroundItem.Click += (s, e) => SetBackgroundColor(Color.Black);
                backgroundMenu.DropDownItems.Add(blackBackgroundItem);
                ToolStripMenuItem whiteBackgroundItem = new ToolStripMenuItem("White") { Checked = videoPanel.BackColor.ToArgb() == Color.White.ToArgb() };
                whiteBackgroundItem.Click += (s, e) => SetBackgroundColor(Color.White);
                backgroundMenu.DropDownItems.Add(whiteBackgroundItem);
                ToolStripMenuItem customBackgroundItem = new ToolStripMenuItem("Custom...");
                customBackgroundItem.Click += (s, e) =>
                {
                    using (var dialog = new ColorDialog { Color = videoPanel.BackColor, FullOpen = true })
                    {
                        if (dialog.ShowDialog(this) == DialogResult.OK)
                        {
                            SetBackgroundColor(dialog.Color);
                        }
                    }
                };
                backgroundMenu.DropDownItems.Add(customBackgroundItem);
                trayContextMenu.Items.Add(backgroundMenu);

                // Full Screen
                ToolStripMenuItem fullScreenItem = new ToolStripMenuItem();
                if (isFullScreen)
                {
                    fullScreenItem.Text = "✓ Full Screen";
                    fullScreenItem.Font = menuBoldFont;
                }
                else
                {
                    fullScreenItem.Text = "    Full Screen";
                    fullScreenItem.Font = menuBaseFont;
                }
                fullScreenItem.Click += FullScreenMenuItem_Click;
                trayContextMenu.Items.Add(fullScreenItem);
                
                // Always on top
                ToolStripMenuItem alwaysOnTopItem = new ToolStripMenuItem();
                if (this.TopMost)
                {
                    alwaysOnTopItem.Text = "✓ Always on Top";
                    alwaysOnTopItem.Font = menuBoldFont;
                }
                else
                {
                    alwaysOnTopItem.Text = "    Always on Top";
                    alwaysOnTopItem.Font = menuBaseFont;
                }
                alwaysOnTopItem.Click += AlwaysOnTopMenuItem_Click;
                trayContextMenu.Items.Add(alwaysOnTopItem);

                // Minimize to tray
                ToolStripMenuItem minimizeToTrayItem = new ToolStripMenuItem();
                if (minimizeToTrayEnabled)
                {
                    minimizeToTrayItem.Text = "✓ Minimize to Tray";
                    minimizeToTrayItem.Font = menuBoldFont;
                }
                else
                {
                    minimizeToTrayItem.Text = "    Minimize to tray";
                    minimizeToTrayItem.Font = menuBaseFont;
                }
                minimizeToTrayItem.Click += MinimizeToTrayMenuItem_Click;
                trayContextMenu.Items.Add(minimizeToTrayItem);

                trayContextMenu.Items.Add(new ToolStripSeparator());

                // Diagnostics
                ToolStripMenuItem diagnosticsItem = new ToolStripMenuItem("Webcam Diagnostics");
                diagnosticsItem.Font = menuBaseFont;
                diagnosticsItem.Click += DiagnosticsMenuItem_Click;
                trayContextMenu.Items.Add(diagnosticsItem);

                trayContextMenu.Items.Add(new ToolStripSeparator());

                // Exit
                ToolStripMenuItem exitItem = new ToolStripMenuItem("Exit");
                exitItem.Font = menuBaseFont;
                exitItem.Click += ExitMenuItem_Click;
                trayContextMenu.Items.Add(exitItem);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error updating tray menu: {ex.Message}");
            }
        }

        private void SetBackgroundColor(Color color)
        {
            videoPanel.BackColor = color;
            SetDualBackgroundColor(color);
            SaveSettings();
            UpdateTrayMenu();
        }

        private void AddResolutionsToMenu(ToolStripMenuItem parentMenu)
        {
            while (parentMenu.DropDownItems.Count > 0)
                parentMenu.DropDownItems[0].Dispose();
            
            if (primarySlot.Session == null || primarySlot.Session.State != CameraSessionState.Running || !isWebcamEnabled)
            {
                ToolStripMenuItem disabledItem = new ToolStripMenuItem("Webcam not active");
                disabledItem.Enabled = false;
                disabledItem.Font = menuBaseFont;
                parentMenu.DropDownItems.Add(disabledItem);
                return;
            }
            
            if (supportedResolutions.Count == 0)
            {
                ToolStripMenuItem noResItem = new ToolStripMenuItem("No resolutions detected");
                noResItem.Enabled = false;
                noResItem.Font = menuBaseFont;
                parentMenu.DropDownItems.Add(noResItem);
                return;
            }
            
            Size current = primarySlot.Session.Resolution.Width > 0
                ? new Size(primarySlot.Session.Resolution.Width, primarySlot.Session.Resolution.Height)
                : currentResolution;
            int currentWidth = current.Width;
            int currentHeight = current.Height;
            
            foreach (var res in supportedResolutions)
            {
                ToolStripMenuItem resItem = new ToolStripMenuItem();
                string resText = $"{res.Width}x{res.Height}";
                
                bool isCurrent = (Math.Abs(res.Width - currentWidth) <= 5 && 
                                 Math.Abs(res.Height - currentHeight) <= 5);
                
                if (isCurrent)
                {
                    resItem.Text = "✓ " + resText;
                    resItem.Font = menuBoldFont;
                }
                else
                {
                    resItem.Text = "    " + resText;
                    resItem.Font = menuBaseFont;
                }
                
                resItem.Tag = res;
                resItem.Click += ResolutionMenuItem_Click;
                parentMenu.DropDownItems.Add(resItem);
            }
            
            parentMenu.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem refreshResItem = new ToolStripMenuItem("Refresh Resolutions");
            refreshResItem.Font = menuBaseFont;
            refreshResItem.Click += RefreshResolutions_Click;
            parentMenu.DropDownItems.Add(refreshResItem);
        }

        // MENU EVENT HANDLERS
        private async void WebcamMenuItem_Click(int deviceIndex)
        {
            if (isDisposing) return;
            
            if (deviceIndex == currentDeviceIndex && primarySlot.Session != null && isWebcamEnabled)
            {
                return;
            }

            try
            {
                this.Cursor = Cursors.WaitCursor;
                ShowSwitchingScreen();
                
                if (isWebcamEnabled)
                {
                    isWebcamEnabled = false;
                    UpdateWindowTitle(currentWebcamName);
                }
                
                StopWebcam();
                
                await Task.Delay(300);
                if (isDisposing || IsDisposed || layoutMode != CameraLayoutMode.Single ||
                    deviceIndex < 0 || deviceIndex >= cameraDevices.Count) return;
                
                currentDeviceIndex = deviceIndex;
                if (!primarySlot.Stopping.IsCompleted)
                {
                    primarySlot.DeviceId = cameraDevices[deviceIndex].Id;
                    primarySlot.DeviceName = cameraDevices[deviceIndex].Name;
                    primarySlot.PreferredResolution = System.Drawing.Size.Empty;
                    currentWebcamName = primarySlot.DeviceName;
                }
                
                EnableWebcam();
                
                UpdateTrayMenu();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error switching webcam: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                DisableWebcam();
                UpdateTrayMenu();
            }
            finally
            {
                if (!isDisposing) this.Cursor = Cursors.Default;
            }
        }

        private async void RefreshMenuItem_Click(object sender, EventArgs e)
        {
            if (isDisposing) return;
            if (layoutMode != CameraLayoutMode.Single)
            {
                await RefreshDualViewerAsync();
                return;
            }
            
            try
            {
                this.Cursor = Cursors.WaitCursor;
                trayContextMenu.Enabled = false;
                ShowSwitchingScreen("REFRESHING...");
                string previousId = GetPrimaryDeviceId();
                string previousName = currentWebcamName;
                savedPrimaryDeviceId = previousId;
                InvalidateVideoFormatCache();
                
                bool wasEnabled = isWebcamEnabled;
                if (isWebcamEnabled)
                {
                    DisableWebcam();
                }
                StopWebcam();
                currentWebcamName = previousName;
                
                // Clear failed webcam list to allow retry
                failedWebcamIndices.Clear();
                System.Diagnostics.Debug.WriteLine("Cleared failed webcam list during refresh");
                
                await Task.Run(() => {
                    availableWebcams = GetWebcamNames();
                });
                if (isDisposing || IsDisposed) return;
                
                currentDeviceIndex = FindDeviceIndex(previousId, previousName);
                if (currentDeviceIndex < 0 && string.IsNullOrEmpty(previousId) &&
                    string.IsNullOrEmpty(previousName) && availableWebcams.Count > 0)
                    currentDeviceIndex = 0;
                
                if (wasEnabled && currentDeviceIndex >= 0)
                {
                    EnableWebcam();
                }
                else if (wasEnabled)
                {
                    ShowDisabledScreen();
                    MessageBox.Show("The selected camera was not found. Select a camera to continue.",
                        "Camera Not Found", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                
                UpdateTrayMenu();
                
                MessageBox.Show($"Found {availableWebcams.Count} webcam(s)\n\nFailed webcams have been re-enabled for retry.", 
                               "Webcam Refresh", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error refreshing webcams: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (!isDisposing) trayContextMenu.Enabled = true;
                if (!isDisposing) this.Cursor = Cursors.Default;
            }
        }

        private async void ResolutionMenuItem_Click(object sender, EventArgs e)
        {
            if (isDisposing || !(sender is ToolStripMenuItem menuItem)) return;
            
            if (menuItem.Tag is Size selectedRes)
            {
                await SetWebcamResolutionAsync(selectedRes.Width, selectedRes.Height);
            }
        }

        private async void RefreshResolutions_Click(object sender, EventArgs e)
        {
            if (isDisposing || primarySlot.Session == null || !isWebcamEnabled) return;
            
            try
            {
                this.Cursor = Cursors.WaitCursor;
                ShowSwitchingScreen("REFRESHING RESOLUTIONS...");
                InvalidateVideoFormatCache(GetPrimaryDeviceId());
                await RestartSlotAsync(primarySlot);
                UpdateTrayMenu();
                
                MessageBox.Show("Resolution modes were refreshed.",
                               "Resolution Refresh", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error refreshing resolutions: {ex.Message}", 
                               "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                this.Cursor = Cursors.Default;
                ClearDisabledScreen();
            }
        }

        private async Task SetWebcamResolutionAsync(int width, int height)
        {
            if (isDisposing || primarySlot.Session == null || !isWebcamEnabled) return;

            Size currentResolution = primarySlot.Session.Resolution.Width > 0
                ? new Size(primarySlot.Session.Resolution.Width, primarySlot.Session.Resolution.Height)
                : new Size(this.currentResolution.Width, this.currentResolution.Height);
            
            if (Math.Abs(currentResolution.Width - width) <= 5 && Math.Abs(currentResolution.Height - height) <= 5)
            {
                System.Diagnostics.Debug.WriteLine($"Resolution {width}x{height} is already active");
                return;
            }

            Size previousPreferred = primarySlot.PreferredResolution.Width > 0
                ? new Size(primarySlot.PreferredResolution.Width, primarySlot.PreferredResolution.Height)
                : currentResolution;
            primarySlot.PreferredResolution = new System.Drawing.Size(width, height);
            savedWidth = width;
            savedHeight = height;
            ShowSwitchingScreen($"CHANGING TO {width}x{height}...");
            await RestartSlotAsync(primarySlot);
            CameraSession updatedSession = primarySlot.Session;
            if (updatedSession != null &&
                await WaitForSessionStartAsync(updatedSession, TimeSpan.FromSeconds(10)))
            {
                if (updatedSession.State == CameraSessionState.Running)
                {
                    UpdateTrayMenu();
                    SaveSettings();
                    return;
                }
            }

            if (updatedSession == null || updatedSession.State == CameraSessionState.Failed)
            {
                primarySlot.PreferredResolution = new System.Drawing.Size(previousPreferred.Width, previousPreferred.Height);
                savedWidth = previousPreferred.Width;
                savedHeight = previousPreferred.Height;
                await RestartSlotAsync(primarySlot);
                MessageBox.Show("The requested resolution could not be started. The previous resolution will be restored if the camera remains available.",
                    "Resolution Change Failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                ShowStatusScreen("CAMERA START IS TAKING TOO LONG\nThe camera remains owned by its capture worker.", Color.DarkRed);
                MessageBox.Show("The camera has not confirmed the requested resolution. Its capture worker remains in control and the device will not be reopened until it releases the camera.",
                    "Camera Still Starting", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static async Task<bool> WaitForSessionStartAsync(CameraSession session, TimeSpan timeout)
        {
            long deadline = Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
            while (session.State == CameraSessionState.Starting &&
                Stopwatch.GetTimestamp() < deadline)
                await Task.Delay(50);
            return session.State != CameraSessionState.Starting;
        }

        internal static (Exception ChangeError, Exception RecoveryError) TryResolutionChange(Action change, Action recover)
        {
            try
            {
                change();
                return (null, null);
            }
            catch (Exception changeError)
            {
                try
                {
                    recover();
                    return (changeError, null);
                }
                catch (Exception recoveryError)
                {
                    return (changeError, recoveryError);
                }
            }
        }

        private void EnableDisableMenuItem_Click(object sender, EventArgs e)
        {
            if (isDisposing) return;
            
            if (isWebcamEnabled)
            {
                DisableWebcam();
            }
            else
            {
                EnableWebcam();
            }
        }

        private void FullScreenMenuItem_Click(object sender, EventArgs e)
        {
            if (isDisposing) return;
            ToggleFullScreen();
        }

        private void AlwaysOnTopMenuItem_Click(object sender, EventArgs e)
        {
            if (isDisposing) return;
            
            this.TopMost = !this.TopMost;
            UpdateTrayMenu();
            SaveSettings();
        }

        private void MinimizeToTrayMenuItem_Click(object sender, EventArgs e)
        {
            if (isDisposing) return;
            
            minimizeToTrayEnabled = !minimizeToTrayEnabled;
            UpdateTrayMenu();
            SaveSettings();
        }

        private void DiagnosticsMenuItem_Click(object sender, EventArgs e)
        {
            if (isDisposing) return;
            if (layoutMode != CameraLayoutMode.Single)
            {
                ShowDualDiagnostics();
                return;
            }
            
            try
            {
                string diagnostics = "=== WEBCAM DIAGNOSTICS (OpenCvSharp + DirectShow) ===\r\n\r\n";
                
                diagnostics += $"Available webcams: {availableWebcams?.Count ?? 0}\r\n";
                if (availableWebcams != null)
                {
                    for (int i = 0; i < availableWebcams.Count; i++)
                    {
                        string status = failedWebcamIndices.Contains(i) ? " [FAILED]" : "";
                        diagnostics += $"  {i}: {availableWebcams[i]}{status}\r\n";
                    }
                }
                
                diagnostics += $"\r\nFailed webcams: {failedWebcamIndices.Count}\r\n";
                if (failedWebcamIndices.Count > 0)
                {
                    diagnostics += $"Failed indices: [{string.Join(", ", failedWebcamIndices)}]\r\n";
                }
                
                diagnostics += $"\r\nCurrent webcam index: {currentDeviceIndex}\r\n";
                diagnostics += $"Webcam enabled: {isWebcamEnabled}\r\n";
                diagnostics += $"Current resolution: {currentResolution.Width}x{currentResolution.Height}\r\n";
                diagnostics += $"Supported resolutions: {supportedResolutions.Count}\r\n";
                
                CameraSession session = primarySlot.Session;
                if (session != null)
                {
                    System.Drawing.Size actual = session.Resolution;
                    diagnostics += $"Capture state: {session.State}\r\n";
                    diagnostics += $"Actual resolution: {actual.Width}x{actual.Height}\r\n";
                    diagnostics += $"Requested backend: {session.BackendName}\r\n";
                    diagnostics += $"Requested FPS: {captureFrameRate:F0}\r\n";
                    diagnostics += $"Driver accepted FPS request: {session.FrameRateRequestAccepted}\r\n";
                    diagnostics += $"Reported source FPS: {(session.FramesPerSecond > 0 ? session.FramesPerSecond.ToString("F1") : "unknown")}\r\n";
                    diagnostics += $"Measured captured FPS: {session.MeasuredFramesPerSecond:F1}\r\n";
                    diagnostics += DescribePreviewDiagnostics(primarySlot);
                    diagnostics += $"Frames captured/taken/presented/replaced: {session.FramesCaptured}/" +
                        $"{session.FramesTaken}/{session.FramesPresented}/{session.FramesReplaced}\r\n";
                    diagnostics += $"Last capture+conversion: {session.LastReadMilliseconds:F1} ms\r\n";
                    diagnostics += $"Last native read age: {session.TimeSinceLastFrame.TotalMilliseconds:F0} ms\r\n";
                    if (!string.IsNullOrEmpty(session.Error))
                        diagnostics += $"Capture error: {session.Error}\r\n";
                }
                else
                    diagnostics += $"Capture state: stopped; last known FPS target {captureFrameRate:F0}\r\n";

                diagnostics += $"\r\nRecent local camera operations:\r\n{GetCameraOperationLog()}\r\n";
                
                diagnostics += $"\r\nFrame timer running: {frameTimer?.Enabled ?? false}\r\n";
                diagnostics += $"Frame timer interval: {frameTimer?.Interval ?? 0}ms\r\n";
                diagnostics += $"Background color: {videoPanel.BackColor}\r\n";
                
                diagnostics += "\r\n=== SYSTEM INFO ===\r\n";
                diagnostics += $"OpenCV Version: {Cv2.GetVersionString()}\r\n";
                diagnostics += $"OS: {Environment.OSVersion}\r\n";
                diagnostics += $".NET Version: {Environment.Version}\r\n";
                
                diagnostics += "\r\n=== TROUBLESHOOTING TIPS ===\r\n";
                diagnostics += "• Close other apps using webcam (Zoom, Teams, etc.)\r\n";
                diagnostics += "• Try 'Refresh Webcams' to detect new devices\r\n";
                diagnostics += "• Update webcam drivers in Device Manager\r\n";
                diagnostics += "• Try different USB port\r\n";
                diagnostics += "• Check Windows Camera app works\r\n";
                diagnostics += "• Restart application if issues persist\r\n";
                
                ShowDiagnosticsDialog(diagnostics);
                
                var result = MessageBox.Show("Show detailed video format information for current webcam?", 
                                           "Detailed Formats", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (result == DialogResult.Yes && currentDeviceIndex >= 0)
                {
                    ShowDetailedVideoFormats(cameraDevices[currentDeviceIndex]);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error getting diagnostics: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ShowDetailedVideoFormats(CameraDevice device)
        {
            try
            {
                List<VideoFormat> formats = GetCachedVideoFormats(device.Id);
                if (formats == null)
                {
                    ShowDiagnosticsDialog("No cached video formats are available for this camera. " +
                        "Formats are queried during a coordinated camera start; select and start the camera first.");
                    return;
                }
                string info = $"=== DETAILED VIDEO FORMATS FOR WEBCAM {device.CaptureIndex} ===\r\n";
                info += $"Device: {device.Name}\r\n\r\n";
                
                if (formats.Count > 0)
                {
                    var grouped = formats.GroupBy(f => new { f.Width, f.Height })
                                        .OrderByDescending(g => g.Key.Width * g.Key.Height);
                    
                    foreach (var group in grouped)
                    {
                        info += $"{group.Key.Width}x{group.Key.Height}:\r\n";
                        foreach (var format in group.OrderByDescending(f => f.FrameRate))
                        {
                            info += $"  • {format.PixelFormat} @ {format.FrameRate:F1} fps\r\n";
                        }
                        info += "\r\n";
                    }
                }
                else
                {
                    info += "No formats detected via DirectShow\r\n";
                    info += "This may indicate:\r\n";
                    info += "• Webcam driver issues\r\n";
                    info += "• Webcam is in use by another application\r\n";
                    info += "• DirectShow compatibility problems\r\n";
                }
                
                ShowDiagnosticsDialog(info);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error getting detailed formats: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ShowDiagnosticsDialog(string diagnostics)
        {
            try
            {
                using Form diagForm = new Form()
                {
                    Text = "Webcam Diagnostics",
                    Size = new System.Drawing.Size(600, 700),
                    StartPosition = FormStartPosition.CenterParent,
                    FormBorderStyle = FormBorderStyle.Sizable,
                    MinimizeBox = false,
                    MaximizeBox = false
                };
                
                using Font diagnosticFont = new Font("Consolas", 9);
                TextBox textBox = new TextBox()
                {
                    Multiline = true,
                    ScrollBars = ScrollBars.Vertical,
                    ReadOnly = true,
                    Font = diagnosticFont,
                    Dock = DockStyle.Fill,
                    Text = diagnostics
                };
                
                Button closeBtn = new Button()
                {
                    Text = "Close",
                    DialogResult = DialogResult.OK,
                    Dock = DockStyle.Bottom,
                    Height = 35
                };
                
                diagForm.Controls.Add(textBox);
                diagForm.Controls.Add(closeBtn);
                diagForm.ShowDialog(this);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error showing diagnostics dialog: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ExitMenuItem_Click(object sender, EventArgs e)
        {
            Application.Exit();
        }

        // WINDOW MODE MANAGEMENT
        private void VideoPanel_DoubleClick(object sender, EventArgs e)
        {
            if (isFullScreen || selectingFocus || draggingFocus ||
                (layoutMode == CameraLayoutMode.Single && !ViewSettings(primarySlot).IsFullFrame)) return;
            ToggleWindowMode();
        }

        private void ToggleWindowMode()
        {
            if (isDisposing) return;
            
            if (isBorderless)
            {
                this.FormBorderStyle = FormBorderStyle.Sizable;
                this.MaximizeBox = true;
                this.MinimizeBox = false;
                this.WindowState = originalWindowState;
                this.Bounds = originalBounds;
                isBorderless = false;
            }
            else
            {
                originalBounds = this.Bounds;
                originalWindowState = this.WindowState;
                this.FormBorderStyle = FormBorderStyle.None;
                this.WindowState = FormWindowState.Normal;
                isBorderless = true;
            }
            SaveSettings();
        }

        private void ToggleFullScreen()
        {
            if (isFullScreen)
            {
                this.FormBorderStyle = originalBorderStyle;
                this.WindowState = originalWindowState;
                this.Bounds = originalBounds;
                isFullScreen = false;
            }
            else
            {
                originalBorderStyle = this.FormBorderStyle;
                originalWindowState = this.WindowState;
                originalBounds = this.Bounds;
                
                this.FormBorderStyle = FormBorderStyle.None;
                this.WindowState = FormWindowState.Maximized;
                isFullScreen = true;
            }
            UpdateTrayMenu();
            SaveSettings();
        }

        // WINDOW EVENT HANDLERS
        private void TrayIcon_DoubleClick(object sender, EventArgs e)
        {
            if (isDisposing) return;
            
            this.Show();
            this.WindowState = FormWindowState.Normal;
            this.Activate();
            UpdateVisibilitySuspension();
        }

        private void MainForm_MouseDown(object sender, MouseEventArgs e)
        {
            if (isDisposing) return;
            
            if (e.Button == MouseButtons.Right)
            {
                trayContextMenu.Show(this, e.Location);
            }
        }

        private void VideoPanel_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) videoPanel.Focus();
            if (isDisposing) return;
            
            if (e.Button != MouseButtons.Right)
                FocusMouseDown(primarySlot, videoPanel, e);
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                if (minimizeToTrayEnabled)
                {
                    e.Cancel = true;

                    this.Hide();
                    trayIcon.ShowBalloonTip(2000, "Webcam Viewer", "Application minimized to tray", ToolTipIcon.Info);
                }
                else
                {
                    DialogResult result = MessageBox.Show(
                        "Are you sure you want to exit the application?", 
                        "Confirm Exit", 
                        MessageBoxButtons.YesNo, 
                        MessageBoxIcon.Question
                    );
                    
                    if (result == DialogResult.Yes)
                    {
                        e.Cancel = false;
                    }
                    else
                    {
                        e.Cancel = true;
                    }
                }
            }
            else
            {
                isDisposing = true;
                StopWebcam();
                trayIcon.Visible = false;
            }
        }

        protected override void Dispose(bool disposing)
        {
            isDisposing = true;
            
            if (disposing)
            {
                try
                {
                    DisposeDualViewer();
                    StopWebcam();
                    frameTimer?.Stop();
                    frameTimer?.Dispose();
                    
                    clockTimer?.Stop();
                    clockTimer?.Dispose();
                    
                    if (videoPanel?.BackgroundImage != null)
                    {
                        ReleaseDisplayedFrame(primarySlot, videoPanel.BackgroundImage);
                        videoPanel.BackgroundImage = null;
                    }
                    
                    if (components != null)
                    {
                        components.Dispose();
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error during dispose: {ex.Message}");
                }
                menuBaseFont.Dispose();
                menuBoldFont.Dispose();
            }
            
            base.Dispose(disposing);
        }

        private void SaveSettings()
        {
            if (isDisposing || isLoadingSettings) return;
            try
            {
                var settings = new
                {
                    LastWebcamName = currentWebcamName,
                    ResolutionWidth = currentResolution.Width,
                    ResolutionHeight = currentResolution.Height,
                    IsWebcamEnabled = isWebcamEnabled,
                    IsFullScreen = isFullScreen,
                    TopMost = this.TopMost,
                    MinimizeToTrayEnabled = minimizeToTrayEnabled,
                    IsBorderless = isBorderless,
                    BackgroundColorArgb = videoPanel.BackColor.ToArgb(),
                    PrimaryDeviceId = GetPrimaryDeviceId(),
                    SecondaryDeviceId = secondarySlot.DeviceId,
                    SecondaryWebcamName = secondarySlot.DeviceName,
                    SecondaryResolutionWidth = secondarySlot.PreferredResolution.Width,
                    SecondaryResolutionHeight = secondarySlot.PreferredResolution.Height,
                    CameraLayout = layoutMode.ToString(),
                    LastDualLayout = lastDualLayout.ToString(),
                    InsetX = insetX,
                    InsetY = insetY,
                    InsetWidth = insetWidth,
                    CaptureFrameRate = captureFrameRate,
                    CameraViews = cameraViews
                };
                string configPath = settingsFilePath ?? (string.IsNullOrEmpty(Environment.ProcessPath)
                    ? System.IO.Path.Combine(AppContext.BaseDirectory, "WebcamWindows.json") 
                    : System.IO.Path.ChangeExtension(Environment.ProcessPath, ".json"));
                string json = JsonSerializer.Serialize(settings, SettingsJsonOptions);
                if (System.Text.Encoding.UTF8.GetByteCount(json) > 64 * 1024)
                    throw new InvalidDataException("The camera settings exceed the 64 KB safety limit.");
                string temporaryPath = configPath + $".{Guid.NewGuid():N}.tmp";
                try
                {
                    System.IO.File.WriteAllText(temporaryPath, json, System.Text.Encoding.UTF8);
                    System.IO.File.Move(temporaryPath, configPath, true);
                }
                finally
                {
                    if (System.IO.File.Exists(temporaryPath))
                        System.IO.File.Delete(temporaryPath);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save settings: {ex.Message}");
                if (!isDisposing && trayIcon != null && trayIcon.Visible)
                    trayIcon.ShowBalloonTip(4000, "Webcam Viewer settings",
                        $"Settings could not be saved: {ex.Message}", ToolTipIcon.Error);
            }
        }

        private void LoadSettings()
        {
            isLoadingSettings = true;
            try
            {
                string configPath = settingsFilePath ?? (string.IsNullOrEmpty(Environment.ProcessPath)
                    ? System.IO.Path.Combine(AppContext.BaseDirectory, "WebcamWindows.json") 
                    : System.IO.Path.ChangeExtension(Environment.ProcessPath, ".json"));
                
                if (System.IO.File.Exists(configPath))
                {
                    if (new System.IO.FileInfo(configPath).Length > 64 * 1024)
                        throw new InvalidDataException("The settings file exceeds the 64 KB safety limit.");

                    string json = System.IO.File.ReadAllText(configPath, System.Text.Encoding.UTF8);
                    using (var doc = JsonDocument.Parse(json))
                    {
                        var root = doc.RootElement;
                        if (root.ValueKind != JsonValueKind.Object)
                            throw new InvalidDataException("The settings document must contain a JSON object.");

                        string loadedName = GetStringSetting(root, "LastWebcamName");
                        int loadedWidth = GetIntSetting(root, "ResolutionWidth");
                        int loadedHeight = GetIntSetting(root, "ResolutionHeight");
                        ValidateResolution(loadedWidth, loadedHeight, "primary");
                        bool loadedEnabled = GetBoolSetting(root, "IsWebcamEnabled", true);
                        bool loadedFullScreen = GetBoolSetting(root, "IsFullScreen", false);
                        bool loadedTopMost = GetBoolSetting(root, "TopMost", false);
                        bool loadedMinimizeToTray = GetBoolSetting(root, "MinimizeToTrayEnabled", false);
                        bool loadedBorderless = GetBoolSetting(root, "IsBorderless", false);
                        double loadedFrameRate = GetDoubleSetting(root, "CaptureFrameRate", 30);
                        if (!double.IsFinite(loadedFrameRate) || loadedFrameRate < 1 || loadedFrameRate > 120)
                            throw new InvalidDataException("The saved frame rate must be between 1 and 120 FPS.");
                        DualViewerSettings dualSettings = DualViewerSettings.Read(root);
                        var loadedViews = CameraViewSettings.Read(root);

                        if (root.TryGetProperty("BackgroundColorArgb", out JsonElement backgroundProp) &&
                            backgroundProp.ValueKind == JsonValueKind.Number &&
                            backgroundProp.TryGetInt32(out int backgroundArgb))
                            videoPanel.BackColor = Color.FromArgb(backgroundArgb);

                        ApplyDualSettings(dualSettings);
                        savedWebcamName = loadedName;
                        savedWidth = loadedWidth;
                        savedHeight = loadedHeight;
                        if (savedWidth > 0 && savedHeight > 0)
                            currentResolution = new Size(savedWidth, savedHeight);
                        isWebcamEnabled = loadedEnabled;
                        captureFrameRate = loadedFrameRate;
                        cameraViews = loadedViews;
                        UpdatePreviewTimer();
                        if (loadedFullScreen != isFullScreen)
                            ToggleFullScreen();
                        TopMost = loadedTopMost;
                        minimizeToTrayEnabled = loadedMinimizeToTray;
                        if (loadedBorderless != isBorderless)
                            ToggleWindowMode();
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to load settings: {ex.Message}");
                if (!isDisposing)
                    MessageBox.Show($"Settings could not be loaded. Safe defaults will be used.\n\n{ex.Message}",
                        "Webcam Viewer Settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                isLoadingSettings = false;
            }
        }

        internal static string GetStringSetting(JsonElement root, string name, string defaultValue = null)
        {
            if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
                return defaultValue;
            if (value.ValueKind != JsonValueKind.String)
                throw new InvalidDataException($"The '{name}' setting must be a string.");
            return value.GetString();
        }

        private static int GetIntSetting(JsonElement root, string name, int defaultValue = 0)
        {
            if (!root.TryGetProperty(name, out JsonElement value))
                return defaultValue;
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int result))
                throw new InvalidDataException($"The '{name}' setting must be an integer.");
            return result;
        }

        private static bool GetBoolSetting(JsonElement root, string name, bool defaultValue)
        {
            if (!root.TryGetProperty(name, out JsonElement value))
                return defaultValue;
            if (value.ValueKind != JsonValueKind.True && value.ValueKind != JsonValueKind.False)
                throw new InvalidDataException($"The '{name}' setting must be a boolean.");
            return value.GetBoolean();
        }

        private static double GetDoubleSetting(JsonElement root, string name, double defaultValue)
        {
            if (!root.TryGetProperty(name, out JsonElement value))
                return defaultValue;
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double result))
                throw new InvalidDataException($"The '{name}' setting must be a number.");
            return result;
        }

        private static void ValidateResolution(int width, int height, string setting)
        {
            if (width == 0 && height == 0)
                return;
            if (width <= 0 || height <= 0 || width > 16384 || height > 16384 ||
                (long)width * height > 100_000_000)
                throw new InvalidDataException($"The saved {setting} camera resolution is outside the supported safety limits.");
        }
    }
}