namespace WebcamWindows.WinUI;

internal enum MenuKind
{
    Command,
    Toggle,
    Radio,
    Separator,
    Submenu
}

// A menu described once and rendered twice: as a XAML flyout for right-click and as a native menu for the tray.
internal sealed class MenuNode
{
    public MenuKind Kind { get; init; }
    public string Text { get; init; } = "";
    public string? Shortcut { get; init; }
    public bool Checked { get; init; }
    public bool Enabled { get; init; } = true;
    public Action? Invoke { get; init; }
    public List<MenuNode> Children { get; } = [];

    public static MenuNode Command(string text, Action invoke, string? shortcut = null, bool enabled = true) =>
        new() { Kind = MenuKind.Command, Text = text, Invoke = invoke, Shortcut = shortcut, Enabled = enabled };

    public static MenuNode Toggle(string text, bool isChecked, Action invoke, string? shortcut = null, bool enabled = true) =>
        new() { Kind = MenuKind.Toggle, Text = text, Checked = isChecked, Invoke = invoke, Shortcut = shortcut, Enabled = enabled };

    public static MenuNode Radio(string text, bool isChecked, Action invoke, bool enabled = true, string? shortcut = null) =>
        new() { Kind = MenuKind.Radio, Text = text, Checked = isChecked, Invoke = invoke, Enabled = enabled, Shortcut = shortcut };

    public static MenuNode Separator() => new() { Kind = MenuKind.Separator };

    public static MenuNode Submenu(string text, IEnumerable<MenuNode> children, bool enabled = true)
    {
        var node = new MenuNode { Kind = MenuKind.Submenu, Text = text, Enabled = enabled };
        node.Children.AddRange(children);
        return node;
    }
}
