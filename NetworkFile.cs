using System.Text.Json;
using System.Text.Json.Serialization;

namespace FiberBlueprint;

// Reading and writing network JSON files.
public static class NetworkFile
{
    static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // Throws FileNotFoundException / DirectoryNotFoundException / JsonException.
    public static Network? Load(string path) =>
        JsonSerializer.Deserialize<Network>(File.ReadAllText(path), ReadOptions);

    public static void Save(Network net, string path)
    {
        // Blank optional fields are left out of the file instead of saved as "".
        foreach (var c in net.Pedestals.SelectMany(p => p.Splitters).SelectMany(s => s.Cables))
        {
            if (string.IsNullOrWhiteSpace(c.Feeds)) c.Feeds = null;
            if (string.IsNullOrWhiteSpace(c.Notes)) c.Notes = null;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(net, WriteOptions));
    }
}
