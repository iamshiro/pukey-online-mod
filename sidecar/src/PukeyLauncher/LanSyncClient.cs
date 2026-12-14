using System.Text.Json;

namespace PukeyLauncher;

public static class LanSyncClient
{
    public static async Task<bool> SyncFromHostAsync(
        string hostIp,
        int syncPort,
        string localSidecarExePath,
        string gameDir,
        Action<string> log,
        CancellationToken ct)
    {
        using var http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30),
        };

        string baseUrl = $"http://{hostIp}:{syncPort}";
        log($"[SYNC] Подключение к {baseUrl}/manifest.json ...");

        SyncManifest? manifest;
        try
        {
            string json = await http.GetStringAsync($"{baseUrl}/manifest.json", ct);
            manifest = JsonSerializer.Deserialize<SyncManifest>(json);
        }
        catch (Exception ex)
        {
            log($"[SYNC] Не удалось получить manifest с Host ({baseUrl}): {ex.Message}");
            log("[SYNC] Убедись, что на основном ПК запущен Host в PukeyLauncher и открыт порт 7778.");
            return false;
        }

        if (manifest is null)
        {
            log("[SYNC] Получен пустой manifest.json.");
            return false;
        }

        // 1. Sync PukeySidecar.Cli.exe
        if (manifest.Sidecar is not null)
        {
            string? localHash = File.Exists(localSidecarExePath)
                ? GameModInstaller.ComputeSha256(localSidecarExePath)
                : null;

            if (!string.Equals(localHash, manifest.Sidecar.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                double mb = Math.Round(manifest.Sidecar.Size / 1024.0 / 1024.0, 2);
                log($"[SYNC] Скачивание PukeySidecar.Cli.exe ({mb:0.##} MB, SHA256={manifest.Sidecar.Sha256[..12]})...");
                await DownloadAtomicAsync(http, $"{baseUrl}/files/PukeySidecar.Cli.exe", localSidecarExePath, ct);
                log("[SYNC] PukeySidecar.Cli.exe обновлён.");
            }
            else
            {
                log($"[SYNC] PukeySidecar.Cli.exe уже актуален (SHA256={manifest.Sidecar.Sha256[..12]}).");
            }
        }

        // 2. Sync PukeyBridge/Scripts/main.lua and install into game + local copy
        if (manifest.MainLua is not null)
        {
            string localLua = Path.Combine(AppContext.BaseDirectory, "PukeyBridge", "Scripts", "main.lua");
            string? localLuaHash = File.Exists(localLua)
                ? GameModInstaller.ComputeSha256(localLua)
                : null;

            if (!string.Equals(localLuaHash, manifest.MainLua.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                log($"[SYNC] Скачивание main.lua (SHA256={manifest.MainLua.Sha256[..12]})...");
                await DownloadAtomicAsync(http, $"{baseUrl}/files/main.lua", localLua, ct);
                log("[SYNC] main.lua скачан.");
            }
            else
            {
                log($"[SYNC] main.lua уже актуален (SHA256={manifest.MainLua.Sha256[..12]}).");
            }

            if (GameModInstaller.IsValidGameDirectory(gameDir))
            {
                GameModInstaller.InstallBridgeLuaAndRole(gameDir, localLua, "guest", log);
            }
            else
            {
                log("[SYNC] Папка игры не указана — main.lua сохранён локально, но не скопирован в ue4ss/Mods/PukeyBridge.");
            }
        }

        return true;
    }

    private static async Task DownloadAtomicAsync(HttpClient http, string url, string destPath, CancellationToken ct)
    {
        string? dir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tmpPath = destPath + ".tmp";
        using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None);
            await src.CopyToAsync(dst, 81920, ct);
        }

        File.Move(tmpPath, destPath, overwrite: true);
    }
}
