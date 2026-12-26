using System.Text.Json;

namespace PukeyLauncher;

public sealed class LauncherConfig
{
    public string Role { get; set; } = "host";
    public string TransportMode { get; set; } = "steam"; // "steam" | "lan" | "relay"
    public string HostIp { get; set; } = "192.168.1.209";
    public int MatchPort { get; set; } = 7777;
    public int SyncPort { get; set; } = 7778;
    public int SteamPort { get; set; } = 7779;
    public string RelayUrl { get; set; } = "";
    public string RoomId { get; set; } = "";
    public string GameDirectory { get; set; } = "";
    public bool ShowUe4ssConsole { get; set; } = false;
    public bool VerifyLanFiles { get; set; } = true;
    public string Language { get; set; } = "ru";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string GetConfigPath()
    {
        string dataDir = Path.Combine(AppContext.BaseDirectory, "data");
        if (Directory.Exists(dataDir))
            return Path.Combine(dataDir, "launcher-config.json");
        return Path.Combine(AppContext.BaseDirectory, "launcher-config.json");
    }

    public static LauncherConfig Load()
    {
        try
        {
            string path = GetConfigPath();
            if (File.Exists(path))
            {
                var cfg = JsonSerializer.Deserialize<LauncherConfig>(File.ReadAllText(path));
                if (cfg is not null)
                    return cfg;
            }
        }
        catch
        {
            // Ignore malformed config and fall back to defaults.
        }

        return new LauncherConfig();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(GetConfigPath(), JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // Ignore save errors (e.g. read-only dir).
        }
    }
}
