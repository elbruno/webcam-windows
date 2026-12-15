using System.Text;

namespace WebcamWindows.Core;

public sealed record SettingsLoadResult(ViewerSettings Settings, IReadOnlyList<string> Warnings, bool ImportedLegacy);

// Reads and writes the viewer settings file. Writes are atomic so a crash never leaves a partial file.
public static class SettingsStore
{
    public static SettingsLoadResult Load(string path, string? legacyPath = null)
    {
        var warnings = new List<string>();
        try
        {
            if (File.Exists(path))
                return new SettingsLoadResult(ParseFile(path, warnings), warnings, false);
            if (legacyPath != null && File.Exists(legacyPath))
            {
                // The WinForms file is only read. It is never modified.
                ViewerSettings imported = ParseFile(legacyPath, warnings);
                return new SettingsLoadResult(imported, warnings, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"The settings file could not be read ({ex.Message}). Defaults were used.");
        }
        return new SettingsLoadResult(new ViewerSettings(), warnings, false);
    }

    public static void Save(string path, ViewerSettings settings)
    {
        string json = settings.ToJson();
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        string temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, json, new UTF8Encoding(false));
            File.Move(temporaryPath, path, true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static ViewerSettings ParseFile(string path, List<string> warnings)
    {
        if (new FileInfo(path).Length > ViewerSettings.MaximumFileBytes)
        {
            warnings.Add("The settings file exceeds the 64 KB safety limit. Defaults were used.");
            return new ViewerSettings();
        }
        return ViewerSettings.Parse(File.ReadAllText(path, Encoding.UTF8), warnings);
    }
}
