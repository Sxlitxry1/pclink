using System.Text.Json;

namespace PCLink.Server.Config;

/// <summary>JSON files under %APPDATA%\PCLink.</summary>
internal static class AppData
{
    public static string Directory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PCLink");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static T Load<T>(string path) where T : new()
    {
        if (!File.Exists(path)) return new T();
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(stream, Options) ?? new T();
    }

    /// <summary>Writes to a temp file then renames, so a crash never leaves a half-written file.</summary>
    public static void Save<T>(string path, T value)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Options));
        File.Move(temp, path, overwrite: true);
    }
}
