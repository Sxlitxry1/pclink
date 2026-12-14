namespace PCLink.Server.Config;

public sealed class Settings
{
    public const string TailscaleBinding = "tailscale";

    /// <summary>"tailscale" binds to this PC's Tailscale IPv4 address. Otherwise a literal IP, e.g. 127.0.0.1 for local testing.</summary>
    public string BindAddress { get; set; } = TailscaleBinding;

    public int ControlPort { get; set; } = 47800;

    public int AudioPort { get; set; } = 47801;

    /// <summary>Opus bitrate in bits/s, clamped to 32,000–256,000.</summary>
    public int AudioBitrate { get; set; } = 128_000;

    public string PcName { get; set; } = Environment.MachineName;

    public static string FilePath => Path.Combine(AppData.Directory, "settings.json");

    /// <summary>Loads settings and writes the file back so new defaults appear in it for editing.</summary>
    public static Settings LoadOrCreate()
    {
        var settings = AppData.Load<Settings>(FilePath);
        AppData.Save(FilePath, settings);
        return settings;
    }
}
