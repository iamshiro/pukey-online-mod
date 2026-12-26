using PukeyLauncher;

namespace PukeyLauncher.Tests;

public sealed class SteamAvatarAndInstallerTests : IDisposable
{
    private readonly string _tempDir;

    public SteamAvatarAndInstallerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "PukeyLauncherBarTests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    [Fact]
    public void ParseLoginUsersVdf_PrefersMostRecentUser()
    {
        const string vdf = """
            "users"
            {
                "76561198000000001"
                {
                    "AccountName"   "older_acc"
                    "PersonaName"   "OldUser"
                    "MostRecent"    "0"
                    "Timestamp"     "1735000000"
                }
                "76561198000000002"
                {
                    "AccountName"   "active_acc"
                    "PersonaName"   "shiro"
                    "MostRecent"    "1"
                    "Timestamp"     "1734000000"
                }
            }
            """;

        var user = SteamAvatarService.ParseLoginUsersVdf(vdf);
        Assert.NotNull(user);
        Assert.Equal("76561198000000002", user!.SteamId64);
        Assert.Equal("shiro", user.PersonaName);
    }

    [Fact]
    public void ParseLoginUsersVdf_FallsBackToHighestTimestamp()
    {
        const string vdf = """
            "users"
            {
                "76561198000000010"
                {
                    "PersonaName"   "First"
                    "MostRecent"    "0"
                    "Timestamp"     "1700000100"
                }
                "76561198000000020"
                {
                    "PersonaName"   "Latest"
                    "MostRecent"    "0"
                    "Timestamp"     "1700000900"
                }
            }
            """;

        var user = SteamAvatarService.ParseLoginUsersVdf(vdf);
        Assert.NotNull(user);
        Assert.Equal("76561198000000020", user!.SteamId64);
        Assert.Equal("Latest", user.PersonaName);
    }

    [Fact]
    public void ParseSteamProfileXml_ExtractsPersonaAndAvatarUrl()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <profile>
                <steamID64>76561198000000002</steamID64>
                <steamID><![CDATA[KuroNeko]]></steamID>
                <avatarIcon><![CDATA[https://avatars.fastly.steamstatic.com/abc.jpg]]></avatarIcon>
                <avatarMedium><![CDATA[https://avatars.fastly.steamstatic.com/abc_medium.jpg]]></avatarMedium>
                <avatarFull><![CDATA[https://avatars.fastly.steamstatic.com/abc_full.jpg]]></avatarFull>
            </profile>
            """;

        var (persona, avatarUrl) = SteamAvatarService.ParseSteamProfileXml(xml);
        Assert.Equal("KuroNeko", persona);
        Assert.Equal("https://avatars.fastly.steamstatic.com/abc_full.jpg", avatarUrl);
    }

    [Fact]
    public void ParseSteamProfileXml_RejectsDtdAndInvalidXml()
    {
        const string dtdXml = """
            <!DOCTYPE foo [ <!ENTITY xxe SYSTEM "file:///c:/windows/win.ini"> ]>
            <profile><steamID>&xxe;</steamID></profile>
            """;

        var (persona, avatarUrl) = SteamAvatarService.ParseSteamProfileXml(dtdXml);
        Assert.Null(persona);
        Assert.Null(avatarUrl);
    }

    [Fact]
    public void IsAllowedSteamAvatarUrl_ValidatesHostAndScheme()
    {
        Assert.True(SteamAvatarService.IsAllowedSteamAvatarUrl("https://avatars.fastly.steamstatic.com/abc_full.jpg"));
        Assert.True(SteamAvatarService.IsAllowedSteamAvatarUrl("https://avatars.steamstatic.com/abc.jpg"));
        Assert.True(SteamAvatarService.IsAllowedSteamAvatarUrl("https://steamcdn-a.akamaihd.net/steamcommunity/public/images/avatars/ab/abc.jpg"));

        Assert.False(SteamAvatarService.IsAllowedSteamAvatarUrl("http://avatars.steamstatic.com/abc.jpg"));
        Assert.False(SteamAvatarService.IsAllowedSteamAvatarUrl("https://evil.example.com/avatar.jpg"));
        Assert.False(SteamAvatarService.IsAllowedSteamAvatarUrl("file:///C:/secret.jpg"));
    }

    [Fact]
    public void IsUe58PatchApplied_DetectsUnpatchedAndPatchedIni()
    {
        string ue4ssDir = Path.Combine(_tempDir, "PUKEY_GODDESS_SHOT_TRICK", "Binaries", "Win64", "ue4ss");
        Directory.CreateDirectory(ue4ssDir);
        string iniPath = Path.Combine(ue4ssDir, "UE4SS-settings.ini");

        File.WriteAllText(iniPath, """
            [Hooks]
            HookProcessInternal = 1
            HookProcessLocalScriptFunction = 1
            HookBeginPlay = 1
            HookEndPlay = 1
            HookAActorTick = 1
            [Debug]
            ConsoleEnabled = 1
            GuiConsoleEnabled = 1
            GuiConsoleVisible = 1
            """);

        Assert.False(GameModInstaller.IsUe58PatchApplied(_tempDir));

        GameModInstaller.ConfigureUe4ssConsole(_tempDir, showConsole: false, _ => { });

        Assert.True(GameModInstaller.IsUe58PatchApplied(_tempDir));
    }
}
