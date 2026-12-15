using System.Reflection;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WebcamWindows.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace WebcamWindows.WinUI;

// Dialogs opened from the menu. Only one is open at a time, and focus returns to the video afterwards.
public sealed partial class MainWindow
{
    private const string ShortcutsText = """
        Mouse
          Wheel                 Zoom at the pointer
          Drag a zoomed view    Pan
          Shift + drag          Select a focus area
          Drag the inset        Move it (picture in picture)
          Drag the inset corner Resize it
          Double-click          Toggle borderless
          Right-click           Menu

        Keyboard
          F1                    This list
          Menu key, Shift+F10   Open the menu
          F3                    Show FPS
          F5                    Restart cameras
          F11 / Esc             Full screen / leave full screen
          Ctrl+1 .. Ctrl+4      Single, side by side, vertical, picture in picture
                                (the number pad works too, for tools that reserve Ctrl+1..4)
          D                     Toggle two cameras
          S                     Swap cameras
          F                     Fit window to the picture
          B                     Borderless
          Ctrl+T                Always on top
          + / -                 Zoom
          0                     Reset view
          Arrow keys            Pan a zoomed view
        """;

    private bool dialogOpen;
    private ContentDialog? activeDialog;

    private async Task ShowDialogAsync(ContentDialog dialog)
    {
        if (dialogOpen || !loaded || closing)
            return;
        dialogOpen = true;
        try
        {
            dialog.XamlRoot = Root.XamlRoot;
            activeDialog = dialog;
            await dialog.ShowAsync();
        }
        finally
        {
            activeDialog = null;
            dialogOpen = false;
            Root.Focus(FocusState.Programmatic);
        }
    }

    private static TextBlock MonoText(string text) => new()
    {
        Text = text,
        FontFamily = new FontFamily("Consolas"),
        FontSize = 12,
        IsTextSelectionEnabled = true
    };

    private Task ShowShortcutsAsync() => ShowDialogAsync(new ContentDialog
    {
        Title = "Keyboard shortcuts",
        Content = new ScrollViewer { Content = MonoText(ShortcutsText), MaxHeight = 480 },
        CloseButtonText = "Close"
    });

    private async Task ShowDiagnosticsAsync()
    {
        string report = BuildDiagnostics();
        var dialog = new ContentDialog
        {
            Title = "Diagnostics",
            Content = new ScrollViewer { Content = MonoText(report), MaxHeight = 480 },
            PrimaryButtonText = "Copy",
            CloseButtonText = "Close"
        };
        dialog.PrimaryButtonClick += (_, _) => CopyToClipboard(report);
        await ShowDialogAsync(dialog);
    }

    private void CopyToClipboard(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Notify($"Could not copy: {ex.Message}");
        }
    }

    private string BuildDiagnostics()
    {
        long now = Clock.Ticks;
        var text = new StringBuilder();
        text.AppendLine($"Webcam Viewer {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)} (WinUI, Native AOT)");
        text.AppendLine($"Windows {Environment.OSVersion.Version}");
        text.AppendLine($"Renderer: {compositor.Description}");
        if (compositor.LastError is { } renderError)
            text.AppendLine($"Renderer error: {renderError}");
        text.AppendLine($"Window: {ClientSize.Width} x {ClientSize.Height} dip, layout {CameraLayout.DisplayName(effectiveLayout)}");
        text.AppendLine($"Settings: {settingsPath ?? "(none)"}");
        if (!platformStarted)
            text.AppendLine($"Media Foundation: {platformError ?? "stopped"}");
        text.AppendLine();
        text.AppendLine($"Cameras found: {devices.Count}");
        foreach (CameraDeviceInfo device in devices)
            text.AppendLine($"  {device.Name}");
        for (int i = 0; i < slots.Length; i++)
        {
            if (!tiles[i].Shown)
                continue;
            CameraSlot slot = slots[i];
            CameraSession? session = slot.Session;
            text.AppendLine();
            text.AppendLine($"Camera {(i == 0 ? "A" : "B")}: {SourceName(i)}");
            text.AppendLine($"  State: {slot.Phase}{(slot.FailureText is { } failure ? $" ({failure})" : "")}");
            if (session is null)
                continue;
            text.AppendLine($"  Native format: {Describe(session.NativeFormat)}");
            text.AppendLine($"  Delivered as: {FormatName(session.Output)} {tiles[i].Picture.Width}x{tiles[i].Picture.Height}");
            text.AppendLine($"  Camera rate: {session.CaptureRate.Rate(now):0.0} fps, shown {slot.Mailbox.DisplayRate.Rate(now):0.0} fps, frames {session.FramesCaptured}");
            text.AppendLine($"  Formats offered: {session.Formats.Count}");
        }
        return text.ToString();
    }

    private static string Describe(CameraFormat? format) =>
        format is null ? "unknown" : $"{format.Width}x{format.Height} {format.Subtype} {format.FrameRate:0.#} fps";

    private async Task PickBackgroundAsync()
    {
        var picker = new ColorPicker
        {
            Color = ToColor(BackgroundArgb),
            IsAlphaEnabled = false,
            IsMoreButtonVisible = false
        };
        var dialog = new ContentDialog
        {
            Title = "Background color",
            Content = picker,
            PrimaryButtonText = "Apply",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        dialog.PrimaryButtonClick += (_, _) =>
        {
            Color color = picker.Color;
            SetBackground(0xFF000000u | (uint)(color.R << 16) | (uint)(color.G << 8) | color.B);
        };
        await ShowDialogAsync(dialog);
    }
}
