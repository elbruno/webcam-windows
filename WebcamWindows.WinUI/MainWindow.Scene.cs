using System.Text;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using WebcamWindows.Core;
using Windows.UI;

namespace WebcamWindows.WinUI;

// Layout of the cameras inside the window and the overlay drawn above them: status text, the FPS readout,
// banners and the editing handles. Layout works in device independent pixels so hit testing and drawing agree.
public sealed partial class MainWindow
{
    private sealed class Tile
    {
        public CameraSlot Slot = null!;
        public string Key = "";
        public bool Shown;
        public RectI Bounds;
        public RectI Image;
        public SizeI Picture;
        public CameraViewSettings View = new();

        public bool HasPicture => !Picture.IsEmpty;
    }

    private readonly Tile[] tiles = [new(), new()];
    private readonly Grid[] statusHosts = new Grid[2];
    private readonly TextBlock[] statusTexts = new TextBlock[2];
    private Border hud = null!;
    private TextBlock hudText = null!;
    private Grid noticeHost = null!;
    private TextBlock noticeText = null!;
    private Grid hintHost = null!;
    private TextBlock hintText = null!;
    private Rectangle selectionBox = null!;
    private Rectangle pipFrame = null!;
    private Rectangle pipGrip = null!;
    private DispatcherTimer? noticeTimer;
    private DispatcherTimer? hintTimer;
    private string? statusOverride;
    private bool pipHover;
    private bool shutDown;
    private uint lastBackground = 0xFF000000;

    private SizeI ClientSize => new((int)Math.Round(Root.ActualWidth), (int)Math.Round(Root.ActualHeight));

    private uint BackgroundArgb => (uint)settings.BackgroundColorArgb;

    private bool IsLightBackground
    {
        get
        {
            uint argb = BackgroundArgb;
            double luminance = 0.299 * ((argb >> 16) & 0xFF) + 0.587 * ((argb >> 8) & 0xFF) + 0.114 * (argb & 0xFF);
            return luminance > 140;
        }
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs args) => OnViewportChanged();

    private void OnViewportChanged()
    {
        ApplyViewport();
        RefreshScene();
    }

    private void ApplyViewport()
    {
        double scaleX = Surface.CompositionScaleX;
        double scaleY = Surface.CompositionScaleY;
        compositor.SetViewport((int)Math.Round(Surface.ActualWidth * scaleX), (int)Math.Round(Surface.ActualHeight * scaleY),
            scaleX, scaleY);
    }

    // Camera threads call this when a picture size changes. The scene is rebuilt once per burst.
    private void QueueSceneRefresh()
    {
        if (Interlocked.Exchange(ref sceneQueued, 1) == 1)
            return;
        ui.TryEnqueue(() =>
        {
            Volatile.Write(ref sceneQueued, 0);
            RefreshScene();
        });
    }

    private void RefreshScene()
    {
        if (!loaded || shutDown)
            return;

        SizeI client = ClientSize;
        bool dual = effectiveLayout != CameraLayoutMode.Single;
        for (int i = 0; i < tiles.Length; i++)
        {
            Tile tile = tiles[i];
            tile.Key = KeyFor(i);
            tile.Picture = slots[i].Mailbox.PictureSize;
            tile.View = settings.ViewFor(tile.Key);
            tile.Shown = i == 0 || dual;
        }

        DualArrangement arrangement = CameraLayout.Arrange(effectiveLayout, client, AspectOf(0), AspectOf(1),
            settings.InsetX, settings.InsetY, settings.InsetWidth);
        tiles[0].Bounds = arrangement.Primary;
        tiles[1].Bounds = dual ? arrangement.Secondary : RectI.Empty;

        var sceneTiles = new List<SceneTile>(2);
        foreach (Tile tile in tiles)
        {
            tile.Image = RectI.Empty;
            if (!tile.Shown || !tile.HasPicture || tile.Bounds.IsEmpty)
                continue;

            RectI fit = CameraLayout.Fit(tile.Bounds.Size, tile.View.VisibleAspect(tile.Picture));
            tile.Image = new RectI(tile.Bounds.X + fit.X, tile.Bounds.Y + fit.Y, fit.Width, fit.Height);
            RectI source = tile.View.SourceRectangle(tile.Picture);
            sceneTiles.Add(new SceneTile(tile.Slot.Mailbox, tile.Image,
                (float)source.Left / tile.Picture.Width, (float)source.Top / tile.Picture.Height,
                (float)source.Right / tile.Picture.Width, (float)source.Bottom / tile.Picture.Height));
        }

        uint background = BackgroundArgb;
        compositor.SetScene(new Scene(background, sceneTiles));
        if (background != lastBackground)
        {
            lastBackground = background;
            Root.Background = new SolidColorBrush(ToColor(background));
        }
        UpdateOverlay();
    }

    private double AspectOf(int index) => tiles[index].View.VisibleAspect(tiles[index].Picture);

    private static Color ToColor(uint argb) =>
        Color.FromArgb(0xFF, (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    private void BuildOverlay()
    {
        for (int i = 0; i < statusHosts.Length; i++)
        {
            statusTexts[i] = new TextBlock
            {
                FontSize = 18,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(24)
            };
            AutomationProperties.SetLiveSetting(statusTexts[i], AutomationLiveSetting.Polite);
            statusHosts[i] = new Grid { Visibility = Visibility.Collapsed, Children = { statusTexts[i] } };
            Overlay.Children.Add(statusHosts[i]);
        }

        hudText = new TextBlock
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Foreground = new SolidColorBrush(Colors.White),
            IsTextSelectionEnabled = false
        };
        hud = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 6, 8, 6),
            Visibility = Visibility.Collapsed,
            Child = hudText
        };
        Canvas.SetLeft(hud, 8);
        Canvas.SetTop(hud, 8);
        Overlay.Children.Add(hud);

        noticeHost = CreateBanner(out noticeText);
        hintHost = CreateBanner(out hintText);
        Overlay.Children.Add(noticeHost);
        Overlay.Children.Add(hintHost);

        selectionBox = new Rectangle
        {
            Stroke = new SolidColorBrush(Colors.White),
            StrokeThickness = 2,
            StrokeDashArray = [4, 3],
            Fill = new SolidColorBrush(Color.FromArgb(0x30, 0x40, 0xA0, 0xFF)),
            Visibility = Visibility.Collapsed
        };
        pipFrame = new Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF)),
            StrokeThickness = 2,
            Visibility = Visibility.Collapsed
        };
        pipGrip = new Rectangle
        {
            Width = 12,
            Height = 12,
            Fill = new SolidColorBrush(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF)),
            Visibility = Visibility.Collapsed
        };
        Overlay.Children.Add(pipFrame);
        Overlay.Children.Add(pipGrip);
        Overlay.Children.Add(selectionBox);
    }

    private static Grid CreateBanner(out TextBlock text)
    {
        text = new TextBlock { FontSize = 14, Foreground = new SolidColorBrush(Colors.White), TextWrapping = TextWrapping.Wrap };
        // A screen reader announces a message when it appears.
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        var pill = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x20, 0x20, 0x20)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 8, 14, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 720,
            Child = text
        };
        return new Grid { Visibility = Visibility.Collapsed, Children = { pill } };
    }

    private void UpdateOverlay()
    {
        SizeI client = ClientSize;
        Brush foreground = new SolidColorBrush(IsLightBackground ? Colors.Black : Colors.White);
        for (int i = 0; i < tiles.Length; i++)
        {
            Tile tile = tiles[i];
            bool show = tile.Shown && !tile.HasPicture && !tile.Bounds.IsEmpty;
            statusHosts[i].Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show)
                continue;
            Canvas.SetLeft(statusHosts[i], tile.Bounds.X);
            Canvas.SetTop(statusHosts[i], tile.Bounds.Y);
            statusHosts[i].Width = tile.Bounds.Width;
            statusHosts[i].Height = tile.Bounds.Height;
            statusTexts[i].Foreground = foreground;
            string text = i == 0 && statusOverride is not null ? statusOverride : StatusFor(i);
            if (statusTexts[i].Text != text)
                statusTexts[i].Text = text;
        }

        PlaceBanner(noticeHost, client, 56);
        PlaceBanner(hintHost, client, 108);

        Tile secondary = tiles[1];
        bool pip = effectiveLayout == CameraLayoutMode.PictureInPicture && secondary.HasPicture;
        bool editing = gesture is Gesture.PipMove or Gesture.PipResize;
        bool showFrame = pip && (pipHover || editing);
        pipFrame.Visibility = pipGrip.Visibility = showFrame ? Visibility.Visible : Visibility.Collapsed;
        if (showFrame)
        {
            pipFrame.Width = secondary.Bounds.Width;
            pipFrame.Height = secondary.Bounds.Height;
            Canvas.SetLeft(pipFrame, secondary.Bounds.X);
            Canvas.SetTop(pipFrame, secondary.Bounds.Y);
            Canvas.SetLeft(pipGrip, secondary.Bounds.Right - pipGrip.Width);
            Canvas.SetTop(pipGrip, secondary.Bounds.Bottom - pipGrip.Height);
        }

        bool selecting = gesture == Gesture.Select && !selection.IsEmpty;
        selectionBox.Visibility = selecting ? Visibility.Visible : Visibility.Collapsed;
        if (selecting)
        {
            selectionBox.Width = selection.Width;
            selectionBox.Height = selection.Height;
            Canvas.SetLeft(selectionBox, selection.X);
            Canvas.SetTop(selectionBox, selection.Y);
        }
        UpdateHud();
    }

    private static void PlaceBanner(Grid host, SizeI client, int fromBottom)
    {
        host.Width = Math.Max(0, client.Width);
        Canvas.SetLeft(host, 0);
        Canvas.SetTop(host, Math.Max(0, client.Height - fromBottom));
    }

    private string StatusFor(int index)
    {
        if (!platformStarted)
            return $"Media Foundation could not start.\n{platformError}";
        if (!settings.IsWebcamEnabled)
            return "Camera disabled\nRight-click and choose Enable camera.";

        string name = SourceName(index);
        CameraSlot slot = slots[index];
        switch (slot.Phase)
        {
            case SlotPhase.Failed:
                return $"{name}\n{slot.FailureText ?? "The camera stopped."}\nRight-click and choose Restart cameras.";
            case SlotPhase.WaitingForCamera:
                return $"Waiting for {name} to become available...";
            case SlotPhase.Opening:
                return $"Opening {name}...";
            case SlotPhase.Live:
                return $"Waiting for video from {name}...";
            case SlotPhase.Releasing:
                return $"Releasing {name}...";
            case SlotPhase.Finished:
                return "The video source ended.";
        }
        if (!devicesLoaded && options.Videos.Count == 0)
            return "Finding cameras...";
        if (!HasSource(index))
        {
            return index == 0
                ? "No camera found.\nConnect a camera. The list refreshes when this window is activated."
                : "No second camera available.";
        }
        return "Preparing...";
    }

    private void ShowStatusOnly(string text)
    {
        statusOverride = text;
        if (loaded)
            RefreshScene();
    }

    private void Notify(string text)
    {
        System.Diagnostics.Trace.TraceInformation(text);
        if (!loaded || shutDown)
            return;
        noticeText.Text = text;
        noticeHost.Visibility = Visibility.Visible;
        noticeTimer ??= CreateTimer(TimeSpan.FromSeconds(4), () => noticeHost.Visibility = Visibility.Collapsed);
        noticeTimer.Stop();
        noticeTimer.Start();
        PlaceBanner(noticeHost, ClientSize, 56);
    }

    private void ShowHint(string text)
    {
        if (!loaded || shutDown)
            return;
        hintText.Text = text;
        hintHost.Visibility = Visibility.Visible;
        hintTimer ??= CreateTimer(TimeSpan.FromSeconds(12), () => hintHost.Visibility = Visibility.Collapsed);
        hintTimer.Stop();
        hintTimer.Start();
        PlaceBanner(hintHost, ClientSize, 108);
    }

    private void DismissHint()
    {
        if (hintHost.Visibility == Visibility.Visible && !selectArmed)
            hintHost.Visibility = Visibility.Collapsed;
    }

    private static DispatcherTimer CreateTimer(TimeSpan interval, Action tick)
    {
        var timer = new DispatcherTimer { Interval = interval };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            tick();
        };
        return timer;
    }

    private void UpdateHud()
    {
        bool show = settings.ShowFps && loaded && !shutDown;
        hud.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
            return;

        long now = Clock.Ticks;
        var text = new StringBuilder();
        for (int i = 0; i < tiles.Length; i++)
        {
            Tile tile = tiles[i];
            if (!tile.Shown)
                continue;
            CameraSession? session = slots[i].Session;
            text.Append(i == 0 ? "A  " : "B  ");
            if (session is null || !tile.HasPicture)
            {
                text.AppendLine("no video");
                continue;
            }
            text.AppendLine($"{tile.Picture.Width}x{tile.Picture.Height} {FormatName(session.Output)}");
            text.AppendLine($"   camera {session.CaptureRate.Rate(now):0.0} fps | shown {slots[i].Mailbox.DisplayRate.Rate(now):0.0} fps");
        }
        text.Append($"window {compositor.PresentRate.Rate(now):0.0} fps | {compositor.Description}");
        string value = text.ToString();
        if (hudText.Text != value)
            hudText.Text = value;
    }

    private static string FormatName(PixelFormat? format) => format switch
    {
        PixelFormat.Bgra => "RGB32",
        PixelFormat.Nv12 => "NV12",
        PixelFormat.Yuy2 => "YUY2",
        _ => "unknown"
    };

    private void StoreView(string key, CameraViewSettings view)
    {
        view = view.Validate();
        bool isDefault = view.IsFullFrame && view.PreviewFrameRate == settings.CaptureFrameRate;
        if (isDefault)
        {
            settings.CameraViews.Remove(key);
            return;
        }
        settings.CameraViews[key] = view;
        while (settings.CameraViews.Count > CameraViewSettings.MaximumSavedViews)
        {
            string? stale = settings.CameraViews.Keys.FirstOrDefault(other => !tiles.Any(tile => tile.Key == other));
            if (stale is null)
                break;
            settings.CameraViews.Remove(stale);
        }
    }
}
