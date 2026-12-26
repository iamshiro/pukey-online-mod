using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PukeyLauncher;

public static class GameModInstaller
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static string? AutoDetectGameDirectory()
    {
        // 1. Common direct SteamLibrary paths across drives
        string[] candidates =
        [
            @"D:\SteamLibrary\steamapps\common\PUKEY_GODDESS_SHOT_TRICK",
            @"C:\Program Files (x86)\Steam\steamapps\common\PUKEY_GODDESS_SHOT_TRICK",
            @"C:\SteamLibrary\steamapps\common\PUKEY_GODDESS_SHOT_TRICK",
            @"E:\SteamLibrary\steamapps\common\PUKEY_GODDESS_SHOT_TRICK",
            @"F:\SteamLibrary\steamapps\common\PUKEY_GODDESS_SHOT_TRICK",
        ];

        foreach (var dir in candidates)
        {
            if (IsValidGameDirectory(dir))
                return dir;
        }

        // 2. Parse Steam libraryfolders.vdf
        string vdfPath = @"C:\Program Files (x86)\Steam\steamapps\libraryfolders.vdf";
        if (File.Exists(vdfPath))
        {
            try
            {
                string content = File.ReadAllText(vdfPath);
                foreach (Match m in Regex.Matches(content, "\"path\"\\s+\"([^\"]+)\""))
                {
                    string libRoot = m.Groups[1].Value.Replace("\\\\", "\\");
                    string candidate = Path.Combine(libRoot, "steamapps", "common", "PUKEY_GODDESS_SHOT_TRICK");
                    if (IsValidGameDirectory(candidate))
                        return candidate;
                }
            }
            catch
            {
                // Best effort.
            }
        }

        return null;
    }

    public static bool IsValidGameDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return false;

        return File.Exists(Path.Combine(dir, "PUKEY_GODDESS_SHOT_TRICK.exe")) ||
               Directory.Exists(Path.Combine(dir, "PUKEY_GODDESS_SHOT_TRICK", "Binaries", "Win64")) ||
               Directory.Exists(Path.Combine(dir, "ue4ss"));
    }

    public static string ResolveGameWin64Dir(string gameDir)
    {
        string win64 = Path.Combine(gameDir, "PUKEY_GODDESS_SHOT_TRICK", "Binaries", "Win64");
        if (Directory.Exists(win64))
            return win64;
        return gameDir;
    }

    public static bool IsUe4ssInstalled(string? gameDir)
    {
        if (!IsValidGameDirectory(gameDir))
            return false;
        string win64 = ResolveGameWin64Dir(gameDir!);
        bool hasProxyDll = File.Exists(Path.Combine(win64, "dwmapi.dll")) ||
                           File.Exists(Path.Combine(win64, "xinput1_3.dll"));
        bool hasCoreDll = File.Exists(Path.Combine(win64, "ue4ss", "UE4SS.dll")) ||
                          File.Exists(Path.Combine(gameDir!, "ue4ss", "UE4SS.dll"));
        return hasProxyDll && hasCoreDll;
    }

    public static string ResolveUe4ssModsDirectory(string gameDir)
    {
        if (Directory.Exists(Path.Combine(gameDir, "ue4ss", "Mods")))
            return Path.Combine(gameDir, "ue4ss", "Mods");

        string win64Mods = Path.Combine(gameDir, "PUKEY_GODDESS_SHOT_TRICK", "Binaries", "Win64", "ue4ss", "Mods");
        return win64Mods;
    }

    private static readonly string[] IncompatibleUe58Hooks =
    [
        "HookProcessInternal",
        "HookProcessLocalScriptFunction",
        "HookBeginPlay",
        "HookEndPlay",
        "HookAActorTick",
    ];

    public static string? ResolveUe4ssSettingsIniPath(string? gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            return null;

        string[] candidates =
        [
            Path.Combine(gameDir, "PUKEY_GODDESS_SHOT_TRICK", "Binaries", "Win64", "ue4ss", "UE4SS-settings.ini"),
            Path.Combine(gameDir, "ue4ss", "UE4SS-settings.ini"),
        ];

        return candidates.FirstOrDefault(File.Exists);
    }

    public static bool IsUe58PatchApplied(string? gameDir)
    {
        string? iniPath = ResolveUe4ssSettingsIniPath(gameDir);
        if (iniPath is null)
            return false;

        try
        {
            string text = File.ReadAllText(iniPath);
            bool anyHookFound = false;
            foreach (string hookKey in IncompatibleUe58Hooks)
            {
                var match = Regex.Match(text, $@"(?m)^\s*{hookKey}\s*=\s*(\d+)");
                if (match.Success)
                {
                    anyHookFound = true;
                    if (!string.Equals(match.Groups[1].Value, "0", StringComparison.Ordinal))
                        return false;
                }
            }

            return anyHookFound;
        }
        catch
        {
            return false;
        }
    }

    public static void ConfigureUe4ssConsole(string gameDir, bool showConsole, Action<string> log)
    {
        string? iniPath = ResolveUe4ssSettingsIniPath(gameDir);
        if (iniPath is null)
            return;

        try
        {
            string val = showConsole ? "1" : "0";
            string text = File.ReadAllText(iniPath);
            string updated = text;

            // Disable UE4SS hooks known to cause Fatal Error during UE 5.8 initialization in PUKEY_GODDESS_SHOT_TRICK.
            string afterHooks = updated;
            foreach (string hookKey in IncompatibleUe58Hooks)
            {
                afterHooks = Regex.Replace(afterHooks, $@"(?m)^(\s*{hookKey}\s*=\s*)\d+", "${1}0");
            }
            bool hooksPatched = !string.Equals(updated, afterHooks, StringComparison.Ordinal);
            updated = afterHooks;

            string afterConsole = updated;
            afterConsole = Regex.Replace(afterConsole, @"(?m)^(\s*ConsoleEnabled\s*=\s*)\d+", $"${{1}}{val}");
            afterConsole = Regex.Replace(afterConsole, @"(?m)^(\s*GuiConsoleEnabled\s*=\s*)\d+", $"${{1}}{val}");
            afterConsole = Regex.Replace(afterConsole, @"(?m)^(\s*GuiConsoleVisible\s*=\s*)\d+", $"${{1}}{val}");
            bool consolePatched = !string.Equals(updated, afterConsole, StringComparison.Ordinal);
            updated = afterConsole;

            if (!string.Equals(text, updated, StringComparison.Ordinal))
            {
                File.WriteAllText(iniPath, updated, Utf8NoBom);
                if (hooksPatched)
                    log("UE4SS-settings.ini: отключены несовместимые хуки UE 5.8 (HookProcessInternal/BeginPlay/... = 0).");
                if (consolePatched)
                    log(showConsole
                        ? "UE4SS-settings.ini: консоль отладки включена."
                        : "UE4SS-settings.ini: дебаг-окна UE4SS отключены.");
            }
        }
        catch (Exception ex)
        {
            log($"Предупреждение: не удалось обновить UE4SS-settings.ini: {ex.Message}");
        }
    }

    public static string ResolveGameExePath(string gameDir)
    {
        string rootExe = Path.Combine(gameDir, "PUKEY_GODDESS_SHOT_TRICK.exe");
        if (File.Exists(rootExe))
            return rootExe;

        string win64Exe = Path.Combine(gameDir, "PUKEY_GODDESS_SHOT_TRICK", "Binaries", "Win64", "PUKEY_GODDESS_SHOT_TRICK-Win64-Shipping.exe");
        if (File.Exists(win64Exe))
            return win64Exe;

        return rootExe;
    }

    public static string ResolveBridgeScriptsDir(string gameDir) =>
        Path.Combine(ResolveUe4ssModsDirectory(gameDir), "PukeyBridge", "Scripts");

    public static bool IsModInstalled(string? gameDir)
    {
        if (!IsValidGameDirectory(gameDir))
            return false;
        string luaPath = Path.Combine(ResolveBridgeScriptsDir(gameDir!), "main.lua");
        return File.Exists(luaPath);
    }

    public static bool IsSteamDllInstalled(string? gameDir)
    {
        if (!IsValidGameDirectory(gameDir))
            return false;
        string dllPath = Path.Combine(ResolveBridgeScriptsDir(gameDir!), "pukey_steam.dll");
        return File.Exists(dllPath);
    }

    public static string? GetInstalledMainLuaSha256Short(string? gameDir)
    {
        if (!IsModInstalled(gameDir))
            return null;
        try
        {
            string luaPath = Path.Combine(ResolveBridgeScriptsDir(gameDir!), "main.lua");
            return ComputeSha256(luaPath)[..12].ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }

    public static bool IsModUpToDate(string? gameDir)
    {
        if (!IsModInstalled(gameDir))
            return false;

        try
        {
            string scriptsDir = ResolveBridgeScriptsDir(gameDir!);
            string? srcLua = ResolveHostSourceMainLua();
            if (srcLua is not null)
            {
                string destLua = Path.Combine(scriptsDir, "main.lua");
                if (!string.Equals(ComputeSha256(srcLua), ComputeSha256(destLua), StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            string? srcDll = ResolveSteamDllPath();
            if (srcDll is not null)
            {
                string destDll = Path.Combine(scriptsDir, "pukey_steam.dll");
                if (!File.Exists(destDll))
                    return false;
                if (!string.Equals(ComputeSha256(srcDll), ComputeSha256(destDll), StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void InstallBridgeLuaAndRole(string gameDir, string sourceMainLuaPath, string role, Action<string> log, bool showUe4ssConsole = false)
    {
        string scriptsDir = ResolveBridgeScriptsDir(gameDir);
        Directory.CreateDirectory(scriptsDir);

        string destLua = Path.Combine(scriptsDir, "main.lua");
        string srcHash = ComputeSha256(sourceMainLuaPath);
        string? dstHash = File.Exists(destLua) ? ComputeSha256(destLua) : null;

        if (!string.Equals(srcHash, dstHash, StringComparison.OrdinalIgnoreCase))
        {
            string tmp = destLua + ".tmp";
            File.Copy(sourceMainLuaPath, tmp, overwrite: true);
            File.Move(tmp, destLua, overwrite: true);
            log($"Обновлён PukeyBridge/Scripts/main.lua (SHA256: {srcHash[..12]})");
        }
        else
        {
            log($"PukeyBridge/Scripts/main.lua уже актуален (SHA256: {srcHash[..12]})");
        }

        string roleFile = Path.Combine(scriptsDir, "pukey_role.txt");
        string normalizedRole = role.Equals("guest", StringComparison.OrdinalIgnoreCase) ? "guest" : "host";
        File.WriteAllText(roleFile, normalizedRole, Utf8NoBom);
        log($"Установлена роль в {roleFile} -> {normalizedRole}");

        InstallSteamDllIfPresent(scriptsDir, log);
        EnsureModsTxtEnabled(ResolveUe4ssModsDirectory(gameDir), log, IsUe4ssInstalled(gameDir));
        ConfigureUe4ssConsole(gameDir, showUe4ssConsole, log);

        if (!IsUe4ssInstalled(gameDir))
        {
            log("[WARN] UE4SS не установлен (в Binaries\\Win64 нет dwmapi.dll или ue4ss\\UE4SS.dll). Установи UE4SS в Настройках!");
        }
    }

    public static string? ResolveSteamDllPath()
    {
        string? repo = FindRepoRoot();
        if (repo is not null)
        {
            string repoDll = Path.Combine(repo, "bridge", "PukeySteam", "pukey_steam.dll");
            if (File.Exists(repoDll))
                return repoDll;
        }

        string inData = Path.Combine(AppContext.BaseDirectory, "data", "pukey_steam.dll");
        if (File.Exists(inData))
            return inData;

        string nextToLauncher = Path.Combine(AppContext.BaseDirectory, "pukey_steam.dll");
        if (File.Exists(nextToLauncher))
            return nextToLauncher;

        return null;
    }

    private static void InstallSteamDllIfPresent(string scriptsDir, Action<string> log)
    {
        string? srcDll = ResolveSteamDllPath();
        if (srcDll is null)
            return;

        string destDll = Path.Combine(scriptsDir, "pukey_steam.dll");
        try
        {
            string srcHash = ComputeSha256(srcDll);
            string? dstHash = File.Exists(destDll) ? ComputeSha256(destDll) : null;
            if (!string.Equals(srcHash, dstHash, StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(srcDll, destDll, overwrite: true);
                log($"Обновлён PukeyBridge/Scripts/pukey_steam.dll (SHA256: {srcHash[..12]})");
            }
            else
            {
                log($"PukeyBridge/Scripts/pukey_steam.dll уже актуален (SHA256: {srcHash[..12]})");
            }
        }
        catch (IOException)
        {
            log("pukey_steam.dll уже загружен запущенной игрой (обновление пропущено).");
        }
        catch (Exception ex)
        {
            log($"Предупреждение: не удалось скопировать pukey_steam.dll: {ex.Message}");
        }
    }

    private static void EnsureModsTxtEnabled(string modsDir, Action<string> log, bool ue4ssInstalled)
    {
        string modsTxt = Path.Combine(modsDir, "mods.txt");
        if (!File.Exists(modsTxt))
        {
            if (ue4ssInstalled)
            {
                try
                {
                    Directory.CreateDirectory(modsDir);
                    File.WriteAllText(modsTxt, "PukeyBridge : 1\r\n", Utf8NoBom);
                    log("Создан ue4ss/Mods/mods.txt (PukeyBridge : 1)");
                }
                catch (Exception ex)
                {
                    log($"Предупреждение: не удалось создать mods.txt: {ex.Message}");
                }
            }
            return;
        }

        try
        {
            var lines = File.ReadAllLines(modsTxt).ToList();
            bool hasBridge = false;
            bool changed = false;

            for (int i = 0; i < lines.Count; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.StartsWith("PukeyBridge", StringComparison.OrdinalIgnoreCase))
                {
                    hasBridge = true;
                    if (!trimmed.EndsWith(": 1", StringComparison.Ordinal))
                    {
                        lines[i] = "PukeyBridge : 1";
                        changed = true;
                    }
                }
                else if (trimmed.StartsWith("PukeyDelay", StringComparison.OrdinalIgnoreCase) && trimmed.EndsWith(": 1", StringComparison.Ordinal))
                {
                    lines[i] = "PukeyDelay : 0";
                    changed = true;
                }
                else if (trimmed.StartsWith("PukeySlot", StringComparison.OrdinalIgnoreCase) && trimmed.EndsWith(": 1", StringComparison.Ordinal))
                {
                    lines[i] = "PukeySlot : 0";
                    changed = true;
                }
            }

            if (!hasBridge)
            {
                lines.Insert(0, "PukeyBridge : 1");
                changed = true;
            }

            if (changed)
            {
                File.WriteAllLines(modsTxt, lines, Utf8NoBom);
                log("Обновлён ue4ss/Mods/mods.txt (PukeyBridge : 1, PukeyDelay/PukeySlot : 0)");
            }
        }
        catch (Exception ex)
        {
            log($"Предупреждение: не удалось проверить mods.txt: {ex.Message}");
        }
    }

    public static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "bridge", "PukeyBridge", "Scripts", "main.lua")))
                return dir.FullName;
            dir = dir.Parent;
        }

        // Fallback to current working directory
        dir = new DirectoryInfo(Environment.CurrentDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "bridge", "PukeyBridge", "Scripts", "main.lua")))
                return dir.FullName;
            dir = dir.Parent;
        }

        return null;
    }

    public static string? ResolveHostSourceMainLua()
    {
        string? repo = FindRepoRoot();
        if (repo is not null)
        {
            string repoLua = Path.Combine(repo, "bridge", "PukeyBridge", "Scripts", "main.lua");
            if (File.Exists(repoLua))
                return repoLua;
        }

        string dataLua = Path.Combine(AppContext.BaseDirectory, "data", "PukeyBridge", "Scripts", "main.lua");
        if (File.Exists(dataLua))
            return dataLua;

        string localLua = Path.Combine(AppContext.BaseDirectory, "PukeyBridge", "Scripts", "main.lua");
        if (File.Exists(localLua))
            return localLua;

        string flatLua = Path.Combine(AppContext.BaseDirectory, "main.lua");
        if (File.Exists(flatLua))
            return flatLua;

        return null;
    }

    public static string ResolveLocalSidecarExe()
    {
        string inData = Path.Combine(AppContext.BaseDirectory, "data", "PukeySidecar.Cli.exe");
        if (File.Exists(inData))
            return inData;

        string nextToLauncher = Path.Combine(AppContext.BaseDirectory, "PukeySidecar.Cli.exe");
        if (File.Exists(nextToLauncher))
            return nextToLauncher;

        string? repo = FindRepoRoot();
        if (repo is not null)
        {
            string published = Path.Combine(repo, "local", "pukey-sidecar-win-x64", "PukeySidecar.Cli.exe");
            if (File.Exists(published))
                return published;
        }

        return nextToLauncher;
    }

    public static string ComputeSha256(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash);
    }
}
