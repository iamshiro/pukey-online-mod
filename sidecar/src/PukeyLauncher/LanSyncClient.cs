using System.Text.Json;

namespace PukeyLauncher;

public sealed record LanVerifyResult(
    bool Reachable,
    bool Compatible,
    string? HostModVersion,
    int? HostProtocolVersion,
    IReadOnlyList<string> Mismatches,
    string? Error);

/// <summary>
/// Safe LAN pre-connect verifier: compares protocol version, mod version, and SHA-256 checksums
/// against the Host's /manifest.json without ever downloading executables or scripts from peers.
/// </summary>
public static class LanSyncClient
{
    public static async Task<LanVerifyResult> VerifyWithHostAsync(
        string hostIp,
        int syncPort,
        int localProtocolVersion,
        string localModVersion,
        string? localSidecarExePath,
        string? localMainLuaPath,
        Action<string> log,
        CancellationToken ct)
    {
        using var http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(5),
        };

        string baseUrl = $"http://{hostIp}:{syncPort}";
        log($"[VERIFY] Проверка версии и контрольных сумм Host ({baseUrl}/manifest.json)...");

        SyncManifest? manifest;
        try
        {
            string json = await http.GetStringAsync($"{baseUrl}/manifest.json", ct);
            manifest = JsonSerializer.Deserialize<SyncManifest>(json);
        }
        catch (Exception ex)
        {
            log($"[VERIFY] Не удалось получить manifest.json с Host ({baseUrl}): {ex.Message}");
            return new LanVerifyResult(
                Reachable: false,
                Compatible: false,
                HostModVersion: null,
                HostProtocolVersion: null,
                Mismatches: Array.Empty<string>(),
                Error: ex.Message);
        }

        if (manifest is null)
        {
            log("[VERIFY] Получен пустой manifest.json.");
            return new LanVerifyResult(
                Reachable: false,
                Compatible: false,
                HostModVersion: null,
                HostProtocolVersion: null,
                Mismatches: Array.Empty<string>(),
                Error: "Empty manifest.json");
        }

        var mismatches = new List<string>();

        if (manifest.ProtocolVersion != localProtocolVersion)
        {
            mismatches.Add($"protocolVersion: local={localProtocolVersion}, host={manifest.ProtocolVersion}");
        }

        if (!string.IsNullOrWhiteSpace(manifest.ModVersion) &&
            !string.Equals(manifest.ModVersion.Trim(), localModVersion.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            mismatches.Add($"modVersion: local={localModVersion}, host={manifest.ModVersion}");
        }

        CompareFileHash("PukeySidecar.Cli.exe", localSidecarExePath, manifest.Sidecar, mismatches);
        CompareFileHash("main.lua", localMainLuaPath, manifest.MainLua, mismatches);

        if (mismatches.Count == 0)
        {
            string hostVer = string.IsNullOrWhiteSpace(manifest.ModVersion) ? localModVersion : manifest.ModVersion;
            log($"[VERIFY] Версия (v{hostVer}, proto={manifest.ProtocolVersion}) и SHA-256 файлов совпадают с Host.");
            return new LanVerifyResult(
                Reachable: true,
                Compatible: true,
                HostModVersion: hostVer,
                HostProtocolVersion: manifest.ProtocolVersion,
                Mismatches: mismatches,
                Error: null);
        }

        log("[VERIFY] Обнаружено несовпадение версии или файлов с Host (передача файлов между игроками отключена в целях безопасности):");
        foreach (string item in mismatches)
            log($"[VERIFY]   - {item}");
        log("[VERIFY] Обнови PUKEY Online из GitHub Releases, чтобы версии Host и Guest совпадали.");

        return new LanVerifyResult(
            Reachable: true,
            Compatible: false,
            HostModVersion: manifest.ModVersion,
            HostProtocolVersion: manifest.ProtocolVersion,
            Mismatches: mismatches,
            Error: "Version or checksum mismatch");
    }

    private static void CompareFileHash(
        string displayName,
        string? localPath,
        SyncFileInfo? hostFile,
        List<string> mismatches)
    {
        if (hostFile is null || string.IsNullOrWhiteSpace(hostFile.Sha256))
            return;

        if (string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath))
        {
            mismatches.Add($"{displayName}: локальный файл отсутствует (host SHA256={ShortHash(hostFile.Sha256)})");
            return;
        }

        string localHash = GameModInstaller.ComputeSha256(localPath);
        if (!string.Equals(localHash, hostFile.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            mismatches.Add($"{displayName}: SHA256 local={ShortHash(localHash)} != host={ShortHash(hostFile.Sha256)}");
        }
    }

    private static string ShortHash(string sha256) =>
        sha256.Length > 12 ? sha256[..12] : sha256;
}
