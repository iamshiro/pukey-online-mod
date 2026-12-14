using PukeySidecar.Core;

namespace PukeySidecar.Cli;

public static class LiveBridgeRunner
{
    public static int Run(string[] args)
    {
        string? ipcDir = null;
        int timeoutMs = 4000;
        bool clearSpool = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--ipc-dir" when i + 1 < args.Length:
                    ipcDir = args[++i];
                    break;
                case "--timeout-ms" when i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedMs) && parsedMs > 0:
                    timeoutMs = parsedMs;
                    i++;
                    break;
                case "--clear-spool":
                    clearSpool = true;
                    break;
            }
        }

        var adapter = new FileSpoolBridgeAdapter(
            ipcRootDirectory: ipcDir,
            confirmationTimeout: TimeSpan.FromMilliseconds(timeoutMs));

        if (clearSpool)
        {
            adapter.ClearSpool();
        }

        var sync = new object();
        HostEngine? host = null;
        ChoiceKey? lastChoiceKey = null;
        int lastSentSlot = 1;
        bool dropNextConfirmation = false;

        Console.WriteLine("=== PUKEY Online Sidecar Live-Bridge Mode (IAM-8 / T01-T06) ===");
        Console.WriteLine($"IPC root    : {adapter.IpcRootDirectory}");
        Console.WriteLine($"to_bridge   : {adapter.ToBridgeDirectory}");
        Console.WriteLine($"to_sidecar  : {adapter.ToSidecarDirectory}");
        Console.WriteLine($"Confirm T/O : {adapter.ConfirmationTimeout.TotalMilliseconds:F0} ms");
        Console.WriteLine("Waiting for BridgeReady from UE4SS PukeyBridge (press F6 in game)...");
        PrintHelp();

        using var cts = new CancellationTokenSource();
        var pollTask = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    lock (sync)
                    {
                        var records = adapter.PollInbound();
                        foreach (var record in records)
                        {
                            if (record.Message is null)
                            {
                                Console.WriteLine($"[IPC] Ignored malformed file {record.FileName}: {record.ParseError}");
                                continue;
                            }

                            if (record.Message is BridgeReadyMessage ready)
                            {
                                host = HandleBridgeReady(host, adapter, ready);
                                lastChoiceKey = ready.Key;
                                continue;
                            }

                            if (host is null)
                            {
                                Console.WriteLine($"[IPC] Received {record.Message.Type} before BridgeReady; ignored.");
                                continue;
                            }

                            if (dropNextConfirmation && record.Message is BridgeConfirmedMessage dropped)
                            {
                                dropNextConfirmation = false;
                                Console.WriteLine($"[T06] SIMULATED DROP of BridgeConfirmed ({dropped.Match}/{dropped.Turn}/{dropped.Choice} slot={dropped.Slot}). Waiting for timeout -> Reconciling...");
                                continue;
                            }

                            int prevEvents = host.EmittedGlassSelected.Count;
                            var outcome = adapter.ApplyInbound(host, record);
                            Console.WriteLine($"[IPC] {record.Message.Type} ({record.Message.Match}/{record.Message.Turn}/{record.Message.Choice}) -> {outcome.Action}");

                            if (host.EmittedGlassSelected.Count > prevEvents)
                            {
                                var ev = host.EmittedGlassSelected[^1];
                                Console.WriteLine($"[HOST] GlassSelected: {ProtocolJson.Serialize(ev)}");
                                Console.WriteLine($"       Counters: BridgeCalls={adapter.CallCount}, ReconcileCalls={adapter.ReconcileCount}, seq={host.State.Seq}");
                            }

                            if (outcome.ReopenedChoice is not null)
                            {
                                Console.WriteLine($"[HOST] Reopened ChoiceRequested: {ProtocolJson.Serialize(outcome.ReopenedChoice)}");
                            }
                        }

                        if (host is not null && adapter.CheckConfirmationTimeout(host))
                        {
                            var active = host.State.ActiveChoice;
                            Console.WriteLine($"[TIMEOUT] Confirmation timed out -> state={active?.State}, phase={host.State.Phase}. Sent BridgeReconcile (BridgeCalls={adapter.CallCount}, ReconcileCalls={adapter.ReconcileCount}).");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[IPC ERROR] {ex.Message}");
                }

                Thread.Sleep(40);
            }
        }, cts.Token);

        while (true)
        {
            string? line = Console.ReadLine();
            if (line is null)
                break;

            string trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed))
                continue;

            string[] parts = trimmed.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            string cmd = parts[0].ToLowerInvariant();

            if (cmd is "quit" or "exit")
                break;

            lock (sync)
            {
                switch (cmd)
                {
                    case "help":
                        PrintHelp();
                        break;

                    case "status":
                        PrintStatus(host, adapter, dropNextConfirmation);
                        break;

                    case "clear":
                        adapter.ClearSpool();
                        Console.WriteLine("[IPC] Cleared to_bridge/ and to_sidecar/.");
                        break;

                    case "drop-next":
                        dropNextConfirmation = true;
                        Console.WriteLine("[T06] Armed: next BridgeConfirmed from bridge will be dropped to test timeout + reconciliation.");
                        break;

                    case "b":
                        if (parts.Length < 2 || !int.TryParse(parts[1], out int bSlot))
                        {
                            Console.WriteLine("Usage: b <slot>");
                            break;
                        }
                        if (host is null || host.State.ActiveChoice is null)
                        {
                            Console.WriteLine("[WARN] No active choice yet. Wait for BridgeReady from game.");
                            break;
                        }
                        {
                            var key = host.State.ActiveChoice.Key;
                            lastChoiceKey = key;
                            lastSentSlot = bSlot;
                            string json = BuildChooseGlassJson(key, bSlot);
                            var res = host.HandleChooseGlass(PlayerId.B, json);
                            Console.WriteLine($"[T01/B] ChooseGlass slot={bSlot} -> accepted={res.Accepted}, status={res.Status}, reason={res.Reason ?? "-"}");
                            Console.WriteLine($"        BridgeCalls={adapter.CallCount}, EmittedGlassSelected={host.EmittedGlassSelected.Count}, seq={host.State.Seq}");
                        }
                        break;

                    case "dup":
                        if (host is null || lastChoiceKey is null)
                        {
                            Console.WriteLine("[WARN] No choice key recorded yet.");
                            break;
                        }
                        {
                            int dupSlot = parts.Length >= 2 && int.TryParse(parts[1], out int parsedDup) ? parsedDup : lastSentSlot;
                            string json = BuildChooseGlassJson(lastChoiceKey, dupSlot);
                            var res = host.HandleChooseGlass(PlayerId.B, json);
                            Console.WriteLine($"[T02/DUP] ChooseGlass key=({lastChoiceKey.Match},{lastChoiceKey.Turn},{lastChoiceKey.Choice}) slot={dupSlot} -> accepted={res.Accepted}, status={res.Status}, reason={res.Reason ?? "-"}");
                            Console.WriteLine($"          BridgeCalls={adapter.CallCount}, EmittedGlassSelected={host.EmittedGlassSelected.Count}, seq={host.State.Seq}");
                        }
                        break;

                    case "a":
                        if (host is null || host.State.ActiveChoice is null)
                        {
                            Console.WriteLine("[WARN] No active choice yet.");
                            break;
                        }
                        {
                            int aSlot = parts.Length >= 2 && int.TryParse(parts[1], out int parsedA) ? parsedA : host.State.ActiveChoice.AllowedSlots[0];
                            var key = host.State.ActiveChoice.Key;
                            string spoofed = $$"""{"v":0,"type":"ChooseGlass","match":"{{key.Match}}","turn":{{key.Turn}},"choice":"{{key.Choice}}","actor":"B","slot":{{aSlot}}}""";
                            var res = host.HandleChooseGlass(PlayerId.A, spoofed);
                            Console.WriteLine($"[T03/A] Spoofed ChooseGlass from connection A -> accepted={res.Accepted}, status={res.Status}, reason={res.Reason ?? "-"}");
                            Console.WriteLine($"        BridgeCalls={adapter.CallCount}, seq={host.State.Seq}, activeState={host.State.ActiveChoice.State}");
                        }
                        break;

                    case "stale":
                        if (host is null || host.State.ActiveChoice is null)
                        {
                            Console.WriteLine("[WARN] No active choice yet.");
                            break;
                        }
                        {
                            var key = host.State.ActiveChoice.Key;
                            int validSlot = host.State.ActiveChoice.AllowedSlots.Length > 0 ? host.State.ActiveChoice.AllowedSlots[0] : 1;
                            string mode = parts.Length >= 2 ? parts[1].ToLowerInvariant() : "all";
                            if (mode is "match" or "all")
                            {
                                var r = host.HandleChooseGlass(PlayerId.B, BuildChooseGlassJson(key with { Match = "m0" }, validSlot));
                                Console.WriteLine($"[T04/stale match] accepted={r.Accepted}, status={r.Status}, reason={r.Reason}");
                            }
                            if (mode is "turn" or "all")
                            {
                                var r = host.HandleChooseGlass(PlayerId.B, BuildChooseGlassJson(key with { Turn = Math.Max(0, key.Turn - 1) }, validSlot));
                                Console.WriteLine($"[T04/stale turn]  accepted={r.Accepted}, status={r.Status}, reason={r.Reason}");
                            }
                            if (mode is "choice" or "all")
                            {
                                var r = host.HandleChooseGlass(PlayerId.B, BuildChooseGlassJson(key with { Choice = "c0" }, validSlot));
                                Console.WriteLine($"[T04/stale choice] accepted={r.Accepted}, status={r.Status}, reason={r.Reason}");
                            }
                            Console.WriteLine($"[T04] BridgeCalls={adapter.CallCount}, seq={host.State.Seq}, activeState={host.State.ActiveChoice.State}");
                        }
                        break;

                    case "invalid":
                        if (host is null || host.State.ActiveChoice is null)
                        {
                            Console.WriteLine("[WARN] No active choice yet.");
                            break;
                        }
                        {
                            var key = host.State.ActiveChoice.Key;
                            string[] payloads =
                            [
                                $$"""{"v":0,"type":"ChooseGlass","match":"{{key.Match}}","turn":{{key.Turn}},"choice":"{{key.Choice}}","slot":-1}""",
                                $$"""{"v":0,"type":"ChooseGlass","match":"{{key.Match}}","turn":{{key.Turn}},"choice":"{{key.Choice}}","slot":3}""",
                                $$"""{"v":0,"type":"ChooseGlass","match":"{{key.Match}}","turn":{{key.Turn}},"choice":"{{key.Choice}}","slot":1.5}""",
                                $$"""{"v":0,"type":"ChooseGlass","match":"{{key.Match}}","turn":{{key.Turn}},"choice":"{{key.Choice}}","slot":null}""",
                                $$"""{"v":0,"type":"ChooseGlass","match":"{{key.Match}}","turn":{{key.Turn}},"choice":"{{key.Choice}}","slot":"1"}""",
                                $$"""{"v":0,"type":"ChooseGlass","match":"{{key.Match}}","turn":{{key.Turn}},"choice":"{{key.Choice}}"}""",
                            ];
                            foreach (var payload in payloads)
                            {
                                var r = host.HandleChooseGlass(PlayerId.B, payload);
                                Console.WriteLine($"[T05] {payload} -> accepted={r.Accepted}, status={r.Status}, reason={r.Reason}");
                            }
                            Console.WriteLine($"[T05] BridgeCalls={adapter.CallCount}, seq={host.State.Seq}, activeState={host.State.ActiveChoice.State}");
                        }
                        break;

                    case "reconcile":
                        if (host is null || host.State.ActiveChoice is null)
                        {
                            Console.WriteLine("[WARN] No active choice to reconcile.");
                            break;
                        }
                        {
                            var key = host.State.ActiveChoice.Key;
                            host.NotifyBridgeResponseLost(key);
                            adapter.RequestReconcile(key);
                            Console.WriteLine($"[T06] Requested BridgeReconcile for ({key.Match},{key.Turn},{key.Choice}). ReconcileCalls={adapter.ReconcileCount}");
                        }
                        break;

                    case "release":
                        if (host is null || host.State.ActiveChoice is null)
                        {
                            Console.WriteLine("[WARN] No active choice to release.");
                            break;
                        }
                        {
                            var key = host.State.ActiveChoice.Key;
                            adapter.ReleaseAi(key);
                            Console.WriteLine($"[BRIDGE] Sent BridgeReleaseAi for ({key.Match},{key.Turn},{key.Choice}).");
                        }
                        break;

                    case "raw":
                        if (parts.Length < 3 || host is null)
                        {
                            Console.WriteLine("Usage: raw <A|B> <json>");
                            break;
                        }
                        {
                            var sender = parts[1].Equals("A", StringComparison.OrdinalIgnoreCase) ? PlayerId.A : PlayerId.B;
                            var r = host.HandleChooseGlass(sender, parts[2]);
                            Console.WriteLine($"[RAW/{sender}] accepted={r.Accepted}, status={r.Status}, reason={r.Reason ?? "-"}");
                        }
                        break;

                    default:
                        Console.WriteLine($"Unknown command '{cmd}'. Type 'help' for commands.");
                        break;
                }
            }
        }

        cts.Cancel();
        try
        {
            pollTask.Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
            // Ignore cancellation exceptions on exit.
        }

        return 0;
    }

    private static HostEngine HandleBridgeReady(HostEngine? host, FileSpoolBridgeAdapter adapter, BridgeReadyMessage ready)
    {
        if (host is null || host.State.MatchId != ready.Match)
        {
            var state = new MatchState(matchId: ready.Match, turn: ready.Turn, initialSeq: 0);
            host = new HostEngine(state, adapter);
        }

        // If an older choice is still Open (e.g., board changed or previous turn was released), close it cleanly.
        if (host.State.ActiveChoice is { State: ChoiceState.Open } oldOpen)
        {
            oldOpen.State = ChoiceState.Closed;
        }

        // Reset board for the reported turn snapshot: busy slot belongs to Player A, free slots are unselected.
        host.State.Turn = ready.Turn;
        host.State.Phase = "SelectGlass";
        for (int i = 0; i < host.State.Board.Length; i++)
        {
            host.State.Board[i].SelectedBy = i == ready.Busy ? PlayerId.A : null;
        }

        if (host.State.ActiveChoice is { State: ChoiceState.Reserved or ChoiceState.Reconciling })
        {
            Console.WriteLine($"[WARN] Received BridgeReady ({ready.Choice}) while choice {host.State.ActiveChoice.Key.Choice} is {host.State.ActiveChoice.State}. Ignoring auto-open.");
            return host;
        }

        var opened = host.OpenChoice(ready.Choice, PlayerId.B, ready.Slots);
        Console.WriteLine($"[IPC] BridgeReady: match={ready.Match}, turn={ready.Turn}, choice={ready.Choice}, busy={ready.Busy}, slots=[{string.Join(",", ready.Slots)}]");
        Console.WriteLine($"[HOST] ChoiceRequested: {ProtocolJson.Serialize(opened)}");
        return host;
    }

    private static string BuildChooseGlassJson(ChoiceKey key, int slot) =>
        ProtocolJson.Serialize(new ChooseGlassCommand(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeChooseGlass,
            Match: key.Match,
            Turn: key.Turn,
            Choice: key.Choice,
            Slot: slot));

    private static void PrintStatus(HostEngine? host, FileSpoolBridgeAdapter adapter, bool dropNext)
    {
        if (host is null)
        {
            Console.WriteLine("[STATUS] No match initialized yet (waiting for BridgeReady).");
            return;
        }

        var active = host.State.ActiveChoice;
        Console.WriteLine($"[STATUS] match={host.State.MatchId}, turn={host.State.Turn}, seq={host.State.Seq}, phase={host.State.Phase}");
        Console.WriteLine($"         activeChoice={(active is null ? "none" : $"{active.Key.Choice} state={active.State} allowed=[{string.Join(",", active.AllowedSlots)}] reserved={active.ReservedSlot?.ToString() ?? "-"}")}");
        Console.WriteLine($"         BridgeCalls={adapter.CallCount}, ReconcileCalls={adapter.ReconcileCount}, ReleaseAiCalls={adapter.ReleaseAiCount}, EmittedGlassSelected={host.EmittedGlassSelected.Count}, dropNext={dropNext}");
        Console.WriteLine($"         View A: {host.GetSnapshotJson(PlayerId.A)}");
        Console.WriteLine($"         View B: {host.GetSnapshotJson(PlayerId.B)}");
    }

    private static void PrintHelp()
    {
        Console.WriteLine("Commands:");
        Console.WriteLine("  b <slot>           - T01: send ChooseGlass from connection B for active choice");
        Console.WriteLine("  dup [slot]         - T02: repeat ChooseGlass for last choice key (same or other slot)");
        Console.WriteLine("  a [slot]           - T03: send ChooseGlass from connection A with spoofed actor=B");
        Console.WriteLine("  stale [m|t|c|all]  - T04: send stale match/turn/choice commands");
        Console.WriteLine("  invalid            - T05: send -1, 3, 1.5, null, \"1\", missing slot");
        Console.WriteLine("  drop-next          - T06: drop next BridgeConfirmed to test timeout + BridgeReconcile");
        Console.WriteLine("  reconcile          - T06: manually send BridgeReconcile for active choice");
        Console.WriteLine("  release            - send BridgeReleaseAi to return control to game AI");
        Console.WriteLine("  raw <A|B> <json>   - send raw ChooseGlass JSON from connection A or B");
        Console.WriteLine("  status | clear | help | quit");
    }
}
