using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using PukeyRelay;
using PukeySidecar.Core;

namespace PukeySidecar.Tests;

public sealed class RoomLobbyTests : IDisposable
{
    private const string Code = "ABC123";
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private static async Task Until(Func<bool> done, Action tick)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!done())
        {
            tick();
            await Task.Delay(10, limit.Token);
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task PairSurvivesThirdAndReplacementRequiresTwoReady(bool web, bool leave)
    {
        await using var relay = new PukeyRelayServer(IPAddress.Loopback, 0);
        if (web) await relay.StartAsync();
        IHostPeerTransport transport = web ? new WebSocketJsonlHostTransport(relay.BoundWsBaseUrl, Code)
            : new TcpJsonlHostServer(IPAddress.Loopback, 0);
        using var host = new TwoCopyHostSession("m1", 0, 0, Path.Combine(_root, "a"), transport);
        var a = host.EnableLobby(Code);
        host.Start();
        TwoCopyGuestSession Guest(string id)
        {
            IGuestPeerTransport client = web ? new WebSocketJsonlGuestTransport(relay.BoundWsBaseUrl, Code)
                : new TcpJsonlGuestClient();
            var guest = new TwoCopyGuestSession(Path.Combine(_root, id), client);
            guest.EnableLobby(Code);
            if (web) guest.ConnectRelay();
            else guest.Connect("127.0.0.1", host.BoundPort);
            return guest;
        }

        using (var first = Guest("b"))
        {
            void Pump() { host.Tick(); first.Tick(); }
            await Until(() => first.Lobby!.GuestConnected, Pump);
            Assert.False(first.SendCheckGlass(0, "m1", 0));
            Assert.False(host.SubmitLocalPlayerASelection(1).Accepted);
            Assert.True(first.Lobby!.Ready(true));
            await Until(() => a.GuestReady, Pump);
            Assert.False(a.HostReady);
            Assert.False(a.MatchStarted);
            if (web)
            {
                using var third = new WebSocketJsonlGuestTransport(relay.BoundWsBaseUrl, Code);
                Assert.Contains("409", Assert.Throws<WebSocketException>(third.Connect).Message);
            }
            else
            {
                using var third = Guest("c");
                await Until(() => third.Lobby!.Reason == "room_full", third.Tick);
            }
            Assert.True(first.Lobby.Ready(false));
            await Until(() => !a.GuestReady, Pump);
            a.Ready(true);
            Assert.False(a.MatchStarted);
            if (leave)
            {
                first.Lobby.Leave();
                await Until(() => !a.GuestConnected, Pump);
            }
        }
        await Until(() => !transport.IsGuestConnected && !a.GuestConnected, host.Tick);
        Assert.False(a.HostReady || a.GuestReady);
        using var second = Guest("d");
        var frames = new ConcurrentQueue<string>();
        second.Client.OnLineReceived += frames.Enqueue;
        void Tick() { host.Tick(); second.Tick(); }
        await Until(() => second.Lobby!.GuestConnected, Tick);
        a.Ready(true);
        Assert.False(a.MatchStarted);
        second.Lobby!.Ready(true);
        second.Lobby.Ready(true);
        await Until(() => second.Lobby.MatchStarted, Tick);
        Assert.False(a.Ready(true));
        host.OpenInitialChoice("c1", PlayerId.B, [0, 1, 2]);
        await Until(() => second.LastChoiceRequestedForB != null, Tick);
        Assert.Single(frames, f => ProtocolJson.PeekMessageType(f) == "MatchStarted");
        Assert.True(second.SendChooseGlass(1));
        await Until(() => host.Engine.State.ActiveChoice?.ReservedSlot == 1, Tick);
    }

    [Theory]
    [InlineData("ABC123", "old", 0, "version_mismatch")]
    [InlineData("ABC123", RoomLobby.CurrentMod, 1, "version_mismatch")]
    [InlineData("BAD", RoomLobby.CurrentMod, 0, "invalid_code")]
    public async Task RejectsIncompatibleJoin(string code, string mod, int protocol, string reason)
    {
        using var host = new TwoCopyHostSession("m1", 0, 0, _root, IPAddress.Loopback, 0);
        var lobby = host.EnableLobby(Code);
        host.Start();
        using var guest = new TcpJsonlGuestClient();
        guest.Connect("127.0.0.1", host.BoundPort);
        guest.SendLine(JsonSerializer.Serialize(new { v = 0, type = "RoomJoin", roomCode = code,
            modVersion = mod, protocolVersion = protocol, playerName = "B" }));
        string line = "";
        await Until(() => guest.TryDequeueLine(out line!), host.Tick);
        using var doc = JsonDocument.Parse(line);
        Assert.Equal("RoomRejected", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(reason, doc.RootElement.GetProperty("reason").GetString());
        Assert.False(lobby.GuestConnected || lobby.MatchStarted);
    }

    [Fact]
    public async Task RelayRejectedGuestReleasesSlotWithoutLeaving()
    {
        await using var relay = new PukeyRelayServer(IPAddress.Loopback, 0);
        await relay.StartAsync();
        using var host = new TwoCopyHostSession("m1", 0, 0, _root,
            new WebSocketJsonlHostTransport(relay.BoundWsBaseUrl, Code));
        var lobby = host.EnableLobby(Code);
        host.Start();
        using var guest = new TwoCopyGuestSession(Path.Combine(_root, "b"),
            new WebSocketJsonlGuestTransport(relay.BoundWsBaseUrl, Code));
        var rejected = guest.EnableLobby(Code, "old");
        guest.ConnectRelay();
        await Until(() => rejected.Reason == "version_mismatch" && !host.Server.IsGuestConnected,
            () => { host.Tick(); guest.Tick(); });
        Assert.False(lobby.MatchStarted);
        using var replacement = new WebSocketJsonlGuestTransport(relay.BoundWsBaseUrl, Code);
        replacement.Connect();
        await Until(() => host.Server.IsGuestConnected, host.Tick);
    }

    [Fact]
    public async Task T07_OnlyLobbyFieldsBeforeFirstChoice()
    {
        using var host = new TwoCopyHostSession("m1", 0, 0, _root, IPAddress.Loopback, 0);
        var a = host.EnableLobby(Code);
        var frames = new ConcurrentQueue<string>();
        host.Server.OnLineReceived += frames.Enqueue;
        host.Start();
        using var guest = new TwoCopyGuestSession(Path.Combine(_root, "b"));
        guest.Client.OnLineReceived += frames.Enqueue;
        var b = guest.EnableLobby(Code);
        guest.Connect("127.0.0.1", host.BoundPort);
        void Tick() { host.Tick(); guest.Tick(); }
        await Until(() => b.GuestConnected, Tick);
        a.Ready(true);
        b.Ready(true);
        await Until(() => b.MatchStarted, Tick);
        b.Leave();
        await Until(() => !a.GuestConnected, Tick);
        foreach (var frame in frames)
        {
            using var json = JsonDocument.Parse(frame);
            string fields = json.RootElement.GetProperty("type").GetString() switch
            {
                "RoomJoin" => "modVersion protocolVersion playerName",
                "RoomReady" => "ready",
                "RoomLeave" => "",
                "RoomState" => "hostConnected guestConnected hostReady guestReady matchStarted modVersion",
                "MatchStarted" => "match modVersion",
                _ => throw new InvalidDataException()
            };
            Assert.Equal(("v type roomCode " + fields).Trim().Split(' ').Order(),
                json.RootElement.EnumerateObject().Select(p => p.Name).Order());
        }
    }
}
