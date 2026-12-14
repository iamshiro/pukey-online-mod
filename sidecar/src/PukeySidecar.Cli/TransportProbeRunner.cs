using System.Diagnostics;
using System.Net;
using PukeySidecar.Core;

namespace PukeySidecar.Cli;

/// <summary>
/// Standalone two-PC network transport probe for IAM-14.
/// Verifies ChoiceRequested -> ChooseGlass -> GlassSelected exchange over WebSocket Relay or TCP
/// without requiring Unreal Engine to be running.
/// </summary>
public static class TransportProbeRunner
{
    public static int RunHost(string[] args)
    {
        string? relayUrl = null;
        string? roomId = null;
        int port = 7777;
        int timeoutSec = 60;
        IPAddress bindAddress = IPAddress.Any;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--relay" when i + 1 < args.Length:
                    relayUrl = args[++i];
                    break;
                case "--room" when i + 1 < args.Length:
                    roomId = args[++i];
                    break;
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedPort) && parsedPort > 0:
                    port = parsedPort;
                    i++;
                    break;
                case "--bind" when i + 1 < args.Length && IPAddress.TryParse(args[i + 1], out var parsedIp):
                    bindAddress = parsedIp;
                    i++;
                    break;
                case "--timeout-sec" when i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedSec) && parsedSec > 0:
                    timeoutSec = parsedSec;
                    i++;
                    break;
            }
        }

        IHostPeerTransport transport;
        if (!string.IsNullOrWhiteSpace(relayUrl))
        {
            if (!RelayProtocolConstants.IsValidRoomId(roomId))
            {
                Console.Error.WriteLine("When using --relay, a valid --room <id> is required.");
                return 1;
            }
            transport = new WebSocketJsonlHostTransport(relayUrl, roomId!);
        }
        else
        {
            transport = new TcpJsonlHostServer(bindAddress, port);
        }

        using (transport)
        {
            Console.WriteLine("=== PUKEY Online Transport Probe: HOST (IAM-14) ===");
            transport.Start();
            Console.WriteLine($"Transport: {transport.TransportDescription}");
            Console.WriteLine($"Waiting up to {timeoutSec}s for Guest...");

            var deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
            while (!transport.IsGuestConnected && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(25);
            }

            if (!transport.IsGuestConnected)
            {
                Console.Error.WriteLine("FAIL: Timed out waiting for Guest to connect.");
                return 2;
            }

            var sw = Stopwatch.StartNew();
            var state = new MatchState(matchId: "m1", turn: 7, initialSeq: 11);
            var bridge = new SimulatedBridge();
            var engine = new HostEngine(state, bridge);

            var opened = engine.OpenChoice("c7", PlayerId.B, [0, 1, 2]);
            string reqJson = ProtocolJson.Serialize(opened);
            if (!transport.SendLine(reqJson))
            {
                Console.Error.WriteLine("FAIL: Could not send ChoiceRequested.");
                return 3;
            }
            Console.WriteLine($"[HOST -> GUEST] {reqJson}");

            string? guestLine = null;
            while (DateTime.UtcNow < deadline)
            {
                if (transport.TryDequeueLine(out var line))
                {
                    guestLine = line;
                    break;
                }
                Thread.Sleep(10);
            }

            if (guestLine is null)
            {
                Console.Error.WriteLine("FAIL: Timed out waiting for ChooseGlass from Guest.");
                return 4;
            }

            Console.WriteLine($"[GUEST -> HOST] {guestLine}");
            var cmdRes = engine.HandleChooseGlass(PlayerId.B, guestLine);
            if (!cmdRes.Accepted)
            {
                Console.Error.WriteLine($"FAIL: HostEngine rejected ChooseGlass ({cmdRes.Status}: {cmdRes.Reason}).");
                return 5;
            }

            var pending = bridge.ConfirmPending();
            var confirmRes = engine.HandleBridgeConfirmation(pending.Key, pending.Slot);
            if (!confirmRes.Accepted || engine.EmittedGlassSelected.Count != 1)
            {
                Console.Error.WriteLine($"FAIL: Confirmation failed ({confirmRes.Status}: {confirmRes.Reason}).");
                return 6;
            }

            string selectedJson = ProtocolJson.Serialize(engine.EmittedGlassSelected[0]);
            if (!transport.SendLine(selectedJson))
            {
                Console.Error.WriteLine("FAIL: Could not send GlassSelected.");
                return 7;
            }

            sw.Stop();
            Console.WriteLine($"[HOST -> GUEST] {selectedJson}");
            Console.WriteLine($"PASS (HOST): ChoiceRequested -> ChooseGlass -> GlassSelected (seq={engine.State.Seq}) completed in {sw.ElapsedMilliseconds} ms.");
            // Give relay/TCP a brief moment to flush the final frame before closing.
            Thread.Sleep(200);
            return 0;
        }
    }

    public static int RunGuest(string[] args)
    {
        string? relayUrl = null;
        string? roomId = null;
        string connectEndpoint = "127.0.0.1:7777";
        int slot = 1;
        int timeoutSec = 60;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--relay" when i + 1 < args.Length:
                    relayUrl = args[++i];
                    break;
                case "--room" when i + 1 < args.Length:
                    roomId = args[++i];
                    break;
                case "--connect" when i + 1 < args.Length:
                    connectEndpoint = args[++i];
                    break;
                case "--slot" when i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedSlot):
                    slot = parsedSlot;
                    i++;
                    break;
                case "--timeout-sec" when i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedSec) && parsedSec > 0:
                    timeoutSec = parsedSec;
                    i++;
                    break;
            }
        }

        bool useRelay = !string.IsNullOrWhiteSpace(relayUrl);
        IGuestPeerTransport transport;
        if (useRelay)
        {
            if (!RelayProtocolConstants.IsValidRoomId(roomId))
            {
                Console.Error.WriteLine("When using --relay, a valid --room <id> is required.");
                return 1;
            }
            var ws = new WebSocketJsonlGuestTransport(relayUrl!, roomId!);
            ws.Connect();
            transport = ws;
        }
        else
        {
            int colon = connectEndpoint.LastIndexOf(':');
            if (colon <= 0 || !int.TryParse(connectEndpoint[(colon + 1)..], out int port))
            {
                Console.Error.WriteLine($"Invalid --connect '{connectEndpoint}'. Expected host:port.");
                return 1;
            }
            string host = connectEndpoint[..colon].Trim('[', ']');
            var tcp = new TcpJsonlGuestClient();
            tcp.Connect(host, port);
            transport = tcp;
        }

        using (transport)
        {
            Console.WriteLine("=== PUKEY Online Transport Probe: GUEST (IAM-14) ===");
            Console.WriteLine($"Transport: {transport.TransportDescription}");

            var deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
            string? reqLine = null;
            while (DateTime.UtcNow < deadline)
            {
                if (transport.TryDequeueLine(out var line))
                {
                    reqLine = line;
                    break;
                }
                Thread.Sleep(10);
            }

            if (reqLine is null)
            {
                Console.Error.WriteLine("FAIL: Timed out waiting for ChoiceRequested from Host.");
                return 2;
            }

            Console.WriteLine($"[HOST -> GUEST] {reqLine}");
            var parsedReq = ProtocolJson.ParseChoiceRequested(reqLine);
            if (!parsedReq.IsValid || parsedReq.Value is null)
            {
                Console.Error.WriteLine($"FAIL: Invalid ChoiceRequested ({parsedReq.ErrorReason}).");
                return 3;
            }

            var sw = Stopwatch.StartNew();
            var chooseCmd = new ChooseGlassCommand(
                V: ProtocolConstants.Version,
                Type: ProtocolConstants.TypeChooseGlass,
                Match: parsedReq.Value.Match,
                Turn: parsedReq.Value.Turn,
                Choice: parsedReq.Value.Choice,
                Slot: slot);
            string cmdJson = ProtocolJson.Serialize(chooseCmd);
            if (!transport.SendLine(cmdJson))
            {
                Console.Error.WriteLine("FAIL: Could not send ChooseGlass.");
                return 4;
            }
            Console.WriteLine($"[GUEST -> HOST] {cmdJson}");

            string? confirmLine = null;
            while (DateTime.UtcNow < deadline)
            {
                if (transport.TryDequeueLine(out var line))
                {
                    confirmLine = line;
                    break;
                }
                Thread.Sleep(10);
            }

            if (confirmLine is null)
            {
                Console.Error.WriteLine("FAIL: Timed out waiting for GlassSelected confirmation.");
                return 5;
            }

            sw.Stop();
            Console.WriteLine($"[HOST -> GUEST] {confirmLine}");
            var parsedSel = ProtocolJson.ParseGlassSelected(confirmLine);
            if (!parsedSel.IsValid || parsedSel.Value is null || parsedSel.Value.Slot != slot)
            {
                Console.Error.WriteLine($"FAIL: Unexpected confirmation ({parsedSel.ErrorReason ?? "slot_mismatch"}).");
                return 6;
            }

            Console.WriteLine($"PASS (GUEST): Received GlassSelected (actor={parsedSel.Value.Actor}, slot={parsedSel.Value.Slot}, seq={parsedSel.Value.Seq}) RTT={sw.ElapsedMilliseconds} ms.");
            return 0;
        }
    }
}
