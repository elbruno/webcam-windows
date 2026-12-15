using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;

namespace WebcamWindows.WinUI;

// The window's root panel. ProtectedCursor is only reachable from a subclass, and the viewer needs it to show
// what a drag will do (pan, select, move or resize the inset).
public sealed partial class CursorGrid : Grid
{
    private readonly Dictionary<InputSystemCursorShape, InputSystemCursor> cursors = [];

    public void ShowCursor(InputSystemCursorShape shape)
    {
        if (!cursors.TryGetValue(shape, out InputSystemCursor? cursor))
            cursors[shape] = cursor = InputSystemCursor.Create(shape);
        ProtectedCursor = cursor;
    }
}
