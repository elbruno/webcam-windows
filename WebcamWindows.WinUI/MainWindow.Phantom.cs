using System.Text;
using WebcamWindows.Core;

namespace WebcamWindows.WinUI;

// The two camera check of the smoke test for machines that have no second camera. The camera list holds two
// cameras that do not exist, so opening them fails on purpose. That is enough to check what a person with two
// real cameras relies on: the camera menus, swapping, the [ERROR] marking and the message on a failed tile.
public sealed partial class MainWindow
{
    private static readonly CameraDeviceInfo[] PhantomDevices =
    [
        new("Phantom camera 1", "phantom:1", 0),
        new("Phantom camera 2", "phantom:2", 1)
    ];

    private async Task RunPhantomAsync()
    {
        var report = new StringBuilder();
        bool ok = true;
        void Check(string name, bool passed, string detail)
        {
            report.AppendLine($"Phantom {name}: {(passed ? "ok" : "FAILED")} ({detail})");
            ok &= passed;
        }

        bool failed = await WaitUntilAsync(() => slots[0].Phase == SlotPhase.Failed && slots[1].Phase == SlotPhase.Failed);
        Check("both cameras fail to open", failed, DescribeState());
        Check("two cameras assigned", resolved[0]?.Id == "phantom:1" && resolved[1]?.Id == "phantom:2" && effectiveLayout == CameraLayoutMode.SideBySide,
            $"A {resolved[0]?.Id}, B {resolved[1]?.Id}, layout {effectiveLayout}");
        Check("error marked", failedDevices.Count == 2, string.Join(", ", failedDevices));
        string status = StatusFor(1);
        Check("failure text", status.Contains("Phantom camera 2") && status.Contains("Restart cameras"), status.Replace('\n', '|'));

        List<MenuNode> menu = BuildMenu();
        MenuNode? camera = menu.FirstOrDefault(node => node.Text == "Camera");
        MenuNode? second = menu.FirstOrDefault(node => node.Text == "Second camera");
        string[] first = TextsOf(camera, "Phantom");
        string[] other = TextsOf(second, "Phantom");
        Check("camera menu", camera is { Enabled: true } && first.SequenceEqual(["Phantom camera 1 [ERROR]"]) && IsChecked(camera, "Phantom camera 1 [ERROR]"),
            string.Join(", ", first));
        Check("second camera menu", second is { Enabled: true } && other.SequenceEqual(["Phantom camera 2 [ERROR]"]) && IsChecked(second, "Phantom camera 2 [ERROR]"),
            string.Join(", ", other));
        Check("swap enabled", menu.FirstOrDefault(node => node.Text == "Swap cameras") is { Enabled: true }, "dual layout");

        Run(menu, "Swap cameras");
        Check("swap", resolved[0]?.Id == "phantom:2" && resolved[1]?.Id == "phantom:1" && settings.PrimaryDeviceId == "phantom:2",
            $"A {resolved[0]?.Id}, B {resolved[1]?.Id}");
        string[] swapped = TextsOf(BuildMenu().First(node => node.Text == "Camera"), "Phantom");
        Check("camera menu after swap", swapped.SequenceEqual(["Phantom camera 2 [ERROR]"]), string.Join(", ", swapped));

        MenuNode single = second!.Children.First(node => node.Text.StartsWith("None", StringComparison.Ordinal));
        single.Invoke!();
        string[] both = TextsOf(BuildMenu().First(node => node.Text == "Camera"), "Phantom");
        Check("single camera", effectiveLayout == CameraLayoutMode.Single && both.Length == 2,
            $"layout {effectiveLayout}, camera menu {string.Join(", ", both)}");
        SetLayout(CameraLayoutMode.SideBySide);
        Check("second camera remembered", effectiveLayout == CameraLayoutMode.SideBySide && resolved[1]?.Id == "phantom:1",
            $"layout {effectiveLayout}, B {resolved[1]?.Id}");

        FinishAutomation(ok, report.ToString());
    }

    private static string[] TextsOf(MenuNode? parent, string prefix) =>
        parent?.Children.Where(node => node.Kind == MenuKind.Radio && node.Text.StartsWith(prefix, StringComparison.Ordinal)).Select(node => node.Text).ToArray() ?? [];

    private static bool IsChecked(MenuNode parent, string text) => parent.Children.Any(node => node.Text == text && node.Checked);

    private static void Run(List<MenuNode> menu, string text) => menu.First(node => node.Text == text).Invoke!();
}
