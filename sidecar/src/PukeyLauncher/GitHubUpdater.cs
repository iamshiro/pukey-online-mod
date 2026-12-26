using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json;

namespace PukeyLauncher;

public sealed record ReleaseCheckResult(
    bool Success,
    bool UpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string? DownloadUrl,
    string? AssetName,
    string? ReleasePageUrl,
    string? Error,
    string? ChecksumsUrl = null);

public static class GitHubUpdater
{
    public const string RepoOwner = "iamshiro";
    public const string RepoName = "pukey-online-mod";
    private const string Ue4ssOwner = "UE4SS-RE";
    private const string Ue4ssRepo = "RE-UE4SS";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("PukeyOnlineLauncher", "0.1.4"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static async Task<ReleaseCheckResult> CheckLatestReleaseAsync(string currentVersion, CancellationToken ct = default)
    {
        string url = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
        try
        {
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
            {
                string err = (int)resp.StatusCode == 404
                    ? "На GitHub пока нет опубликованных релизов."
                    : $"GitHub API ответил {(int)resp.StatusCode}.";
                return new ReleaseCheckResult(false, false, currentVersion, currentVersion, null, null, null, err);
            }

            using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? "").Trim() : "";
            string latest = tag.TrimStart('v', 'V');
            string htmlUrl = root.TryGetProperty("html_url", out var htmlEl) ? (htmlEl.GetString() ?? "") : "";

            string? zipUrl = null;
            string? assetName = null;
            string? checksumsUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    string dl = a.TryGetProperty("browser_download_url", out var dEl) ? (dEl.GetString() ?? "") : "";
                    if (string.IsNullOrEmpty(dl))
                        continue;

                    if (zipUrl is null &&
                        name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                        !name.Contains("ue4ss", StringComparison.OrdinalIgnoreCase))
                    {
                        zipUrl = dl;
                        assetName = name;
                    }
                    else if (checksumsUrl is null &&
                        (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) ||
                         name.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase)))
                    {
                        checksumsUrl = dl;
                    }
                }
            }

            bool newer = IsVersionNewer(currentVersion, latest);
            return new ReleaseCheckResult(true, newer, currentVersion, latest, zipUrl, assetName, htmlUrl, null, checksumsUrl);
        }
        catch (Exception ex)
        {
            return new ReleaseCheckResult(false, false, currentVersion, currentVersion, null, null, null, ex.Message);
        }
    }

    public static async Task<bool> DownloadAndApplyLauncherUpdateAsync(
        string downloadUrl,
        Action<string> log,
        CancellationToken ct = default,
        string? expectedAssetName = null,
        string? checksumsUrl = null)
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "PukeyOnlineUpdate_" + Guid.NewGuid().ToString("N")[..8]);
        string zipFile = Path.Combine(tempRoot, "release.zip");
        string extractDir = Path.Combine(tempRoot, "extracted");

        try
        {
            Directory.CreateDirectory(tempRoot);
            log($"Скачивание обновления: {downloadUrl}");
            using (var resp = await Http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var fs = File.Create(zipFile);
                await resp.Content.CopyToAsync(fs, ct);
            }

            if (!string.IsNullOrWhiteSpace(checksumsUrl) && !string.IsNullOrWhiteSpace(expectedAssetName))
            {
                bool hashOk = await VerifyDownloadedZipSha256Async(zipFile, expectedAssetName, checksumsUrl, log, ct);
                if (!hashOk)
                {
                    try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { /* ignore */ }
                    return false;
                }
            }
            else
            {
                log("[WARN] В этом релизе нет SHA256SUMS.txt — проверка контрольной суммы архива пропущена.");
            }

            log("Распаковка архива обновления…");
            ZipFile.ExtractToDirectory(zipFile, extractDir, overwriteFiles: true);

            // Handle single top-level folder inside zip (e.g. "PUKEY Online v0.1.1/")
            string sourceDir = extractDir;
            var subDirs = Directory.GetDirectories(extractDir);
            var topFiles = Directory.GetFiles(extractDir);
            if (topFiles.Length == 0 && subDirs.Length == 1)
                sourceDir = subDirs[0];

            string targetDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string exePath = Process.GetCurrentProcess().MainModule?.FileName ?? Path.Combine(targetDir, "PUKEY Online.exe");
            string exeName = Path.GetFileName(exePath);
            int pid = Environment.ProcessId;

            // Create a self-deleting updater batch script that waits for launcher exit, copies files, and relaunches.
            string scriptPath = Path.Combine(tempRoot, "apply_update.cmd");
            string script = $"""
                @echo off
                chcp 65001 >nul
                :waitloop
                tasklist /FI "PID eq {pid}" 2>nul | find "{pid}" >nul
                if not errorlevel 1 (
                    timeout /t 1 /nobreak >nul
                    goto waitloop
                )
                xcopy "{sourceDir}\*" "{targetDir}\" /E /Y /I /Q >nul
                start "" "{Path.Combine(targetDir, exeName)}"
                rmdir /S /Q "{tempRoot}" >nul 2>&1
                """;
            File.WriteAllText(scriptPath, script);

            log("Запуск установщика обновления и перезапуск лаунчера…");
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            return true;
        }
        catch (Exception ex)
        {
            log($"[ERR] Ошибка обновления: {ex.Message}");
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { /* ignore */ }
            return false;
        }
    }

    public static async Task<bool> InstallUe4ssAsync(
        string gameDir,
        bool showConsole,
        Action<string> log,
        CancellationToken ct = default,
        Action<int, int, string>? onProgress = null)
    {
        string win64Dir = GameModInstaller.ResolveGameWin64Dir(gameDir);
        if (!Directory.Exists(win64Dir))
        {
            log($"[ERR] Папка Binaries\\Win64 не найдена: {win64Dir}");
            return false;
        }

        onProgress?.Invoke(1, 10, "Поиск релиза UE4SS…");
        string? zipUrl = await ResolveUe4ssDownloadUrlAsync(log, ct);
        if (string.IsNullOrEmpty(zipUrl))
        {
            log("[ERR] Не удалось найти архив UE4SS на GitHub.");
            return false;
        }

        string tempRoot = Path.Combine(Path.GetTempPath(), "PukeyUe4ss_" + Guid.NewGuid().ToString("N")[..8]);
        string zipFile = Path.Combine(tempRoot, "ue4ss.zip");
        try
        {
            Directory.CreateDirectory(tempRoot);
            log($"Скачивание UE4SS: {zipUrl}");
            onProgress?.Invoke(1, 18, "Скачивание UE4SS…");
            using (var resp = await Http.GetAsync(zipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                long? totalBytes = resp.Content.Headers.ContentLength;
                await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fs = File.Create(zipFile);

                byte[] buffer = new byte[81920];
                long readTotal = 0;
                int lastReportedPct = 18;
                int n;
                while ((n = await netStream.ReadAsync(buffer, ct)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, n), ct);
                    readTotal += n;
                    if (totalBytes is > 0)
                    {
                        int pct = 18 + (int)Math.Round((double)readTotal / totalBytes.Value * 47.0);
                        pct = Math.Clamp(pct, 18, 65);
                        if (pct >= lastReportedPct + 3 || pct == 65)
                        {
                            lastReportedPct = pct;
                            onProgress?.Invoke(1, pct, $"Скачивание… {pct}%");
                        }
                    }
                }
            }

            log($"Распаковка UE4SS в {win64Dir}…");
            onProgress?.Invoke(1, 70, "Распаковка в Win64…");
            ZipFile.ExtractToDirectory(zipFile, win64Dir, overwriteFiles: true);

            onProgress?.Invoke(2, 82, "Отключаем крашащие хуки UE 5.8…");
            GameModInstaller.ConfigureUe4ssConsole(gameDir, showConsole, log);
            log("UE4SS успешно установлен.");
            return true;
        }
        catch (Exception ex)
        {
            log($"[ERR] Ошибка установки UE4SS: {ex.Message}");
            return false;
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { /* ignore */ }
        }
    }

    private static async Task<string?> ResolveUe4ssDownloadUrlAsync(Action<string> log, CancellationToken ct)
    {
        // 1. Prefer custom tested ue4ss*.zip attached to iamshiro/pukey-online latest release
        string? custom = await FindZipAssetAsync(
            $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest",
            name => name.Contains("ue4ss", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase),
            ct);
        if (!string.IsNullOrEmpty(custom))
            return custom;

        // 2. Fallback to official UE4SS-RE/RE-UE4SS latest release
        log("В релизе PUKEY Online нет своего архива UE4SS — ищу официальный релиз UE4SS-RE/RE-UE4SS…");
        return await FindZipAssetAsync(
            $"https://api.github.com/repos/{Ue4ssOwner}/{Ue4ssRepo}/releases/latest",
            name => name.StartsWith("UE4SS_", StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                    !name.Contains("zDEV", StringComparison.OrdinalIgnoreCase) &&
                    !name.Contains("PDB", StringComparison.OrdinalIgnoreCase),
            ct);
    }

    private static async Task<string?> FindZipAssetAsync(string apiUrl, Func<string, bool> predicate, CancellationToken ct)
    {
        try
        {
            using var resp = await Http.GetAsync(apiUrl, ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (!doc.RootElement.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var a in assets.EnumerateArray())
            {
                string name = a.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                string dl = a.TryGetProperty("browser_download_url", out var dEl) ? (dEl.GetString() ?? "") : "";
                if (predicate(name) && !string.IsNullOrEmpty(dl))
                    return dl;
            }
        }
        catch
        {
            // Ignore network errors.
        }
        return null;
    }

    private static async Task<bool> VerifyDownloadedZipSha256Async(
        string zipFile,
        string assetName,
        string checksumsUrl,
        Action<string> log,
        CancellationToken ct)
    {
        try
        {
            log($"Проверка SHA-256 архива по {checksumsUrl}…");
            string sumsText = await Http.GetStringAsync(checksumsUrl, ct);
            string? expectedHash = ParseSha256FromChecksums(sumsText, assetName);
            if (string.IsNullOrWhiteSpace(expectedHash))
            {
                log($"[ERR] В SHA256SUMS.txt не найдена запись для {assetName}. Обновление отменено.");
                return false;
            }

            string actualHash = GameModInstaller.ComputeSha256(zipFile);
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                log($"[ERR] Несовпадение SHA-256 для {assetName}! Ожидалось: {expectedHash}, получено: {actualHash}. Обновление отменено.");
                return false;
            }

            log($"SHA-256 архива подтверждён ({actualHash[..12]}).");
            return true;
        }
        catch (Exception ex)
        {
            log($"[ERR] Не удалось проверить SHA-256 обновления: {ex.Message}. Обновление отменено.");
            return false;
        }
    }

    internal static string? ParseSha256FromChecksums(string checksumsText, string assetName)
    {
        foreach (string rawLine in checksumsText.Split('\n'))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
                continue;

            int splitIdx = line.IndexOfAny([' ', '\t']);
            if (splitIdx <= 0)
                continue;

            string hash = line[..splitIdx].Trim();
            string file = line[(splitIdx + 1)..].Trim().TrimStart('*');
            if (hash.Length == 64 &&
                file.Equals(assetName, StringComparison.OrdinalIgnoreCase))
            {
                return hash;
            }
        }
        return null;
    }

    private static bool IsVersionNewer(string current, string latest)
    {
        if (string.IsNullOrWhiteSpace(latest)) return false;
        string c = current.TrimStart('v', 'V').Split('-')[0];
        string l = latest.TrimStart('v', 'V').Split('-')[0];
        if (Version.TryParse(c, out var cv) && Version.TryParse(l, out var lv))
            return lv > cv;
        return !string.Equals(c, l, StringComparison.OrdinalIgnoreCase);
    }
}
