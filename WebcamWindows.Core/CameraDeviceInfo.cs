namespace WebcamWindows.Core;

// Identity of an enumerated camera. The id is the stable symbolic link when the platform provides one.
public sealed class CameraDeviceInfo
{
    public CameraDeviceInfo(string name, string id, int index)
    {
        Name = name;
        Id = string.IsNullOrEmpty(id) ? $"index:{index}:{name}" : id;
        Index = index;
    }

    public string Name { get; }
    public string Id { get; }
    public int Index { get; }

    // A saved id wins. The name is only a fallback when no id was saved.
    public static int FindIndex(IReadOnlyList<CameraDeviceInfo> devices, string? id, string? name)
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
