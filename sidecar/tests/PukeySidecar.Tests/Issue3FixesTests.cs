using System.Net;
using System.Text.Json;
using PukeySidecar.Core;
using Xunit;

namespace PukeySidecar.Tests;

public sealed class Issue3FixesTests
{
    private static string CreateTempDir(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"pukey_i3_{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteBridgeInbound(string ipcDir, string fileName, string json)
    {
        string dir = Path.Combine(ipcDir, "to_sidecar");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, fileName), json);
    }

    private static List<JsonDocument> ReadBridgeOutbound(string ipcDir)
    {
        string dir = Path.Combine(ipcDir, "to_bridge");
        if (!Directory.Exists(dir)) return new();
        var docs = new List<JsonDocument>();
        foreach (string file in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            docs.Add(JsonDocument.Parse(File.ReadAllText(file)));
            File.Delete(file);
        }
        return docs;
    }

    private static void PumpUntil(Func<bool> condition, Action pump, int timeoutMs = 4000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            pump();
            if (condition()) return;
            Thread.Sleep(15);
        }
    }

    [Fact]
    public void InteractiveReconnect_OnExistingGuestSession_ReopensTcpSocketAndResumesMatch()
    {
        string dirA = CreateTempDir("recA");
        string dirB = CreateTempDir("recB");
        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m1", turn: 1, initialSeq: 0,
                ipcDir: dirA, bindAddress: IPAddress.Loopback, port: 0, clearSpool: true);
            using var guest = new TwoCopyGuestSession(dirB, clearSpool: true)
            {
                RequireBridgeReadyForRemoteExecute = false,
            };

            host.Start();
            guest.Connect("127.0.0.1", host.BoundPort);

            PumpUntil(() => host.Server.IsGuestConnected, () => { host.Tick(); guest.Tick(); });

            WriteBridgeInbound(dirA, "000_ready.json",
                """{"v":0,"type":"BridgeReady","match":"m1","turn":1,"choice":"c1","slots":[0,1,2],"busy":-1,"boardHash":"h1"}""");
            host.Tick();

            host.OpenInitialChoice("c1", PlayerId.B, [0, 1, 2]);

            PumpUntil(() => guest.LastChoiceRequestedForB?.Choice == "c1", () => { host.Tick(); guest.Tick(); });
            Assert.True(guest.SendChooseGlass(1));

            PumpUntil(() => ReadBridgeOutbound(dirA).Count > 0, () => { host.Tick(); guest.Tick(); });
            WriteBridgeInbound(dirA, "001_conf.json",
                """{"v":0,"type":"BridgeConfirmed","match":"m1","turn":1,"choice":"c1","slot":1,"glass":"BP_Glass_C_1","ended":true}""");

            PumpUntil(() => guest.LastSeq == 1 && host.Engine.State.Seq == 1, () => { host.Tick(); guest.Tick(); });

            // Force TCP drop while keeping the same TwoCopyGuestSession instance alive (interactive CLI scenario).
            ((TcpJsonlHostServer)host.Server).DropGuest();
            PumpUntil(() => host.IsPaused && guest.IsPaused && !guest.Client.IsConnected,
                () => { host.Tick(); guest.Tick(); });

            Assert.True(host.IsPaused);
            Assert.True(guest.IsPaused);
            Assert.False(guest.Client.IsConnected);

            // Reconnect on the SAME guest session (recreates TcpClient inside TcpJsonlGuestClient.Connect).
            guest.ConnectForReconnect("127.0.0.1", host.BoundPort, guest.LastMatchId!, guest.LastSeq);

            PumpUntil(() => !host.IsPaused && !guest.IsPaused && guest.LastReconnectAccepted is not null,
                () => { host.Tick(); guest.Tick(); });

            Assert.True(guest.Client.IsConnected);
            Assert.False(host.IsPaused);
            Assert.False(guest.IsPaused);
            Assert.Equal("m1", guest.LastReconnectAccepted!.Match);
            Assert.Equal(1, guest.LastReconnectAccepted.Seq);
        }
        finally
        {
            try { Directory.Delete(dirA, true); } catch { }
            try { Directory.Delete(dirB, true); } catch { }
        }
    }

    [Fact]
    public void TwoHands_GuestAndHost_KeyCollision_DoesNotDuplicateBridgeExecuteKey()
    {
        string dirA = CreateTempDir("thA");
        string dirB = CreateTempDir("thB");
        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m1", turn: 3, initialSeq: 6,
                ipcDir: dirA, bindAddress: IPAddress.Loopback, port: 0, clearSpool: true)
            {
                AllowDirectExtraTwoHandsExecute = true,
            };
            using var guest = new TwoCopyGuestSession(dirB, clearSpool: true)
            {
                RequireBridgeReadyForRemoteExecute = true,
                AllowDirectExtraTwoHandsExecute = true,
            };

            host.Start();
            guest.Connect("127.0.0.1", host.BoundPort);
            PumpUntil(() => host.Server.IsGuestConnected, () => { host.Tick(); guest.Tick(); });

            // Local BridgeReady on Host Copy A has choice="c8", while network ChoiceRequested for B has choice="c7".
            WriteBridgeInbound(dirA, "001_ready.json",
                """{"v":0,"type":"BridgeReady","match":"m1","turn":3,"choice":"c8","slots":[0,1,2],"busy":-1,"boardHash":"h3"}""");
            host.Tick();

            host.OpenInitialChoice("c7", PlayerId.B, [0, 1, 2]);
            PumpUntil(() => guest.LastChoiceRequestedForB?.Choice == "c7", () => { host.Tick(); guest.Tick(); });

            // Guest activates Two Hands and picks slot 2 for c7.
            Assert.True(guest.SendUseTwoHands("m1", 3));
            PumpUntil(() => host.Engine.State.Players[PlayerId.B].IsTwoHandsActive, () => { host.Tick(); guest.Tick(); });

            Assert.True(guest.SendChooseGlass(2));

            List<JsonDocument> firstExec = new();
            PumpUntil(() =>
            {
                firstExec = ReadBridgeOutbound(dirA);
                return firstExec.Count > 0;
            }, () => { host.Tick(); guest.Tick(); });

            string firstBridgeChoice = firstExec[0].RootElement.GetProperty("choice").GetString()!;
            Assert.Equal("c8", firstBridgeChoice);
            Assert.Equal(2, firstExec[0].RootElement.GetProperty("slot").GetInt32());

            // Confirm first glass with bridge key c8 -> Host opens second choice c8 for B.
            WriteBridgeInbound(dirA, "002_conf.json",
                """{"v":0,"type":"BridgeConfirmed","match":"m1","turn":3,"choice":"c8","slot":2,"glass":"BP_Glass_C_2","ended":true}""");

            PumpUntil(() => guest.LastChoiceRequestedForB?.Choice == "c8", () => { host.Tick(); guest.Tick(); });

            // Guest picks second glass (slot 1) for network choice c8.
            Assert.True(guest.SendChooseGlass(1));

            List<JsonDocument> secondExec = new();
            PumpUntil(() =>
            {
                secondExec = ReadBridgeOutbound(dirA);
                return secondExec.Count > 0;
            }, () => { host.Tick(); guest.Tick(); });

            string secondBridgeChoice = secondExec[0].RootElement.GetProperty("choice").GetString()!;
            Assert.NotEqual(firstBridgeChoice, secondBridgeChoice);
            Assert.StartsWith("c8_extra", secondBridgeChoice);
            Assert.Equal(1, secondExec[0].RootElement.GetProperty("slot").GetInt32());

            // Bridge confirms using unique choice key -> Host resolves back to network choice c8!
            WriteBridgeInbound(dirA, "003_conf.json",
                $$"""{"v":0,"type":"BridgeConfirmed","match":"m1","turn":3,"choice":"{{secondBridgeChoice}}","slot":1,"glass":"BP_Glass_C_1","ended":true}""");

            PumpUntil(() => host.Engine.EmittedGlassSelected.Count == 2 && guest.ReceivedGlassSelected.Count == 2,
                () => { host.Tick(); guest.Tick(); });

            Assert.Equal(2, host.Engine.EmittedGlassSelected[0].Slot);
            Assert.Equal(1, host.Engine.EmittedGlassSelected[1].Slot);
        }
        finally
        {
            try { Directory.Delete(dirA, true); } catch { }
            try { Directory.Delete(dirB, true); } catch { }
        }
    }

    [Fact]
    public void RematchAfterMatchEnded_SuppressesStaleSlotLocks_AndStartsCleanNewMatch()
    {
        string dirA = CreateTempDir("remA");
        string dirB = CreateTempDir("remB");
        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m1", turn: 3, initialSeq: 10,
                ipcDir: dirA, bindAddress: IPAddress.Loopback, port: 0, clearSpool: true)
            {
                EnableSlotLockBroadcast = true,
            };
            using var guest = new TwoCopyGuestSession(dirB, clearSpool: true)
            {
                RequireBridgeReadyForRemoteExecute = false,
            };

            host.Start();
            guest.Connect("127.0.0.1", host.BoundPort);
            PumpUntil(() => host.Server.IsGuestConnected, () => { host.Tick(); guest.Tick(); });

            // End match m1 with WinnerA (BustB).
            WriteBridgeInbound(dirA, "001_end.json",
                """{"v":0,"type":"BridgeTurnResolved","match":"m1","turn":3,"choice":"c5","phase":"TurnResolved","playerAlcohol":10,"playerAlcoholMax":18,"bartenderAlcohol":20,"bartenderAlcoholMax":18,"playerBusted":false,"bartenderBusted":true}""");

            PumpUntil(() => host.MatchEnded is not null && guest.ReceivedMatchEnded is not null,
                () => { host.Tick(); guest.Tick(); });

            Assert.True(host.Engine.State.IsMatchEnded);
            int wireCountBeforeStaleSelect = host.SentToGuestWireLines.Count;

            // Player A selects a glass while match is still ended -> must NOT send BridgeLockSlot!
            WriteBridgeInbound(dirA, "002_stale_select.json",
                """{"v":0,"type":"BridgePlayerSelected","match":"m1","turn":3,"choice":"c5","slot":1,"glass":"BP_Glass_C_1","boardHash":"h3"}""");
            host.Tick();
            guest.Tick();

            Assert.Equal(wireCountBeforeStaleSelect, host.SentToGuestWireLines.Count);

            // New table starts on Host Copy A (BridgeBoardState turn=0) -> auto-starts rematch m2!
            WriteBridgeInbound(dirA, "003_new_board.json",
                """{"v":0,"type":"BridgeBoardState","match":"m1","turn":0,"choice":"c1","boardHash":"new_table_0","slots":[{"slot":0,"drinkId":101,"alcohol":5,"multiplier":1.0,"asset":"A"},{"slot":1,"drinkId":102,"alcohol":5,"multiplier":1.0,"asset":"B"},{"slot":2,"drinkId":103,"alcohol":5,"multiplier":1.0,"asset":"C"}]}""");

            PumpUntil(() =>
                host.Engine.State.MatchId == "m2" &&
                !host.Engine.State.IsMatchEnded &&
                guest.LastMatchId == "m2" &&
                guest.ReceivedMatchEnded is null &&
                guest.LastChoiceRequestedForB?.Match == "m2",
                () => { host.Tick(); guest.Tick(); });

            Assert.Equal("m2", host.Engine.State.MatchId);
            Assert.Equal(0, host.Engine.State.Turn);
            Assert.Equal(0, host.Engine.State.Seq);
            Assert.Null(guest.ReceivedMatchEnded);

            // Late command from old match m1 must be rejected without changing m2 seq!
            var lateRes = host.Engine.HandleChooseGlass(PlayerId.B,
                """{"v":0,"type":"ChooseGlass","match":"m1","turn":3,"choice":"c1","slot":0}""");
            Assert.False(lateRes.Accepted);
            Assert.Equal(0, host.Engine.State.Seq);
        }
        finally
        {
            try { Directory.Delete(dirA, true); } catch { }
            try { Directory.Delete(dirB, true); } catch { }
        }
    }
}
