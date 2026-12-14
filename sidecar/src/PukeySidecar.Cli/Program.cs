using System.Text;
using PukeySidecar.Core;

namespace PukeySidecar.Cli;

public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            Console.OutputEncoding = utf8;
            Console.InputEncoding = utf8;
        }
        catch
        {
            // Best effort if redirected handle rejects encoding change.
        }

        if (args.Length > 0 && args[0] == "--live-bridge")
        {
            return LiveBridgeRunner.Run(args[1..]);
        }

        if (args.Length > 0 && args[0] == "--host")
        {
            return TwoCopyRunner.RunHost(args[1..]);
        }

        if (args.Length > 0 && args[0] == "--guest")
        {
            return TwoCopyRunner.RunGuest(args[1..]);
        }

        if (args.Length > 0 && args[0] == "--probe-host")
        {
            return TransportProbeRunner.RunHost(args[1..]);
        }

        if (args.Length > 0 && args[0] == "--probe-guest")
        {
            return TransportProbeRunner.RunGuest(args[1..]);
        }

        string fixturePath = args.Length > 0
            ? args[0]
            : FindFixturePath();

        if (!File.Exists(fixturePath))
        {
            Console.Error.WriteLine($"Fixture not found: {fixturePath}");
            return 1;
        }

        string[] lines = File.ReadAllLines(fixturePath)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrEmpty(l))
            .ToArray();

        if (lines.Length < 3)
        {
            Console.Error.WriteLine("Fixture must contain at least 3 JSONL lines (ChoiceRequested, ChooseGlass, GlassSelected).");
            return 1;
        }

        string choiceRequestedLine = lines[0];
        string chooseGlassLine = lines[1];
        string expectedSelectedLine = lines[2];

        var state = new MatchState(matchId: "m1", turn: 7, initialSeq: 11);
        var bridge = new SimulatedBridge();
        var host = new HostEngine(state, bridge);

        Console.WriteLine("=== PUKEY Online Sidecar Demo (IAM-3 / T01) ===");
        Console.WriteLine($"Fixture: {fixturePath}");

        var opened = host.OpenChoiceFromJson(choiceRequestedLine);
        Console.WriteLine($"[1] ChoiceRequested opened: match={opened.Match}, turn={opened.Turn}, choice={opened.Choice}, actor={opened.Actor}, slots=[{string.Join(",", opened.Slots)}], seq={host.State.Seq}");

        var cmdResult = host.HandleChooseGlass(PlayerId.B, chooseGlassLine);
        Console.WriteLine($"[2] ChooseGlass received from connection B: accepted={cmdResult.Accepted}, status={cmdResult.Status}");
        Console.WriteLine($"    Before confirmation -> BridgeCalls={bridge.CallCount}, GlassSelectedCount={host.EmittedGlassSelected.Count}, seq={host.State.Seq}");

        if (host.EmittedGlassSelected.Count != 0)
        {
            Console.Error.WriteLine("FAIL: GlassSelected was emitted before bridge confirmation!");
            return 2;
        }

        var confirmed = bridge.ConfirmPending();
        var confirmResult = host.HandleBridgeConfirmation(confirmed.Key, confirmed.Slot);
        Console.WriteLine($"[3] Bridge confirmed: status={confirmResult.Status}, slot={confirmed.Slot}");
        Console.WriteLine($"    After confirmation  -> BridgeCalls={bridge.CallCount}, GlassSelectedCount={host.EmittedGlassSelected.Count}, seq={host.State.Seq}");

        if (bridge.CallCount != 1 || host.EmittedGlassSelected.Count != 1 || host.State.Seq != 12)
        {
            Console.Error.WriteLine("FAIL: Unexpected counters after confirmation.");
            return 3;
        }

        string actualSelectedLine = ProtocolJson.Serialize(host.EmittedGlassSelected[0]);
        Console.WriteLine($"[4] Emitted JSON : {actualSelectedLine}");
        Console.WriteLine($"    Expected JSON: {expectedSelectedLine}");

        if (actualSelectedLine != expectedSelectedLine)
        {
            Console.Error.WriteLine("FAIL: Emitted GlassSelected JSON does not match fixture line 3.");
            return 4;
        }

        Console.WriteLine($"[5] View A snapshot: {host.GetSnapshotJson(PlayerId.A)}");
        Console.WriteLine($"    View B snapshot: {host.GetSnapshotJson(PlayerId.B)}");
        Console.WriteLine("PASS: T01 reproduced cleanly (0 events before confirmation, 1 bridge call, 1 GlassSelected with seq=12).");
        return 0;
    }

    private static string FindFixturePath()
    {
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "fixtures", "turn.jsonl");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        return Path.Combine("fixtures", "turn.jsonl");
    }
}
