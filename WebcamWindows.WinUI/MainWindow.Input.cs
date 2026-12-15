using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using WebcamWindows.Core;
using WinRT.Interop;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace WebcamWindows.WinUI;

// Mouse and keyboard handling: wheel zoom, drag to pan, select a focus area, move and resize the inset,
// and the keyboard shortcuts. Gestures capture the pointer and always restore their state when cancelled.
public sealed partial class MainWindow
{
    private const double WheelZoomBase = 1.15;
    private const double KeyboardZoomStep = 1.15;
    private const double ArrowPanStep = 0.05;

    private enum Gesture
    {
        None,
        Pan,
        Select,
        PipMove,
        PipResize
    }

    private Gesture gesture;
    private InputSystemCursorShape cursorShape = InputSystemCursorShape.Arrow;
    private int gestureTile;
    private PointI gestureStart;
    private PointI? lastPointer;
    private CameraViewSettings gestureStartView = new();
    private RectI gestureStartBounds;
    private RectI selection;
    private bool selectArmed;
    private int selectTile;
    private int gesturesBegun;
    private int gesturesCommitted;
    private int gesturesCancelled;

    private static PointI ToPoint(Point point) => new((int)Math.Round(point.X), (int)Math.Round(point.Y));

    // The inset is drawn above the main picture, so it is tested first.
    private int HitTile(PointI point)
    {
        for (int i = tiles.Length - 1; i >= 0; i--)
        {
            if (tiles[i].Shown && tiles[i].Bounds.Contains(point))
                return i;
        }
        return -1;
    }

    private int KeyboardTile()
    {
        if (lastPointer is { } point && HitTile(point) is var index and >= 0)
            return index;
        return 0;
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        DismissHint();
        PointerPoint point = e.GetCurrentPoint(Root);
        if (!point.Properties.IsLeftButtonPressed || gesture != Gesture.None)
            return;

        PointI p = ToPoint(point.Position);
        lastPointer = p;
        int index = Math.Max(0, HitTile(p));
        Tile tile = tiles[index];

        if (selectArmed || IsDown(VirtualKey.Shift))
        {
            if (!tile.HasPicture || (selectArmed && index != selectTile))
                return;
            BeginGesture(Gesture.Select, index, ClampTo(tile.Image, p), e);
            selection = new RectI(gestureStart.X, gestureStart.Y, 0, 0);
            return;
        }

        if (index == 1 && effectiveLayout == CameraLayoutMode.PictureInPicture)
        {
            Gesture next = PipRegionAt(tile, p) switch
            {
                PipRegion.Resize => Gesture.PipResize,
                PipRegion.Move => Gesture.PipMove,
                PipRegion.Content => Gesture.Pan,
                _ => Gesture.None
            };
            if (next != Gesture.None)
                BeginGesture(next, index, p, e);
            return;
        }

        if (tile.HasPicture && !tile.View.IsFullFrame && tile.Image.Contains(p))
            BeginGesture(Gesture.Pan, index, p, e);
        else if (settings.IsBorderless && !settings.IsFullScreen)
            BeginWindowDrag();
    }

    private void BeginGesture(Gesture kind, int index, PointI start, PointerRoutedEventArgs e)
    {
        gesturesBegun++;
        gesture = kind;
        gestureTile = index;
        gestureStart = start;
        gestureStartView = tiles[index].View;
        gestureStartBounds = tiles[index].Bounds;
        Root.CapturePointer(e.Pointer);
        UpdateCursor();
        e.Handled = true;
    }

    private PipRegion PipRegionAt(Tile tile, PointI point) => PictureInPicture.HitTest(
        tile.Bounds.Size, new PointI(point.X - tile.Bounds.X, point.Y - tile.Bounds.Y), tile.HasPicture && !tile.View.IsFullFrame);

    private InputSystemCursorShape DesiredCursor()
    {
        switch (gesture)
        {
            case Gesture.Pan:
                return InputSystemCursorShape.Hand;
            case Gesture.Select:
                return InputSystemCursorShape.Cross;
            case Gesture.PipMove:
                return InputSystemCursorShape.SizeAll;
            case Gesture.PipResize:
                return InputSystemCursorShape.SizeNorthwestSoutheast;
        }

        if (lastPointer is not { } p)
            return InputSystemCursorShape.Arrow;
        int index = HitTile(p);
        if (index < 0)
            return InputSystemCursorShape.Arrow;
        Tile tile = tiles[index];
        if (tile.HasPicture && (selectArmed ? index == selectTile : IsDown(VirtualKey.Shift)))
            return InputSystemCursorShape.Cross;
        if (index == 1 && effectiveLayout == CameraLayoutMode.PictureInPicture)
        {
            switch (PipRegionAt(tile, p))
            {
                case PipRegion.Resize:
                    return InputSystemCursorShape.SizeNorthwestSoutheast;
                case PipRegion.Move:
                    return InputSystemCursorShape.SizeAll;
                case PipRegion.Content:
                    return InputSystemCursorShape.Hand;
                default:
                    return InputSystemCursorShape.Arrow;
            }
        }
        return tile.HasPicture && !tile.View.IsFullFrame && tile.Image.Contains(p) ? InputSystemCursorShape.Hand : InputSystemCursorShape.Arrow;
    }

    // Shows what a drag from here would do: pan a zoomed picture, select an area, or move and resize the inset.
    private void UpdateCursor()
    {
        InputSystemCursorShape shape = DesiredCursor();
        if (cursorShape == shape)
            return;
        cursorShape = shape;
        Root.ShowCursor(shape);
    }

    private void BeginWindowDrag()
    {
        var window = new HWND(WindowNative.GetWindowHandle(this));
        PInvoke.ReleaseCapture();
        PInvoke.SendMessage(window, PInvoke.WM_NCLBUTTONDOWN, (WPARAM)(nuint)PInvoke.HTCAPTION, default);
    }

    private static PointI ClampTo(RectI area, PointI point) => new(
        Math.Clamp(point.X, area.Left, Math.Max(area.Left, area.Right)),
        Math.Clamp(point.Y, area.Top, Math.Max(area.Top, area.Bottom)));

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        PointI p = ToPoint(e.GetCurrentPoint(Root).Position);
        lastPointer = p;
        if (gesture == Gesture.None)
        {
            bool over = effectiveLayout == CameraLayoutMode.PictureInPicture && tiles[1].Shown && tiles[1].Bounds.Contains(p);
            if (over != pipHover)
            {
                pipHover = over;
                UpdateOverlay();
            }
            UpdateCursor();
            return;
        }

        Tile tile = tiles[gestureTile];
        int dx = p.X - gestureStart.X;
        int dy = p.Y - gestureStart.Y;
        SizeI client = ClientSize;
        switch (gesture)
        {
            case Gesture.Pan:
                if (tile.Image.IsEmpty)
                    return;
                StoreView(tile.Key, gestureStartView.Pan(dx, dy, tile.Image));
                break;
            case Gesture.Select:
                {
                    PointI end = ClampTo(tile.Image, p);
                    selection = RectI.FromLTRB(Math.Min(gestureStart.X, end.X), Math.Min(gestureStart.Y, end.Y),
                        Math.Max(gestureStart.X, end.X), Math.Max(gestureStart.Y, end.Y));
                    break;
                }
            case Gesture.PipMove:
                (settings.InsetX, settings.InsetY) = PictureInPicture.Move(gestureStartBounds, dx, dy, client);
                break;
            case Gesture.PipResize:
                settings.InsetWidth = PictureInPicture.Resize(gestureStartBounds, dx, dy, client, AspectOf(1));
                break;
        }
        RefreshScene();
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e) => EndGesture(true);

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e) => EndGesture(false);

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e) => EndGesture(false);

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        lastPointer = null;
        if (pipHover && gesture == Gesture.None)
        {
            pipHover = false;
            UpdateOverlay();
        }
        UpdateCursor();
    }

    private void EndGesture(bool commit)
    {
        Gesture finished = gesture;
        if (finished == Gesture.None)
            return;

        if (commit)
            gesturesCommitted++;
        else
            gesturesCancelled++;
        gesture = Gesture.None;
        Root.ReleasePointerCaptures();
        Tile tile = tiles[gestureTile];
        switch (finished)
        {
            case Gesture.Select:
                if (!commit)
                {
                    selectArmed = false;
                }
                else if (selection.Width >= 3 && selection.Height >= 3)
                {
                    try { StoreView(tile.Key, tile.View.Select(selection, tile.Image)); }
                    catch (ArgumentException) { }
                    selectArmed = false;
                    QueueSave();
                }
                break;
            case Gesture.Pan:
                if (commit)
                    QueueSave();
                else
                    StoreView(tile.Key, gestureStartView);
                break;
            case Gesture.PipMove:
            case Gesture.PipResize:
                if (commit)
                {
                    // Store what is actually shown, so a drag past the edge does not leave hidden slack.
                    SizeI client = ClientSize;
                    if (!client.IsEmpty)
                    {
                        RectI bounds = tiles[1].Bounds;
                        settings.InsetX = (double)bounds.X / client.Width;
                        settings.InsetY = (double)bounds.Y / client.Height;
                        settings.InsetWidth = (double)bounds.Width / client.Width;
                    }
                    QueueSave();
                }
                else
                {
                    (settings.InsetX, settings.InsetY) = PictureInPicture.Move(gestureStartBounds, 0, 0, ClientSize);
                    settings.InsetWidth = (double)gestureStartBounds.Width / Math.Max(1, ClientSize.Width);
                }
                break;
        }
        selection = RectI.Empty;
        if (!selectArmed)
            hintHost.Visibility = Visibility.Collapsed;
        UpdateCursor();
        RefreshScene();
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(Root);
        PointI p = ToPoint(point.Position);
        int index = Math.Max(0, HitTile(p));
        ZoomTile(index, Math.Pow(WheelZoomBase, -point.Properties.MouseWheelDelta / 120.0), p);
        e.Handled = true;
    }

    // Zooms around a point of the picture, or around its center when no point is given.
    private void ZoomTile(int index, double factor, PointI? anchor = null)
    {
        Tile tile = tiles[index];
        if (!tile.HasPicture || tile.Image.IsEmpty)
            return;
        double anchorX = 0.5, anchorY = 0.5;
        if (anchor is { } point)
        {
            anchorX = (point.X - tile.Image.X) / (double)tile.Image.Width;
            anchorY = (point.Y - tile.Image.Y) / (double)tile.Image.Height;
        }
        StoreView(tile.Key, tile.View.Zoom(factor, anchorX, anchorY, tile.Picture));
        RefreshScene();
        UpdateCursor();
        QueueSave();
    }

    private void ResetView(int index)
    {
        Tile tile = tiles[index];
        StoreView(tile.Key, tile.View.Reset());
        RefreshScene();
        UpdateCursor();
        QueueSave();
    }

    private void PanTile(int index, int horizontal, int vertical)
    {
        Tile tile = tiles[index];
        if (tile.Image.IsEmpty || tile.View.IsFullFrame)
            return;
        int dx = (int)Math.Round(-horizontal * ArrowPanStep * tile.Image.Width);
        int dy = (int)Math.Round(-vertical * ArrowPanStep * tile.Image.Height);
        StoreView(tile.Key, tile.View.Pan(dx, dy, tile.Image));
        RefreshScene();
        QueueSave();
    }

    private void ArmSelect(int index)
    {
        if (!tiles[index].HasPicture)
        {
            Notify("There is no picture to select from yet.");
            return;
        }
        selectArmed = true;
        selectTile = index;
        UpdateCursor();
        ShowHint("Drag around the subject. Escape cancels.");
    }

    private void CancelSelect()
    {
        selectArmed = false;
        hintHost.Visibility = Visibility.Collapsed;
        UpdateCursor();
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (gesture != Gesture.None || settings.IsFullScreen || selectArmed)
            return;
        // Double-clicking a zoomed single camera is left alone so a fast pan does not change the window.
        if (effectiveLayout == CameraLayoutMode.Single && !tiles[0].View.IsFullFrame)
            return;
        ToggleBorderless();
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Shift)
            UpdateCursor();
        bool control = IsDown(VirtualKey.Control);
        bool handled = true;
        int tile = KeyboardTile();
        switch (e.Key)
        {
            case VirtualKey.F1:
                _ = ShowShortcutsAsync();
                break;
            case VirtualKey.F3:
                ToggleFps();
                break;
            case VirtualKey.F5:
                RestartCameras();
                break;
            case VirtualKey.F11:
                ToggleFullScreen();
                break;
            case VirtualKey.Escape:
                if (gesture != Gesture.None)
                    EndGesture(false);
                else if (selectArmed)
                    CancelSelect();
                else if (settings.IsFullScreen)
                    ToggleFullScreen();
                else
                    handled = false;
                break;
            case VirtualKey.T when control:
                ToggleTopMost();
                break;
            case VirtualKey.Number1 when control:
            case VirtualKey.NumberPad1 when control:
                SetLayout(CameraLayoutMode.Single);
                break;
            case VirtualKey.Number2 when control:
            case VirtualKey.NumberPad2 when control:
                SetLayout(CameraLayoutMode.SideBySide);
                break;
            case VirtualKey.Number3 when control:
            case VirtualKey.NumberPad3 when control:
                SetLayout(CameraLayoutMode.Vertical);
                break;
            case VirtualKey.Number4 when control:
            case VirtualKey.NumberPad4 when control:
                SetLayout(CameraLayoutMode.PictureInPicture);
                break;
            case VirtualKey.D when !control:
                SetLayout(settings.Layout == CameraLayoutMode.Single ? settings.LastDualLayout : CameraLayoutMode.Single);
                break;
            case VirtualKey.S when !control:
                SwapCameras();
                break;
            case VirtualKey.F when !control:
                FitWindowToView();
                break;
            case VirtualKey.B when !control:
                ToggleBorderless();
                break;
            case VirtualKey.Add:
            case (VirtualKey)187:
                ZoomTile(tile, 1 / KeyboardZoomStep);
                break;
            case VirtualKey.Subtract:
            case (VirtualKey)189:
                ZoomTile(tile, KeyboardZoomStep);
                break;
            case VirtualKey.Number0:
            case VirtualKey.NumberPad0:
                ResetView(tile);
                break;
            case VirtualKey.Left:
                PanTile(tile, -1, 0);
                break;
            case VirtualKey.Right:
                PanTile(tile, 1, 0);
                break;
            case VirtualKey.Up:
                PanTile(tile, 0, -1);
                break;
            case VirtualKey.Down:
                PanTile(tile, 0, 1);
                break;
            default:
                handled = false;
                break;
        }
        e.Handled = handled;
    }
}
