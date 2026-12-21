using System.Net;
using System.Net.Sockets;
using PukeyLauncher;

namespace PukeyLauncher.Tests;

public sealed class LanVerificationAndUpdaterTests : IDisposable
{
    private readonly string _tempDir;

    public LanVerificationAndUpdaterTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "PukeyLauncherTests_" + Guid.NewGuid().ToString("N")[..8]);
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
            // Ignore cleanup races.
        }
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private string CreateTempFile(string relativeName, string content)
    {
        string full = Path.Combine(_tempDir, relativeName);
        string? dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(full, content);
        return full;
    }

    [Fact]
    public async Task LanSyncServer_ServesManifest_AndRejectsFileDownloads()
    {
        string sidecar = CreateTempFile("host/PukeySidecar.Cli.exe", "host-sidecar-bytes");
        string lua = CreateTempFile("host/main.lua", "-- host lua");
        string dll = CreateTempFile("host/pukey_steam.dll", "host-dll-bytes");
        int port = GetFreeTcpPort();

        using var server = new LanSyncServer(
            port: port,
            protocolVersion: 0,
            modVersion: "0.1.2",
            getSidecarPath: () => sidecar,
            getMainLuaPath: () => lua,
            log: _ => { },
            getSteamDllPath: () => dll);
        server.Start();

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        using var manifestResp = await http.GetAsync($"http://127.0.0.1:{port}/manifest.json");
        Assert.Equal(HttpStatusCode.OK, manifestResp.StatusCode);

        // Executable and script download endpoints must NOT exist (security requirement).
        using var exeResp = await http.GetAsync($"http://127.0.0.1:{port}/files/PukeySidecar.Cli.exe");
        Assert.Equal(HttpStatusCode.NotFound, exeResp.StatusCode);

        using var luaResp = await http.GetAsync($"http://127.0.0.1:{port}/files/main.lua");
        Assert.Equal(HttpStatusCode.NotFound, luaResp.StatusCode);
    }

    [Fact]
    public async Task LanSyncClient_MatchingVersionAndHashes_IsCompatible()
    {
        string hostSidecar = CreateTempFile("host/PukeySidecar.Cli.exe", "identical-sidecar");
        string hostLua = CreateTempFile("host/main.lua", "identical-lua");
        string guestSidecar = CreateTempFile("guest/PukeySidecar.Cli.exe", "identical-sidecar");
        string guestLua = CreateTempFile("guest/main.lua", "identical-lua");
        int port = GetFreeTcpPort();

        using var server = new LanSyncServer(
            port: port,
            protocolVersion: 0,
            modVersion: "0.1.2",
            getSidecarPath: () => hostSidecar,
            getMainLuaPath: () => hostLua,
            log: _ => { });
        server.Start();

        var result = await LanSyncClient.VerifyWithHostAsync(
            hostIp: "127.0.0.1",
            syncPort: port,
            localProtocolVersion: 0,
            localModVersion: "0.1.2",
            localSidecarExePath: guestSidecar,
            localMainLuaPath: guestLua,
            log: _ => { },
            ct: CancellationToken.None);

        Assert.True(result.Reachable);
        Assert.True(result.Compatible);
        Assert.Empty(result.Mismatches);
        Assert.Equal("0.1.2", result.HostModVersion);
        Assert.Equal(0, result.HostProtocolVersion);
    }

    [Fact]
    public async Task LanSyncClient_MismatchedVersionOrProtocol_IsIncompatible()
    {
        string hostSidecar = CreateTempFile("host/PukeySidecar.Cli.exe", "same-bytes");
        string hostLua = CreateTempFile("host/main.lua", "same-lua");
        string guestSidecar = CreateTempFile("guest/PukeySidecar.Cli.exe", "same-bytes");
        string guestLua = CreateTempFile("guest/main.lua", "same-lua");
        int port = GetFreeTcpPort();

        using var server = new LanSyncServer(
            port: port,
            protocolVersion: 1,
            modVersion: "0.2.0",
            getSidecarPath: () => hostSidecar,
            getMainLuaPath: () => hostLua,
            log: _ => { });
        server.Start();

        var result = await LanSyncClient.VerifyWithHostAsync(
            hostIp: "127.0.0.1",
            syncPort: port,
            localProtocolVersion: 0,
            localModVersion: "0.1.1",
            localSidecarExePath: guestSidecar,
            localMainLuaPath: guestLua,
            log: _ => { },
            ct: CancellationToken.None);

        Assert.True(result.Reachable);
        Assert.False(result.Compatible);
        Assert.Contains(result.Mismatches, m => m.Contains("protocolVersion"));
        Assert.Contains(result.Mismatches, m => m.Contains("modVersion"));
    }

    [Fact]
    public async Task LanSyncClient_MismatchedFileHash_IsIncompatible_AndDoesNotOverwriteLocalFiles()
    {
        string hostSidecar = CreateTempFile("host/PukeySidecar.Cli.exe", "host-sidecar-v2");
        string hostLua = CreateTempFile("host/main.lua", "-- host lua v2");
        string guestSidecar = CreateTempFile("guest/PukeySidecar.Cli.exe", "guest-sidecar-original");
        string guestLua = CreateTempFile("guest/main.lua", "-- guest lua original");
        int port = GetFreeTcpPort();

        using var server = new LanSyncServer(
            port: port,
            protocolVersion: 0,
            modVersion: "0.1.1",
            getSidecarPath: () => hostSidecar,
            getMainLuaPath: () => hostLua,
            log: _ => { });
        server.Start();

        var result = await LanSyncClient.VerifyWithHostAsync(
            hostIp: "127.0.0.1",
            syncPort: port,
            localProtocolVersion: 0,
            localModVersion: "0.1.1",
            localSidecarExePath: guestSidecar,
            localMainLuaPath: guestLua,
            log: _ => { },
            ct: CancellationToken.None);

        Assert.True(result.Reachable);
        Assert.False(result.Compatible);
        Assert.Contains(result.Mismatches, m => m.Contains("PukeySidecar.Cli.exe"));
        Assert.Contains(result.Mismatches, m => m.Contains("main.lua"));

        // Local guest files must remain untouched.
        Assert.Equal("guest-sidecar-original", File.ReadAllText(guestSidecar));
        Assert.Equal("-- guest lua original", File.ReadAllText(guestLua));
    }

    [Fact]
    public async Task LanSyncClient_UnreachablePort_ReturnsNotReachable()
    {
        int unusedPort = GetFreeTcpPort();
        string guestSidecar = CreateTempFile("guest/PukeySidecar.Cli.exe", "guest-sidecar");
        string guestLua = CreateTempFile("guest/main.lua", "-- guest lua");

        var result = await LanSyncClient.VerifyWithHostAsync(
            hostIp: "127.0.0.1",
            syncPort: unusedPort,
            localProtocolVersion: 0,
            localModVersion: "0.1.1",
            localSidecarExePath: guestSidecar,
            localMainLuaPath: guestLua,
            log: _ => { },
            ct: CancellationToken.None);

        Assert.False(result.Reachable);
        Assert.False(result.Compatible);
    }

    [Fact]
    public void GitHubUpdater_ParseSha256FromChecksums_HandlesStandardAndBinaryFormats()
    {
        const string hash1 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        const string hash2 = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";

        string checksums = $"""
            # Component SHA-256 checksums
            {hash1}  PUKEY_Online_v0.1.2_release.zip
            {hash2} *other_asset.zip
            short_invalid_hash  broken.zip
            """;

        Assert.Equal(hash1, GitHubUpdater.ParseSha256FromChecksums(checksums, "PUKEY_Online_v0.1.2_release.zip"));
        Assert.Equal(hash1, GitHubUpdater.ParseSha256FromChecksums(checksums, "pukey_online_v0.1.2_release.zip"));
        Assert.Equal(hash2, GitHubUpdater.ParseSha256FromChecksums(checksums, "other_asset.zip"));
        Assert.Null(GitHubUpdater.ParseSha256FromChecksums(checksums, "broken.zip"));
        Assert.Null(GitHubUpdater.ParseSha256FromChecksums(checksums, "missing.zip"));
    }
}
