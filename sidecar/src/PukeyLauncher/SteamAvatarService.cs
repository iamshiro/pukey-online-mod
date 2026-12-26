using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace PukeyLauncher;

public sealed record LocalSteamUser(string SteamId64, string PersonaName);

public sealed record SteamProfileResult(string SteamId64, string? PersonaName, string? AvatarDataUrl);

public static class SteamAvatarService
{
    private const int MaxAvatarBytes = 512 * 1024;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(24);

    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly ConcurrentDictionary<string, Task<SteamProfileResult?>> InFlight = new(StringComparer.Ordinal);
    private static readonly Regex SteamId64Regex = new(@"^\d{17}$", RegexOptions.Compiled);

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("PukeyOnlineLauncher", "0.1.4"));
        return client;
    }

    public static LocalSteamUser? DetectLocalSteamUser()
    {
        foreach (string vdfPath in GetLoginUsersVdfCandidates())
        {
            if (!File.Exists(vdfPath))
                continue;
            try
            {
                string content = File.ReadAllText(vdfPath);
                var user = ParseLoginUsersVdf(content);
                if (user is not null)
                    return user;
            }
            catch
            {
                // Best effort.
            }
        }

        return null;
    }

    private static IEnumerable<string> GetLoginUsersVdfCandidates()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static string? TryReadRegistry(RegistryHive hive, RegistryView view, string subKey, string valueName)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var key = baseKey.OpenSubKey(subKey);
                string? val = key?.GetValue(valueName) as string;
                return string.IsNullOrWhiteSpace(val) ? null : val.Replace('/', '\\').Trim();
            }
            catch
            {
                return null;
            }
        }

        string?[] steamRoots =
        [
            TryReadRegistry(RegistryHive.CurrentUser, RegistryView.Default, @"Software\Valve\Steam", "SteamPath"),
            TryReadRegistry(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Valve\Steam", "InstallPath"),
            TryReadRegistry(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Valve\Steam", "InstallPath"),
            @"C:\Program Files (x86)\Steam",
            @"C:\Program Files\Steam",
            @"D:\Steam",
        ];

        foreach (string? root in steamRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            string vdf = Path.Combine(root, "config", "loginusers.vdf");
            if (seen.Add(vdf))
                yield return vdf;
        }
    }

    internal static LocalSteamUser? ParseLoginUsersVdf(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return null;

        // Parse simple Valve KeyValues blocks of the form:
        // "76561198000000000"
        // {
        //     "PersonaName" "shiro"
        //     "MostRecent" "1"
        //     "Timestamp" "1734900000"
        // }
        var candidates = new List<(string Id, string Name, bool MostRecent, long Timestamp)>();
        var matches = Regex.Matches(content, "\"(7656\\d{13})\"\\s*\\{([^{}]*)\\}", RegexOptions.Singleline);

        foreach (Match m in matches)
        {
            string id = m.Groups[1].Value;
            string body = m.Groups[2].Value;

            string persona = ExtractKvValue(body, "PersonaName") ?? "";
            bool mostRecent = string.Equals(ExtractKvValue(body, "MostRecent"), "1", StringComparison.Ordinal);
            long.TryParse(ExtractKvValue(body, "Timestamp"), out long ts);

            candidates.Add((id, persona, mostRecent, ts));
        }

        if (candidates.Count == 0)
            return null;

        var best = candidates
            .OrderByDescending(c => c.MostRecent)
            .ThenByDescending(c => c.Timestamp)
            .First();

        return new LocalSteamUser(best.Id, best.Name);
    }

    private static string? ExtractKvValue(string block, string key)
    {
        var m = Regex.Match(block, $"\"{Regex.Escape(key)}\"\\s+\"((?:\\\\.|[^\"])*)\"", RegexOptions.IgnoreCase);
        if (!m.Success)
            return null;
        return m.Groups[1].Value
            .Replace("\\\"", "\"", StringComparison.Ordinal)
            .Replace("\\\\", "\\", StringComparison.Ordinal)
            .Trim();
    }

    public static Task<SteamProfileResult?> GetProfileAsync(string? steamId64, Action<string>? log = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(steamId64))
            return Task.FromResult<SteamProfileResult?>(null);

        string id = steamId64.Trim();
        if (!SteamId64Regex.IsMatch(id))
            return Task.FromResult<SteamProfileResult?>(null);

        return InFlight.GetOrAdd(id, key => FetchProfileInternalAsync(key, log, ct));
    }

    private static async Task<SteamProfileResult?> FetchProfileInternalAsync(string steamId64, Action<string>? log, CancellationToken ct)
    {
        try
        {
            string cacheDir = GetCacheDirectory();
            string cacheImg = Path.Combine(cacheDir, $"{steamId64}.img");
            string cacheName = Path.Combine(cacheDir, $"{steamId64}.name");

            if (File.Exists(cacheImg) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheImg) < CacheTtl)
            {
                byte[] cachedBytes = await File.ReadAllBytesAsync(cacheImg, ct);
                if (cachedBytes.Length > 0 && cachedBytes.Length <= MaxAvatarBytes)
                {
                    string? cachedPersona = File.Exists(cacheName) ? (await File.ReadAllTextAsync(cacheName, ct)).Trim() : null;
                    string? dataUrl = ToImageDataUrl(cachedBytes);
                    if (dataUrl is not null)
                        return new SteamProfileResult(steamId64, string.IsNullOrWhiteSpace(cachedPersona) ? null : cachedPersona, dataUrl);
                }
            }

            string xmlUrl = $"https://steamcommunity.com/profiles/{steamId64}/?xml=1";
            using var xmlResp = await Http.GetAsync(xmlUrl, ct);
            if (!xmlResp.IsSuccessStatusCode)
                return null;

            string xml = await xmlResp.Content.ReadAsStringAsync(ct);
            var (personaName, avatarUrl) = ParseSteamProfileXml(xml);
            if (string.IsNullOrWhiteSpace(avatarUrl) || !IsAllowedSteamAvatarUrl(avatarUrl))
                return personaName is not null ? new SteamProfileResult(steamId64, personaName, null) : null;

            using var imgResp = await Http.GetAsync(avatarUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!imgResp.IsSuccessStatusCode)
                return personaName is not null ? new SteamProfileResult(steamId64, personaName, null) : null;

            if (imgResp.Content.Headers.ContentLength is > MaxAvatarBytes)
                return personaName is not null ? new SteamProfileResult(steamId64, personaName, null) : null;

            byte[] imgBytes = await imgResp.Content.ReadAsByteArrayAsync(ct);
            if (imgBytes.Length == 0 || imgBytes.Length > MaxAvatarBytes)
                return personaName is not null ? new SteamProfileResult(steamId64, personaName, null) : null;

            string? avatarDataUrl = ToImageDataUrl(imgBytes);
            if (avatarDataUrl is null)
                return personaName is not null ? new SteamProfileResult(steamId64, personaName, null) : null;

            try
            {
                Directory.CreateDirectory(cacheDir);
                await File.WriteAllBytesAsync(cacheImg, imgBytes, ct);
                if (!string.IsNullOrWhiteSpace(personaName))
                    await File.WriteAllTextAsync(cacheName, personaName, ct);
            }
            catch
            {
                // Ignore cache write failures.
            }

            log?.Invoke($"[AVATAR] Загружен Steam-аватар ({steamId64[..4]}…{steamId64[^4..]})");
            return new SteamProfileResult(steamId64, personaName, avatarDataUrl);
        }
        catch
        {
            // Offline, private profile, or transient timeout: fall back cleanly to local bar avatar.
            InFlight.TryRemove(steamId64, out _);
            return null;
        }
    }

    internal static (string? PersonaName, string? AvatarUrl) ParseSteamProfileXml(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return (null, null);

        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            };
            using var sr = new StringReader(xml);
            using var reader = XmlReader.Create(sr, settings);
            var doc = XDocument.Load(reader);
            var root = doc.Root;
            if (root is null)
                return (null, null);

            string? persona = root.Element("steamID")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(persona))
                persona = null;

            string? avatar =
                FirstNonEmpty(
                    root.Element("avatarFull")?.Value,
                    root.Element("avatarMedium")?.Value,
                    root.Element("avatarIcon")?.Value);

            return (persona, avatar);
        }
        catch
        {
            return (null, null);
        }
    }

    internal static bool IsAllowedSteamAvatarUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        string host = uri.Host.ToLowerInvariant();
        return host.EndsWith(".steamstatic.com", StringComparison.Ordinal) ||
               host.Equals("steamstatic.com", StringComparison.Ordinal) ||
               host.Equals("steamcdn-a.akamaihd.net", StringComparison.Ordinal) ||
               host.EndsWith(".akamaihd.net", StringComparison.Ordinal);
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (string? v in values)
        {
            string? trimmed = v?.Trim();
            if (!string.IsNullOrEmpty(trimmed))
                return trimmed;
        }
        return null;
    }

    private static string? ToImageDataUrl(byte[] bytes)
    {
        if (bytes.Length < 4)
            return null;

        string? mime = null;
        // JPEG: FF D8 FF
        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            mime = "image/jpeg";
        // PNG: 89 50 4E 47
        else if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            mime = "image/png";
        // WEBP: RIFF....WEBP
        else if (bytes.Length >= 12 && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' &&
                 bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P')
            mime = "image/webp";
        // GIF: GIF8
        else if (bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == '8')
            mime = "image/gif";

        if (mime is null)
            return null;

        return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
    }

    private static string GetCacheDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PukeyLauncher",
            "avatar-cache");
}
