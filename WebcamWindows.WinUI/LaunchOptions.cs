using WebcamWindows.Core;

namespace WebcamWindows.WinUI;

// Command line of the viewer. Normal launches have no arguments. The other switches drive automated tests.
internal sealed record LaunchOptions
{
    public const string Usage =
        "Usage: WebcamWindows.WinUI.exe [--settings FILE]\r\n" +
        "       WebcamWindows.WinUI.exe --smoke-test RESULT_FILE VIDEO [VIDEO2] [--layout single|side|top|pip]\r\n" +
        "                               [--pipeline rgb32|gpu] [--hold SECONDS] [--lifecycle] [--modes] [--recovery]\r\n" +
        "       WebcamWindows.WinUI.exe --smoke-test RESULT_FILE --phantom-cameras [--layout single|side|top|pip]\r\n" +
        "       WebcamWindows.WinUI.exe --benchmark RESULT_FILE [VIDEO [VIDEO2]] [--layout ...] [--pipeline rgb32|gpu]\r\n" +
        "                               [--seconds N] [--picture BITMAP_FILE] [--soak]";

    public string? ResultFile { get; init; }
    public IReadOnlyList<string> Videos { get; init; } = [];
    public string? SettingsFile { get; init; }
    public CameraLayoutMode Layout { get; init; } = CameraLayoutMode.Single;
    public FrameOutput Output { get; init; } = FrameOutput.Rgb32;
    public bool IsSmoke { get; init; }
    public bool IsBenchmark { get; init; }
    public int Seconds { get; init; } = 10;
    public int HoldSeconds { get; init; }
    public bool Lifecycle { get; init; }
    public bool Modes { get; init; }
    public bool Recovery { get; init; }
    public bool PhantomCameras { get; init; }
    public bool Soak { get; init; }
    public string? PicturePath { get; init; }
    public bool IsAutomated => IsSmoke || IsBenchmark;

    public static LaunchOptions? Parse(string[] args)
    {
        var videos = new List<string>();
        string? result = null, settings = null, picture = null;
        CameraLayoutMode? layout = null;
        var output = FrameOutput.Rgb32;
        bool smoke = false, benchmark = false, lifecycle = false, modes = false, recovery = false, phantom = false, soak = false;
        int seconds = 10, hold = 0;

        for (int i = 1; i < args.Length; i++)
        {
            string argument = args[i];
            switch (argument)
            {
                case "--smoke-test" when !smoke && !benchmark:
                    smoke = true;
                    if (!Take(args, ref i, out result)) return null;
                    break;
                case "--benchmark" when !smoke && !benchmark:
                    benchmark = true;
                    if (!Take(args, ref i, out result)) return null;
                    break;
                case "--settings":
                    if (!Take(args, ref i, out settings)) return null;
                    break;
                case "--layout":
                    if (!Take(args, ref i, out string? name)) return null;
                    switch (name)
                    {
                        case "single": layout = CameraLayoutMode.Single; break;
                        case "side": layout = CameraLayoutMode.SideBySide; break;
                        case "top": layout = CameraLayoutMode.Vertical; break;
                        case "pip": layout = CameraLayoutMode.PictureInPicture; break;
                        default: return null;
                    }
                    break;
                case "--pipeline":
                    if (!Take(args, ref i, out string? pipeline)) return null;
                    switch (pipeline)
                    {
                        case "rgb32": output = FrameOutput.Rgb32; break;
                        case "gpu": output = FrameOutput.Gpu; break;
                        default: return null;
                    }
                    break;
                case "--picture":
                    if (!Take(args, ref i, out picture)) return null;
                    break;
                case "--lifecycle":
                    lifecycle = true;
                    break;
                case "--modes":
                    modes = true;
                    break;
                case "--recovery":
                    recovery = true;
                    break;
                case "--phantom-cameras":
                    phantom = true;
                    break;
                case "--soak":
                    soak = true;
                    break;
                case "--seconds":
                    if (!Take(args, ref i, out string? count) || !int.TryParse(count, out seconds) || seconds is < 1 or > 600)
                        return null;
                    break;
                case "--hold":
                    if (!Take(args, ref i, out string? wait) || !int.TryParse(wait, out hold) || hold is < 0 or > 600)
                        return null;
                    break;
                default:
                    if ((smoke || benchmark) && !argument.StartsWith("--", StringComparison.Ordinal) && videos.Count < 2)
                        videos.Add(argument);
                    else
                        return null;
                    break;
            }
        }

        // A benchmark without videos measures the real cameras. Phantom cameras stand in for videos in a smoke test.
        if (smoke && videos.Count == 0 && !phantom || (lifecycle || modes || recovery) && !smoke || phantom && (!smoke || videos.Count > 0) || soak && !benchmark)
            return null;
        return new LaunchOptions
        {
            ResultFile = result,
            Videos = videos,
            SettingsFile = settings,
            Layout = videos.Count == 1 ? CameraLayoutMode.Single :
                layout ?? (videos.Count == 2 || phantom ? CameraLayoutMode.SideBySide : CameraLayoutMode.Single),
            Output = output,
            IsSmoke = smoke,
            IsBenchmark = benchmark,
            Seconds = seconds,
            HoldSeconds = hold,
            Lifecycle = lifecycle,
            Modes = modes,
            Recovery = recovery,
            PhantomCameras = phantom,
            Soak = soak,
            PicturePath = picture
        };
    }

    private static bool Take(string[] args, ref int index, out string? value)
    {
        value = null;
        if (index + 1 >= args.Length)
            return false;
        value = args[++index];
        return true;
    }
}
