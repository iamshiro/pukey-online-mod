using System.Net;
using System.Text;
using PukeySidecar.Core;

namespace PukeySidecar.Cli;

public static class TwoCopyRunner
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static (Action<string> Log, IDisposable Cleanup, string LogPath) CreateFileLogger(string role)
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string logDir = Path.Combine(string.IsNullOrWhiteSpace(localAppData) ? "." : localAppData, "PUKEYOnline", "logs");
        Directory.CreateDirectory(logDir);
        string logPath = Path.Combine(logDir, $"sidecar_{role}.log");
        var fileLock = new object();
        var writer = new StreamWriter(new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), Utf8NoBom)
        {
            AutoFlush = true,
        };
        writer.WriteLine($"=== Session start {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} ({role}) ===");

        void Log(string msg)
        {
            string line = $"[{DateTime.Now:HH:mm:ss.fff}] {msg}";
            Console.WriteLine(msg);
            lock (fileLock)
            {
                try { writer.WriteLine(line); } catch { /* ignore */ }
            }
        }

        return (Log, writer, logPath);
    }
    public static int RunHost(string[] args)
    {
        int port = 7777;
        int steamPort = SteamGatewayProtocol.DefaultPort;
        bool useSteam = false;
        bool autoInvite = false;
        string? ipcDir = null;
        string? relayUrl = null;
        string? roomId = null;
        string matchId = "m1";
        int turn = 0;
        int initialSeq = 0;
        int timeoutMs = 4000;
        bool clearSpool = false;
        IPAddress bindAddress = IPAddress.Any;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedPort) && parsedPort > 0:
                    port = parsedPort;
                    i++;
                    break;
                case "--steam":
                    useSteam = true;
                    break;
                case "--steam-invite":
                    useSteam = true;
                    autoInvite = true;
                    break;
                case "--steam-port" when i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedSteamPort) && parsedSteamPort > 0:
                    steamPort = parsedSteamPort;
                    i++;
                    break;
                case "--relay" when i + 1 < args.Length:
                    relayUrl = args[++i];
                    break;
                case "--room" when i + 1 < args.Length:
                    roomId = args[++i];
                    break;
                case "--ipc-dir" when i + 1 < args.Length:
                    ipcDir = args[++i];
                    break;
                case "--bind" when i + 1 < args.Length && IPAddress.TryParse(args[i + 1], out var parsedIp):
                    bindAddress = parsedIp;
                    i++;
                    break;
                case "--match" when i + 1 < args.Length:
                    matchId = args[++i];
                    break;
                case "--turn" when i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedTurn) && parsedTurn >= 0:
                    turn = parsedTurn;
                    i++;
                    break;
                case "--seq" when i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedSeq) && parsedSeq >= 0:
                    initialSeq = parsedSeq;
                    i++;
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

        string resolvedIpc = string.IsNullOrWhiteSpace(ipcDir)
            ? FileSpoolBridgeAdapter.ResolveDefaultIpcDirectory()
            : ipcDir;

        bool lobby = args.Contains("--lobby");
        if (lobby)
            roomId ??= useSteam ? "STEAM" : Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3));
        if (lobby && !RelayProtocolConstants.IsValidRoomId(roomId))
        {
            Console.Error.WriteLine("invalid_code");
            return 1;
        }
        SteamGatewayHostTransport? steamTransport = null;
        IHostPeerTransport transport;
        if (useSteam)
        {
            steamTransport = new SteamGatewayHostTransport(
                gatewayHost: SteamGatewayProtocol.DefaultHost,
                gatewayPort: steamPort,
                autoCreateLobby: autoInvite,
                connectTimeout: TimeSpan.FromSeconds(45));
            steamTransport.OnSteamEvent += Console.WriteLine;
            transport = steamTransport;
        }
        else if (!string.IsNullOrWhiteSpace(relayUrl))
        {
            if (!RelayProtocolConstants.IsValidRoomId(roomId))
            {
                Console.Error.WriteLine("When using --relay, a valid --room <id> (1-64 ASCII letters, digits, '-' or '_') is required.");
                return 1;
            }
            transport = new WebSocketJsonlHostTransport(relayUrl, roomId!);
        }
        else
        {
            transport = new TcpJsonlHostServer(bindAddress, port);
        }

        using var session = new TwoCopyHostSession(
            matchId: matchId,
            turn: turn,
            initialSeq: initialSeq,
            ipcDir: resolvedIpc,
            serverTransport: transport,
            confirmationTimeout: TimeSpan.FromMilliseconds(timeoutMs),
            clearSpool: clearSpool)
        {
            EnableSlotLockBroadcast = true,
            AllowDirectExtraTwoHandsExecute = true,
        };

        // In live UE5 gameplay each player's game instance enforces actual hand/trick card ownership;
        // do not artificially cap multi-turn Check/TwoHands/DemonLiver usage inside HostEngine.
        foreach (var player in session.Engine.State.Players.Values)
        {
            player.PersonalCheckCharges = 99;
            player.TwoHandsCharges = 99;
            player.DemonLiverCharges = 99;
        }

        var (logHost, logHostCleanup, logHostPath) = CreateFileLogger("host");
        using var _hostLogGuard = logHostCleanup;
        session.OnLog += logHost;
        if (lobby)
        {
            var room = session.EnableLobby(roomId!);
            room.Changed += Console.WriteLine;
            Console.WriteLine(room.Status);
            Console.WriteLine("Lobby commands: ready | unready | leave");
        }
        try
        {
            session.Start();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[HOST] Failed to start transport ({transport.TransportDescription}): {ex.Message}");
            return 2;
        }
        bool opened = false;
        void OpenWhenReady()
        {
            if (opened || session.Lobby is { MatchStarted: false }) return;
            session.Bridge.SendEnable("host");
            session.OpenInitialChoice("c1", PlayerId.B, [0, 1, 2]);
            opened = true;
        }
        OpenWhenReady();

        Console.WriteLine("=== PUKEY Online Sidecar Host Mode (IAM-9 / IAM-14) ===");
        Console.WriteLine($"Transport: {session.Server.TransportDescription} (JSONL v0)");
        Console.WriteLine($"IPC dir : {session.Bridge.IpcRootDirectory}");
        Console.WriteLine($"Log file: {logHostPath}");
        Console.WriteLine($"Match   : {matchId}, turn={turn}, seq={initialSeq}");
        Console.WriteLine("Commands: a <slot> | check <slot> | twohands | snapshot | status | clear | quit");

        var sync = new object();
        using var cts = new CancellationTokenSource();
        var pollTask = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    lock (sync)
                    {
                        session.Tick();
                        OpenWhenReady();
                    }
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[HOST ERROR] {ex.Message}");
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
            if (trimmed.Length == 0)
                continue;

            string[] parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string cmd = parts[0].ToLowerInvariant();
            if (cmd is "quit" or "exit" or "leave")
                break;

            lock (sync)
            {
                if (steamTransport is not null)
                {
                    if (cmd is "invite" or "steam-invite")
                    {
                        steamTransport.RequestCreateAndInvite();
                        continue;
                    }
                    if (cmd == "steam-leave")
                    {
                        steamTransport.RequestLeaveLobby();
                        continue;
                    }
                    if (cmd == "steam-status")
                    {
                        steamTransport.RequestStatus();
                        continue;
                    }
                }
                if (session.Lobby is { } room)
                {
                    if (cmd == "status") Console.WriteLine(room.Status);
                    else if (cmd is "ready" or "unready")
                    {
                        if (!room.Ready(cmd == "ready")) Console.WriteLine(room.Status);
                        continue;
                    }
                    else if (!room.MatchStarted)
                    {
                        Console.WriteLine("match_not_started");
                        continue;
                    }
                }
                switch (cmd)
                {
                    case "a" when parts.Length >= 2 && int.TryParse(parts[1], out int slot):
                        session.SubmitLocalPlayerASelection(slot);
                        break;

                    case "check" when parts.Length >= 2 && int.TryParse(parts[1], out int checkSlot):
                        session.SubmitLocalPlayerACheck(checkSlot);
                        break;

                    case "twohands":
                        session.SubmitLocalPlayerAUseTwoHands();
                        break;

                    case "snapshot":
                        session.SendSnapshotToGuest();
                        break;

                    case "status":
                        PrintHostStatus(session);
                        break;

                    case "clear":
                        session.Bridge.ClearSpool();
                        Console.WriteLine("[HOST] Cleared Host A IPC spool.");
                        break;

                    default:
                        Console.WriteLine("Commands: a <slot> | check <slot> | twohands | snapshot | status | clear | quit");
                        break;
                }
            }
        }

        session.Bridge.SendDisable();
        if (session.IsPaused)
            session.LeaveFromPause();
        else
            session.Lobby?.Leave();
        cts.Cancel();
        try { pollTask.Wait(TimeSpan.FromSeconds(1)); } catch { /* ignore */ }
        return 0;
    }

    public static int RunGuest(string[] args)
    {
        string connectEndpoint = "127.0.0.1:7777";
        int steamPort = SteamGatewayProtocol.DefaultPort;
        bool useSteam = false;
        string? relayUrl = null;
        string? roomId = null;
        string? ipcDir = null;
        string? reconnectMatch = null;
        int? reconnectSeq = null;
        int timeoutMs = 4000;
        bool clearSpool = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--connect" when i + 1 < args.Length:
                    connectEndpoint = args[++i];
                    break;
                case "--steam":
                    useSteam = true;
                    break;
                case "--steam-port" when i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedSteamPort) && parsedSteamPort > 0:
                    steamPort = parsedSteamPort;
                    i++;
                    break;
                case "--relay" when i + 1 < args.Length:
                    relayUrl = args[++i];
                    break;
                case "--room" when i + 1 < args.Length:
                    roomId = args[++i];
                    break;
                case "--ipc-dir" when i + 1 < args.Length:
                    ipcDir = args[++i];
                    break;
                case "--reconnect-match" when i + 1 < args.Length:
                    reconnectMatch = args[++i];
                    break;
                case "--reconnect-seq" when i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedRSeq) && parsedRSeq >= 0:
                    reconnectSeq = parsedRSeq;
                    i++;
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

        bool lobby = args.Contains("--lobby");
        if (lobby && useSteam && string.IsNullOrWhiteSpace(roomId))
            roomId = "STEAM";
        if (lobby && !RelayProtocolConstants.IsValidRoomId(roomId))
        {
            Console.Error.WriteLine("invalid_code: use --room CODE");
            return 1;
        }
        bool useRelay = !useSteam && !string.IsNullOrWhiteSpace(relayUrl);
        string host = "127.0.0.1";
        int port = 7777;
        if (useSteam)
        {
            // Uses local loopback Steam SDR gateway (127.0.0.1:7779).
        }
        else if (useRelay)
        {
            if (!RelayProtocolConstants.IsValidRoomId(roomId))
            {
                Console.Error.WriteLine("When using --relay, a valid --room <id> (1-64 ASCII letters, digits, '-' or '_') is required.");
                return 1;
            }
        }
        else if (!TryParseHostPort(connectEndpoint, out host, out port))
        {
            Console.Error.WriteLine($"Invalid --connect endpoint '{connectEndpoint}'. Expected host:port (e.g. 127.0.0.1:7777).");
            return 1;
        }

        string resolvedIpc = string.IsNullOrWhiteSpace(ipcDir)
            ? FileSpoolBridgeAdapter.ResolveDefaultIpcDirectory()
            : ipcDir;

        SteamGatewayGuestTransport? steamTransport = null;
        IGuestPeerTransport guestTransport;
        if (useSteam)
        {
            steamTransport = new SteamGatewayGuestTransport(
                gatewayHost: SteamGatewayProtocol.DefaultHost,
                gatewayPort: steamPort,
                connectTimeout: TimeSpan.FromSeconds(45));
            steamTransport.OnSteamEvent += Console.WriteLine;
            guestTransport = steamTransport;
        }
        else if (useRelay)
        {
            guestTransport = new WebSocketJsonlGuestTransport(relayUrl!, roomId!);
        }
        else
        {
            guestTransport = new TcpJsonlGuestClient();
        }

        using var session = new TwoCopyGuestSession(
            ipcDir: resolvedIpc,
            clientTransport: guestTransport,
            confirmationTimeout: TimeSpan.FromMilliseconds(timeoutMs),
            clearSpool: clearSpool)
        {
            AllowDirectExtraTwoHandsExecute = true,
        };

        var (logGuest, logGuestCleanup, logGuestPath) = CreateFileLogger("guest");
        using var _guestLogGuard = logGuestCleanup;
        session.OnLog += logGuest;
        if (lobby)
        {
            var room = session.EnableLobby(roomId!);
            room.Changed += Console.WriteLine;
            Console.WriteLine(room.Status);
            Console.WriteLine("Lobby commands: ready | unready | leave");
        }

        Console.WriteLine("=== PUKEY Online Sidecar Guest Mode (IAM-9 / IAM-14 / IAM-21) ===");
        Console.WriteLine($"Target  : {(useSteam || useRelay ? guestTransport.TransportDescription : $"TCP {host}:{port}")} (JSONL v0)");
        Console.WriteLine($"IPC dir : {session.Bridge.IpcRootDirectory}");
        Console.WriteLine($"Log file: {logGuestPath}");

        try
        {
            bool isReconnect = !string.IsNullOrWhiteSpace(reconnectMatch) && reconnectSeq.HasValue;
            if (isReconnect)
            {
                if (useSteam)
                    session.ConnectSteamForReconnect(reconnectMatch!, reconnectSeq!.Value);
                else if (useRelay)
                    session.ConnectRelayForReconnect(reconnectMatch!, reconnectSeq!.Value);
                else
                    session.ConnectForReconnect(host, port, reconnectMatch!, reconnectSeq!.Value);
            }
            else if (useSteam)
                session.ConnectSteam();
            else if (useRelay)
                session.ConnectRelay();
            else
                session.Connect(host, port);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[GUEST] Failed to connect: {ex.Message}");
            return 2;
        }

        Console.WriteLine("Commands: b <slot> | check <slot> | twohands | reconnect [match] [seq] | status | clear | leave | quit");

        bool guestBridgeEnabled = false;
        void EnableGuestBridgeWhenReady()
        {
            if (guestBridgeEnabled || session.Lobby is { MatchStarted: false }) return;
            session.Bridge.SendEnable("guest");
            guestBridgeEnabled = true;
        }
        EnableGuestBridgeWhenReady();

        var sync = new object();
        using var cts = new CancellationTokenSource();
        var pollTask = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    lock (sync)
                    {
                        session.Tick();
                        EnableGuestBridgeWhenReady();
                    }
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[GUEST ERROR] {ex.Message}");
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
            if (trimmed.Length == 0)
                continue;

            string[] parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string cmd = parts[0].ToLowerInvariant();
            if (cmd is "quit" or "exit" or "leave")
                break;

            lock (sync)
            {
                if (steamTransport is not null)
                {
                    if (cmd == "steam-leave")
                    {
                        steamTransport.RequestLeaveLobby();
                        continue;
                    }
                    if (cmd == "steam-status")
                    {
                        steamTransport.RequestStatus();
                        continue;
                    }
                }
                if (cmd == "reconnect")
                {
                    string rMatch = parts.Length >= 2 ? parts[1] : (session.LastMatchId ?? "m1");
                    int rSeq = parts.Length >= 3 && int.TryParse(parts[2], out int parsedSeqArg) && parsedSeqArg >= 0
                        ? parsedSeqArg
                        : session.LastSeq;
                    try
                    {
                        if (!useSteam && !useRelay && !session.Client.IsConnected)
                        {
                            session.ConnectForReconnect(host, port, rMatch, rSeq);
                        }
                        else
                        {
                            session.SendReconnectRequest(rMatch, rSeq);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"[GUEST] Reconnect failed: {ex.Message}");
                    }
                    continue;
                }
                if (session.Lobby is { } room)
                {
                    if (cmd == "status") Console.WriteLine(room.Status);
                    else if (cmd is "ready" or "unready")
                    {
                        if (!room.Ready(cmd == "ready")) Console.WriteLine(room.Status);
                        continue;
                    }
                    else if (!room.MatchStarted)
                    {
                        Console.WriteLine("match_not_started");
                        continue;
                    }
                }
                switch (cmd)
                {
                    case "b" when parts.Length >= 2 && int.TryParse(parts[1], out int slot):
                        session.SendChooseGlass(slot);
                        break;

                    case "check" when parts.Length >= 2 && int.TryParse(parts[1], out int checkSlot):
                        session.SendCheckGlass(checkSlot);
                        break;

                    case "twohands":
                        session.SendUseTwoHands();
                        break;

                    case "status":
                        PrintGuestStatus(session);
                        break;

                    case "clear":
                        session.Bridge.ClearSpool();
                        Console.WriteLine("[GUEST] Cleared Guest B IPC spool.");
                        break;

                    default:
                        Console.WriteLine("Commands: b <slot> | check <slot> | twohands | status | clear | quit");
                        break;
                }
            }
        }

        session.Bridge.SendDisable();
        if (session.IsPaused)
            session.LeaveFromPause();
        else
            session.Lobby?.Leave();
        cts.Cancel();
        try { pollTask.Wait(TimeSpan.FromSeconds(1)); } catch { /* ignore */ }
        return 0;
    }

    private static bool TryParseHostPort(string endpoint, out string host, out int port)
    {
        host = "127.0.0.1";
        port = 7777;
        int colon = endpoint.LastIndexOf(':');
        if (colon <= 0 || colon == endpoint.Length - 1)
            return false;

        host = endpoint[..colon].Trim('[', ']');
        return int.TryParse(endpoint[(colon + 1)..], out port) && port > 0 && port <= 65535;
    }

    private static void PrintHostStatus(TwoCopyHostSession session)
    {
        var st = session.Engine.State;
        var active = st.ActiveChoice;
        Console.WriteLine($"[HOST STATUS] guestConnected={session.Server.IsGuestConnected}, match={st.MatchId}, turn={st.Turn}, seq={st.Seq}, phase={st.Phase}, paused={st.IsPaused}({st.PauseReason ?? "-"})");
        Console.WriteLine($"              activeChoice={(active is null ? "none" : $"{active.Key.Choice} actor={active.Actor} state={active.State} slots=[{string.Join(",", active.AllowedSlots)}]")}");
        Console.WriteLine($"              View A: {session.Engine.GetSnapshotJson(PlayerId.A)}");
        Console.WriteLine($"              View B: {session.Engine.GetSnapshotJson(PlayerId.B)}");
        if (session.MatchEnded is { } ended)
        {
            Console.WriteLine($"              {MatchOutcomeFormatter.FormatSummaryRu(ended)}");
        }
        if (session.LastComparison is not null)
        {
            Console.WriteLine($"              Comparison: {session.LastComparison.Summary}");
        }
    }

    private static void PrintGuestStatus(TwoCopyGuestSession session)
    {
        Console.WriteLine($"[GUEST STATUS] connected={session.Client.IsConnected}, lastSeq={session.LastSeq}, lastPhase={session.LastPhase}, paused={session.IsPaused}({session.PauseReason ?? "-"}), confirmedLocal={session.LocalConfirmedCount}");
        Console.WriteLine($"               lastChoiceForB={(session.LastChoiceRequestedForB is null ? "none" : $"{session.LastChoiceRequestedForB.Choice} slots=[{string.Join(",", session.LastChoiceRequestedForB.Slots)}]")}");
        Console.WriteLine($"               syncBoard={(session.LastSyncBoard is null ? "none" : session.LastSyncBoard.BoardHash)}, receivedGlassSelected={session.ReceivedGlassSelected.Count}");
        if (session.ReceivedMatchEnded is { } guestEnded)
        {
            Console.WriteLine($"               {MatchOutcomeFormatter.FormatSummaryRu(guestEnded)}");
        }
        if (session.ReceivedSnapshots.Count > 0)
        {
            Console.WriteLine($"               Last Snapshot: {session.ReceivedSnapshots[^1]}");
        }
    }
}
