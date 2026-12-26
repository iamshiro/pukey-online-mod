using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace PukeyLauncher;

public sealed class MainForm : Form
{
    private const int WmNcLButtonDown = 0xA1;
    private const int HtCaption = 0x2;
    private const int WmNcHitTest = 0x84;
    private const int ResizeBorder = 6;
    private const int SwRestore = 9;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly Regex RoomModRegex = new(@"mod=([^\s]+)", RegexOptions.Compiled);
    private static readonly Regex RoomHostRegex = new(@"host=([^\s]+)", RegexOptions.Compiled);
    private static readonly Regex RoomGuestRegex = new(@"guest=([^\s]+)", RegexOptions.Compiled);
    private static readonly Regex SteamLobbyRegex = new(@"lobby=([^\s]+)", RegexOptions.Compiled);
    private static readonly Regex SteamOverlayRegex = new(@"overlay=([^\s]+)", RegexOptions.Compiled);
    private static readonly Regex SteamPeerRegex = new(@"peer=(.+?)\s*\((\d+)\)", RegexOptions.Compiled);
    private static readonly Regex SeqRegex = new(@"\bseq=(\d+)", RegexOptions.Compiled);
    private static readonly Regex MatchIdRegex = new(@"\bmatch=([A-Za-z0-9_-]+)", RegexOptions.Compiled);
    private static readonly Regex PausedReasonRegex = new(@"PAUSED\(([^)]+)\)", RegexOptions.Compiled);

    private readonly LauncherConfig _config;
    private readonly WebView2 _webView;
    private readonly List<LogEntry> _logHistory = [];

    private LanSyncServer? _syncServer;
    private Process? _sidecarProcess;
    private CancellationTokenSource? _opCts;
    private bool _webReady;
    private bool _isRunning;

    // Parsed live statuses
    private const int ProtocolVersion = 0;
    private string _modVersion = "0.1.4";
    private string _roomRaw = "Вне комнаты";
    private string _hostStatus = "offline";
    private string _guestStatus = "offline";
    private string _matchState = "idle";
    private bool _isPaused;
    private string _pauseReason = "";
    private string _pauseBannerText = "";
    private string _lastMatchId = "m1";
    private int _lastSeq;
    private string _steamRaw = "Steam: не подключён";
    private bool _steamConnected;
    private string _steamLobbyId = "";
    private bool? _steamOverlayOn;
    private string _steamPeerName = "";
    private string _steamPeerId = "";
    private string _localSteamId = "";
    private string _localSteamName = "";
    private string? _localSteamAvatar;
    private string? _peerSteamAvatar;
    private string _loadedPeerAvatarForId = "";
    private string? _matchOutcome;
    private ReleaseCheckResult? _latestRelease;
    private bool _checkingUpdate;
    private bool _installingUe4ss;
    private int _installStep;
    private int _installPct;
    private string _installDetail = "";

    public MainForm()
    {
        _config = LauncherConfig.Load();
        if (string.IsNullOrWhiteSpace(_config.GameDirectory))
        {
            _config.GameDirectory = GameModInstaller.AutoDetectGameDirectory() ?? "";
        }
        if (string.IsNullOrWhiteSpace(_config.TransportMode))
        {
            _config.TransportMode = "steam";
        }

        Text = "PUKEY Online Launcher";
        Size = new Size(880, 560);
        MinimumSize = new Size(880, 540);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Color.FromArgb(16, 12, 20);
        DoubleBuffered = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { /* ignore */ }

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(16, 12, 20),
        };
        Controls.Add(_webView);

        Load += async (_, _) => await InitializeWebViewAsync();
        Resize += (_, _) =>
        {
            if (_webReady)
                PushState();
        };
        FormClosing += (_, _) =>
        {
            _config.Save();
            StopAll(pushState: false);
        };

        AppendLog("Готово к работе. Выбери роль и нажми кнопку запуска.");
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmNcHitTest && WindowState == FormWindowState.Normal)
        {
            var pt = PointToClient(new Point(m.LParam.ToInt32()));
            bool left = pt.X <= ResizeBorder;
            bool right = pt.X >= ClientSize.Width - ResizeBorder;
            bool top = pt.Y <= ResizeBorder;
            bool bottom = pt.Y >= ClientSize.Height - ResizeBorder;

            if (top && left) { m.Result = (IntPtr)13; return; }
            if (top && right) { m.Result = (IntPtr)14; return; }
            if (bottom && left) { m.Result = (IntPtr)16; return; }
            if (bottom && right) { m.Result = (IntPtr)17; return; }
            if (left) { m.Result = (IntPtr)10; return; }
            if (right) { m.Result = (IntPtr)11; return; }
            if (top) { m.Result = (IntPtr)12; return; }
            if (bottom) { m.Result = (IntPtr)15; return; }
        }

        base.WndProc(ref m);
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            string userDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PukeyLauncher",
                "WebView2");

            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataDir);
            await _webView.EnsureCoreWebView2Async(env);

            var core = _webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = true;

            string wwwroot = ResolveWwwRoot();
            core.SetVirtualHostNameToFolderMapping(
                "app.pukey",
                wwwroot,
                CoreWebView2HostResourceAccessKind.Allow);

            core.WebMessageReceived += OnWebMessageReceived;
            core.Navigate("https://app.pukey/index.html");
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"Не удалось инициализировать WebView2 Runtime.\nУбедись, что установлен Microsoft Edge WebView2.\n\nДетали: {ex.Message}",
                "PUKEY Online Launcher",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private static string ResolveWwwRoot()
    {
        string inData = Path.Combine(AppContext.BaseDirectory, "data", "wwwroot");
        if (Directory.Exists(inData))
            return inData;

        string nextToExe = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (Directory.Exists(nextToExe))
            return nextToExe;

        string? repo = GameModInstaller.FindRepoRoot();
        if (repo is not null)
        {
            string repoWww = Path.Combine(repo, "sidecar", "src", "PukeyLauncher", "wwwroot");
            if (Directory.Exists(repoWww))
                return repoWww;
        }

        return nextToExe;
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            string type = root.GetProperty("type").GetString() ?? "";

            switch (type)
            {
                case "init":
                    _webReady = true;
                    PushState();
                    foreach (var entry in _logHistory)
                        PostJson(new { type = "log", entry });
                    _ = CheckGitHubUpdateAsync(silent: true);
                    _ = LoadLocalSteamProfileAsync();
                    break;

                case "checkGitHubUpdate":
                    await CheckGitHubUpdateAsync(silent: false);
                    break;

                case "applyGitHubUpdate":
                    await ApplyGitHubUpdateAsync();
                    break;

                case "installUe4ss":
                    await InstallUe4ssUiAsync();
                    break;

                case "saveConfig":
                    ApplyConfigFromJson(root);
                    _config.Save();
                    PushState();
                    if (root.TryGetProperty("notify", out var notifyProp) && notifyProp.GetBoolean())
                        PushToast("Настройки сохранены", "success");
                    break;

                case "resetConfig":
                    ResetConfig();
                    PushState();
                    PushToast("Настройки сброшены", "info");
                    break;

                case "start":
                    if (root.TryGetProperty("config", out var startCfg))
                        ApplyConfigFromJson(startCfg);
                    await StartAsync();
                    break;

                case "stop":
                    StopAll();
                    break;

                case "launchGame":
                    if (root.TryGetProperty("gameDirectory", out var gdProp))
                    {
                        string gd = gdProp.GetString()?.Trim() ?? "";
                        if (!string.IsNullOrEmpty(gd))
                            _config.GameDirectory = gd;
                    }
                    LaunchGame();
                    break;

                case "steamInvite":
                    SendLobbyCommand("invite");
                    PushToast("Открыто окно приглашения Steam", "info");
                    break;

                case "lobbyCommand":
                    string lcmd = root.GetProperty("command").GetString() ?? "";
                    if (lcmd == "leave")
                        StopAll();
                    else if (!string.IsNullOrWhiteSpace(lcmd))
                        SendLobbyCommand(lcmd);
                    break;

                case "reconnectGuest":
                    await ReconnectGuestAsync();
                    break;

                case "safeExitPause":
                    StopAll();
                    PushToast("Безопасный выход из паузы выполнен", "info");
                    break;

                case "sidecarCommand":
                    string scmd = root.GetProperty("command").GetString()?.Trim() ?? "";
                    SendSidecarCommand(scmd);
                    break;

                case "clearLogs":
                    _logHistory.Clear();
                    break;

                case "detectGameDir":
                    string? detected = GameModInstaller.AutoDetectGameDirectory();
                    if (detected is not null)
                    {
                        _config.GameDirectory = detected;
                        _config.Save();
                        AppendLog($"Найдена папка игры: {detected}");
                        PushState();
                        PushToast("Папка игры найдена автоматически", "success");
                    }
                    else
                    {
                        AppendLog("Папка игры не найдена автоматически. Выбери через «Обзор...».");
                        PushToast("Не удалось найти игру автоматически", "warn");
                    }
                    break;

                case "browseGameDir":
                    using (var dlg = new FolderBrowserDialog { Description = "Выберите папку игры PUKEY_GODDESS_SHOT_TRICK" })
                    {
                        if (Directory.Exists(_config.GameDirectory))
                            dlg.SelectedPath = _config.GameDirectory;
                        if (dlg.ShowDialog(this) == DialogResult.OK)
                        {
                            _config.GameDirectory = dlg.SelectedPath;
                            _config.Save();
                            PushState();
                            PushToast("Папка игры обновлена", "success");
                        }
                    }
                    break;

                case "checkUpdateMod":
                    CheckOrUpdateModManual();
                    break;

                case "openFirewall":
                    OpenFirewallPorts();
                    break;

                case "generateRoomCode":
                    _config.RoomId = NewCode();
                    _config.Save();
                    PushState();
                    break;

                case "copyText":
                    string txt = root.GetProperty("text").GetString() ?? "";
                    if (!string.IsNullOrEmpty(txt))
                    {
                        Clipboard.SetText(txt);
                        PushToast("Скопировано в буфер обмена", "info");
                    }
                    break;

                case "windowDrag":
                    ReleaseCapture();
                    SendMessage(Handle, WmNcLButtonDown, (IntPtr)HtCaption, IntPtr.Zero);
                    break;

                case "windowMinimize":
                    WindowState = FormWindowState.Minimized;
                    break;

                case "windowToggleMaximize":
                    WindowState = WindowState == FormWindowState.Maximized
                        ? FormWindowState.Normal
                        : FormWindowState.Maximized;
                    PushState();
                    break;

                case "windowClose":
                    Close();
                    break;
            }
        }
        catch (Exception ex)
        {
            AppendLog($"[ERR] UI bridge error: {ex.Message}");
        }
    }

    private void ApplyConfigFromJson(JsonElement el)
    {
        if (el.TryGetProperty("role", out var p) && p.GetString() is string role)
            _config.Role = role.Equals("guest", StringComparison.OrdinalIgnoreCase) ? "guest" : "host";
        if (el.TryGetProperty("transportMode", out p) && p.GetString() is string tm)
            _config.TransportMode = tm is "steam" or "lan" or "relay" ? tm : "steam";
        if (el.TryGetProperty("hostIp", out p) && p.GetString() is string ip)
            _config.HostIp = ip.Trim();
        if (el.TryGetProperty("matchPort", out p) && p.TryGetInt32(out int mp))
            _config.MatchPort = ClampPort(mp, 7777);
        if (el.TryGetProperty("syncPort", out p) && p.TryGetInt32(out int sp))
            _config.SyncPort = ClampPort(sp, 7778);
        if (el.TryGetProperty("relayUrl", out p) && p.GetString() is string ru)
            _config.RelayUrl = ru.Trim();
        if (el.TryGetProperty("roomId", out p) && p.GetString() is string rid)
            _config.RoomId = rid.Trim();
        if (el.TryGetProperty("gameDirectory", out p) && p.GetString() is string gd)
            _config.GameDirectory = gd.Trim();
        if (el.TryGetProperty("showUe4ssConsole", out p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            bool prev = _config.ShowUe4ssConsole;
            _config.ShowUe4ssConsole = p.GetBoolean();
            if (prev != _config.ShowUe4ssConsole && GameModInstaller.IsValidGameDirectory(_config.GameDirectory))
                GameModInstaller.ConfigureUe4ssConsole(_config.GameDirectory, _config.ShowUe4ssConsole, AppendLog);
        }
        if (el.TryGetProperty("verifyLanFiles", out p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False)
            _config.VerifyLanFiles = p.GetBoolean();
        if (el.TryGetProperty("language", out p) && p.GetString() is string lang)
            _config.Language = lang.Equals("en", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";
    }

    private void ResetConfig()
    {
        _config.Role = "host";
        _config.TransportMode = "steam";
        _config.HostIp = "192.168.1.209";
        _config.MatchPort = 7777;
        _config.SyncPort = 7778;
        _config.SteamPort = 7779;
        _config.RelayUrl = "";
        _config.RoomId = "";
        _config.ShowUe4ssConsole = false;
        _config.VerifyLanFiles = true;
        _config.GameDirectory = GameModInstaller.AutoDetectGameDirectory() ?? "";
        _config.Save();
    }

    private void CheckOrUpdateModManual()
    {
        string gameDir = _config.GameDirectory.Trim();
        if (!GameModInstaller.IsValidGameDirectory(gameDir))
        {
            AppendLog("ОШИБКА: укажи корректную папку игры перед обновлением мода.");
            PushToast("Сначала укажи папку игры", "warn");
            return;
        }

        string? sourceLua = GameModInstaller.ResolveHostSourceMainLua();
        if (sourceLua is null)
        {
            AppendLog("ОШИБКА: не найден bridge/PukeyBridge/Scripts/main.lua.");
            PushToast("Не найден исходник main.lua", "error");
            return;
        }

        string role = _config.Role.Equals("guest", StringComparison.OrdinalIgnoreCase) ? "guest" : "host";
        GameModInstaller.InstallBridgeLuaAndRole(gameDir, sourceLua, role, AppendLog, _config.ShowUe4ssConsole);
        PushState();
        PushToast("Мод проверен и обновлён", "success");
    }

    private async Task CheckGitHubUpdateAsync(bool silent)
    {
        if (_checkingUpdate) return;
        _checkingUpdate = true;
        PushState();
        try
        {
            var res = await GitHubUpdater.CheckLatestReleaseAsync(_modVersion);
            _latestRelease = res;
            if (res.Success && res.UpdateAvailable)
            {
                AppendLog($"Доступно обновление PUKEY Online v{res.LatestVersion} на GitHub.");
                PushToast($"Доступно обновление v{res.LatestVersion}!", "success");
            }
            else if (!silent)
            {
                if (res.Success)
                {
                    AppendLog($"Установлена последняя версия v{_modVersion}.");
                    PushToast($"У тебя актуальная версия v{_modVersion}", "info");
                }
                else
                {
                    AppendLog($"Проверка обновлений: {res.Error}");
                    PushToast(res.Error ?? "Не удалось проверить обновления", "warn");
                }
            }
        }
        finally
        {
            _checkingUpdate = false;
            PushState();
        }
    }

    private async Task ApplyGitHubUpdateAsync()
    {
        if (_latestRelease is not { UpdateAvailable: true, DownloadUrl: { Length: > 0 } dl })
        {
            PushToast("Нет доступного архива обновления", "warn");
            return;
        }

        StopAll();
        PushToast("Скачиваю обновление…", "info");
        bool ok = await GitHubUpdater.DownloadAndApplyLauncherUpdateAsync(
            dl,
            AppendLog,
            expectedAssetName: _latestRelease.AssetName,
            checksumsUrl: _latestRelease.ChecksumsUrl);
        if (ok)
        {
            Close();
        }
        else
        {
            PushToast("Не удалось установить обновление", "error");
        }
    }

    private async Task LoadLocalSteamProfileAsync()
    {
        try
        {
            var local = await Task.Run(SteamAvatarService.DetectLocalSteamUser);
            if (local is null || IsDisposed)
                return;

            BeginInvoke(() =>
            {
                _localSteamId = local.SteamId64;
                if (!string.IsNullOrWhiteSpace(local.PersonaName))
                    _localSteamName = local.PersonaName;
                PushState();
            });

            var profile = await SteamAvatarService.GetProfileAsync(local.SteamId64, AppendLog);
            if (profile is null || IsDisposed)
                return;

            BeginInvoke(() =>
            {
                if (!string.IsNullOrWhiteSpace(profile.PersonaName) && string.IsNullOrWhiteSpace(_localSteamName))
                    _localSteamName = profile.PersonaName;
                if (!string.IsNullOrWhiteSpace(profile.AvatarDataUrl))
                    _localSteamAvatar = profile.AvatarDataUrl;
                PushState();
            });
        }
        catch
        {
            // Ignore Steam profile errors and use local bar placeholders.
        }
    }

    private async Task LoadPeerSteamAvatarAsync(string peerId)
    {
        if (string.IsNullOrWhiteSpace(peerId) ||
            string.Equals(_loadedPeerAvatarForId, peerId, StringComparison.Ordinal))
            return;

        _loadedPeerAvatarForId = peerId;
        try
        {
            var profile = await SteamAvatarService.GetProfileAsync(peerId, AppendLog);
            if (profile is null || IsDisposed)
                return;

            BeginInvoke(() =>
            {
                if (!string.Equals(_steamPeerId, peerId, StringComparison.Ordinal))
                    return;

                if (!string.IsNullOrWhiteSpace(profile.PersonaName) &&
                    (string.IsNullOrWhiteSpace(_steamPeerName) || _steamPeerName == "Steam Friend"))
                {
                    _steamPeerName = profile.PersonaName;
                }

                if (!string.IsNullOrWhiteSpace(profile.AvatarDataUrl))
                    _peerSteamAvatar = profile.AvatarDataUrl;

                PushState();
            });
        }
        catch
        {
            // Ignore peer avatar errors.
        }
    }

    private async Task InstallUe4ssUiAsync()
    {
        if (_installingUe4ss) return;
        string gameDir = _config.GameDirectory.Trim();
        if (!GameModInstaller.IsValidGameDirectory(gameDir))
        {
            PushToast("Сначала укажи папку игры", "warn");
            return;
        }

        _installingUe4ss = true;
        _installStep = 1;
        _installPct = 8;
        _installDetail = "Подготовка…";
        PushState();
        PushToast("Скачиваю и устанавливаю UE4SS…", "info");
        try
        {
            bool ok = await GitHubUpdater.InstallUe4ssAsync(
                gameDir,
                _config.ShowUe4ssConsole,
                AppendLog,
                onProgress: (step, pct, detail) =>
                {
                    if (IsDisposed) return;
                    BeginInvoke(() =>
                    {
                        _installStep = step;
                        _installPct = pct;
                        _installDetail = detail;
                        PushState();
                    });
                });
            if (ok)
            {
                _installStep = 3;
                _installPct = 92;
                _installDetail = "Сверка SHA-256 и копирование мода…";
                PushState();

                string? sourceLua = GameModInstaller.ResolveHostSourceMainLua();
                if (sourceLua is not null)
                {
                    string role = IsHostRole() ? "host" : "guest";
                    GameModInstaller.InstallBridgeLuaAndRole(gameDir, sourceLua, role, AppendLog, _config.ShowUe4ssConsole);
                }

                _installStep = 4;
                _installPct = 100;
                _installDetail = "Готово";
                PushToast("UE4SS, патч UE 5.8 и мод установлены!", "success");
            }
            else
            {
                PushToast("Не удалось установить UE4SS (см. Консоль)", "error");
            }
        }
        finally
        {
            _installingUe4ss = false;
            _installStep = 0;
            _installPct = 0;
            _installDetail = "";
            PushState();
        }
    }

    private static string NewCode() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(3));

    private static int ClampPort(int port, int fallback) =>
        port is >= 1024 and <= 65535 ? port : fallback;

    private bool IsHostRole() => !string.Equals(_config.Role, "guest", StringComparison.OrdinalIgnoreCase);
    private bool IsSteamMode() => string.Equals(_config.TransportMode, "steam", StringComparison.OrdinalIgnoreCase);
    private bool IsRelayMode() => string.Equals(_config.TransportMode, "relay", StringComparison.OrdinalIgnoreCase);

    private async Task ReconnectGuestAsync()
    {
        if (IsHostRole()) return;

        if (IsProcessAlive(_sidecarProcess))
        {
            SendSidecarCommand($"reconnect {_lastMatchId} {_lastSeq}");
            PushToast($"Отправлен запрос переподключения (seq={_lastSeq})", "info");
            return;
        }

        // Process exited after disconnect: restart Guest sidecar in reconnect mode with lastSeq.
        string matchId = string.IsNullOrWhiteSpace(_lastMatchId) ? "m1" : _lastMatchId;
        int lastSeq = _lastSeq;
        await StartAsync(reconnectMatch: matchId, reconnectSeq: lastSeq);
        PushToast($"Переподключение к матчу {matchId} (seq={lastSeq})…", "info");
    }

    private async Task StartAsync(string? reconnectMatch = null, int? reconnectSeq = null)
    {
        _config.Save();
        _matchOutcome = null;
        if (reconnectMatch is null)
        {
            _isPaused = false;
            _pauseReason = "";
            _pauseBannerText = "";
            _lastMatchId = "m1";
            _lastSeq = 0;
        }
        SetRunningState(true);
        _opCts = new CancellationTokenSource();

        try
        {
            bool isHost = IsHostRole();
            bool useSteam = IsSteamMode();
            string gameDir = _config.GameDirectory.Trim();
            int matchPort = ClampPort(_config.MatchPort, 7777);
            int syncPort = ClampPort(_config.SyncPort, 7778);
            string relayUrl = _config.RelayUrl.Trim();
            string roomId = _config.RoomId.Trim();
            bool useRelay = !useSteam && (IsRelayMode() || !string.IsNullOrWhiteSpace(relayUrl));
            string sidecarExe = GameModInstaller.ResolveLocalSidecarExe();

            if (useSteam) _config.RoomId = roomId = "STEAM";
            if (isHost && roomId.Length == 0) _config.RoomId = roomId = NewCode();
            if (roomId.Length is 0 or > 64 || roomId.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
            {
                AppendLog("ОШИБКА: укажи код комнаты (1–64 символа A-Z, a-z, 0-9, - или _).");
                PushToast("Укажи корректный код комнаты", "error");
                SetRunningState(false);
                return;
            }

            _config.Save();
            PushState();

            if (useSteam && GameModInstaller.IsValidGameDirectory(gameDir) && !GameModInstaller.IsUe4ssInstalled(gameDir))
            {
                AppendLog("ОШИБКА: UE4SS не установлен в папке игры (нет dwmapi.dll или ue4ss\\UE4SS.dll). Нажми «Установить UE4SS» на вкладке «Игра» или в «Настройках».");
                PushToast("Сначала установи UE4SS!", "warn");
                SetRunningState(false);
                return;
            }

            if (isHost)
            {
                string? sourceLua = GameModInstaller.ResolveHostSourceMainLua();
                if (sourceLua is null)
                {
                    AppendLog("ОШИБКА: не найден bridge/PukeyBridge/Scripts/main.lua рядом с лаунчером или в репозитории.");
                    PushToast("Не найден main.lua", "error");
                    SetRunningState(false);
                    return;
                }

                if (!File.Exists(sidecarExe))
                {
                    AppendLog($"ОШИБКА: не найден {sidecarExe}. Собери/скопируй PukeySidecar.Cli.exe рядом с лаунчером.");
                    PushToast("Не найден PukeySidecar.Cli.exe", "error");
                    SetRunningState(false);
                    return;
                }

                if (GameModInstaller.IsValidGameDirectory(gameDir))
                {
                    GameModInstaller.InstallBridgeLuaAndRole(gameDir, sourceLua, "host", AppendLog, _config.ShowUe4ssConsole);
                }
                else
                {
                    AppendLog("Внимание: папка игры не выбрана — локальный PukeyBridge не обновлён, но Host Sidecar запустится.");
                }

                if (!useRelay && !useSteam)
                {
                    _syncServer = new LanSyncServer(
                        port: syncPort,
                        protocolVersion: ProtocolVersion,
                        modVersion: _modVersion,
                        getSidecarPath: GameModInstaller.ResolveLocalSidecarExe,
                        getMainLuaPath: GameModInstaller.ResolveHostSourceMainLua,
                        log: AppendLog,
                        getSteamDllPath: GameModInstaller.ResolveSteamDllPath);
                    _syncServer.Start();
                }

                string hostArgs = useSteam
                    ? $"--host --steam --steam-port {_config.SteamPort} --clear-spool"
                    : useRelay
                        ? $"--host --relay \"{relayUrl}\" --clear-spool"
                        : $"--host --port {matchPort} --clear-spool";
                StartSidecarProcess(sidecarExe, hostArgs);
            }
            else
            {
                string localGuestExe = Path.Combine(AppContext.BaseDirectory, "PukeySidecar.Cli.exe");
                if (!File.Exists(localGuestExe) && File.Exists(sidecarExe))
                    localGuestExe = sidecarExe;

                if (useSteam)
                {
                    string? sourceLua = GameModInstaller.ResolveHostSourceMainLua();
                    if (sourceLua is not null && GameModInstaller.IsValidGameDirectory(gameDir))
                    {
                        GameModInstaller.InstallBridgeLuaAndRole(gameDir, sourceLua, "guest", AppendLog, _config.ShowUe4ssConsole);
                    }

                    if (!File.Exists(localGuestExe))
                    {
                        AppendLog($"ОШИБКА: не найден {localGuestExe} для режима Steam.");
                        PushToast("Не найден PukeySidecar.Cli.exe", "error");
                        SetRunningState(false);
                        return;
                    }

                    string reconnectFlags = !string.IsNullOrWhiteSpace(reconnectMatch) && reconnectSeq.HasValue
                        ? $" --reconnect-match {reconnectMatch} --reconnect-seq {reconnectSeq.Value}"
                        : "";
                    StartSidecarProcess(localGuestExe, $"--guest --steam --steam-port {_config.SteamPort} --clear-spool{reconnectFlags}");
                }
                else if (!useRelay)
                {
                    string hostIp = _config.HostIp.Trim();
                    if (string.IsNullOrWhiteSpace(hostIp))
                    {
                        AppendLog("ОШИБКА: укажи Host IP (или Relay URL + Комната).");
                        PushToast("Укажи Host IP", "error");
                        SetRunningState(false);
                        return;
                    }

                    string? localLua = GameModInstaller.ResolveHostSourceMainLua();
                    if (localLua is not null && GameModInstaller.IsValidGameDirectory(gameDir))
                    {
                        GameModInstaller.InstallBridgeLuaAndRole(gameDir, localLua, "guest", AppendLog, _config.ShowUe4ssConsole);
                    }

                    if (!File.Exists(localGuestExe))
                    {
                        AppendLog($"ОШИБКА: не найден {localGuestExe}. Скачай актуальный релиз с GitHub Releases.");
                        PushToast("Не найден PukeySidecar.Cli.exe", "error");
                        SetRunningState(false);
                        return;
                    }

                    if (_config.VerifyLanFiles)
                    {
                        var verify = await LanSyncClient.VerifyWithHostAsync(
                            hostIp,
                            syncPort,
                            ProtocolVersion,
                            _modVersion,
                            localGuestExe,
                            localLua,
                            AppendLog,
                            _opCts.Token);

                        if (verify.Reachable && !verify.Compatible)
                        {
                            PushToast("Версия или файлы не совпадают с Host — обнови мод из GitHub Releases", "error");
                            SetRunningState(false);
                            _ = CheckGitHubUpdateAsync(silent: false);
                            return;
                        }

                        if (!verify.Reachable)
                        {
                            AppendLog("[VERIFY] Продолжаем подключение напрямую к игровому порту (офлайн/закрыт порт проверки). Совместимость версий проверит RoomLobby.");
                        }
                    }
                    else
                    {
                        AppendLog("[VERIFY] Предварительная проверка файлов LAN отключена в настройках (verifyLanFiles=false).");
                    }

                    string reconnectFlags = !string.IsNullOrWhiteSpace(reconnectMatch) && reconnectSeq.HasValue
                        ? $" --reconnect-match {reconnectMatch} --reconnect-seq {reconnectSeq.Value}"
                        : "";
                    StartSidecarProcess(localGuestExe, $"--guest --connect {hostIp}:{matchPort} --clear-spool{reconnectFlags}");
                }
                else
                {
                    if (!File.Exists(localGuestExe))
                    {
                        AppendLog($"ОШИБКА: не найден {localGuestExe} для режима Relay.");
                        PushToast("Не найден PukeySidecar.Cli.exe", "error");
                        SetRunningState(false);
                        return;
                    }

                    string reconnectFlags = !string.IsNullOrWhiteSpace(reconnectMatch) && reconnectSeq.HasValue
                        ? $" --reconnect-match {reconnectMatch} --reconnect-seq {reconnectSeq.Value}"
                        : "";
                    StartSidecarProcess(localGuestExe, $"--guest --relay \"{relayUrl}\" --clear-spool{reconnectFlags}");
                }
            }
        }
        catch (Exception ex)
        {
            AppendLog($"ОШИБКА запуска: {ex.Message}");
            PushToast("Ошибка запуска", "error");
            StopAll();
        }
    }

    private void StartSidecarProcess(string exePath, string arguments)
    {
        arguments += $" --lobby --room {_config.RoomId.Trim()}";
        AppendLog($"Запуск: \"{exePath}\" {arguments}");
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = arguments,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                AppendLog(e.Data);
                ParseSidecarLine(proc, e.Data);
            }
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
                AppendLog("[ERR] " + e.Data);
        };
        proc.Exited += (_, _) =>
        {
            if (!IsDisposed)
            {
                int? exitCode = TryGetExitCode(proc);
                BeginInvoke(() =>
                {
                    AppendLog(exitCode.HasValue ? $"Sidecar завершился (код {exitCode.Value})." : "Sidecar завершился.");
                    if (_sidecarProcess == proc)
                    {
                        _sidecarProcess = null;
                        if (_syncServer is null)
                            SetRunningState(false);
                        else
                            PushState();
                    }
                });
            }
        };

        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        _sidecarProcess = proc;
        PushState();
    }

    private void ParseSidecarLine(Process proc, string line)
    {
        if (IsDisposed) return;

        bool changed = false;

        if (line.StartsWith("[ROOM]", StringComparison.Ordinal))
        {
            BeginInvoke(() =>
            {
                if (_sidecarProcess != proc) return;
                _roomRaw = line;
                var mMod = RoomModRegex.Match(line);
                if (mMod.Success) _modVersion = mMod.Groups[1].Value;
                var mHost = RoomHostRegex.Match(line);
                if (mHost.Success) _hostStatus = mHost.Groups[1].Value.ToLowerInvariant();
                var mGuest = RoomGuestRegex.Match(line);
                if (mGuest.Success) _guestStatus = mGuest.Groups[1].Value.ToLowerInvariant();

                if (line.Contains("PAUSED(", StringComparison.OrdinalIgnoreCase))
                {
                    _matchState = "paused";
                    _isPaused = true;
                    var mReason = PausedReasonRegex.Match(line);
                    if (mReason.Success) _pauseReason = mReason.Groups[1].Value;
                    if (string.IsNullOrWhiteSpace(_pauseBannerText))
                        _pauseBannerText = "ПАУЗА: соперник отключился / расхождение seq — ожидание переподключения или выход";
                }
                else if (line.Contains("MatchStarted", StringComparison.OrdinalIgnoreCase))
                {
                    _matchState = "playing";
                    _isPaused = false;
                    _pauseReason = "";
                    _pauseBannerText = "";
                }
                else if (line.Contains("waiting", StringComparison.OrdinalIgnoreCase))
                {
                    _matchState = "waiting";
                    _isPaused = false;
                    _pauseReason = "";
                    _pauseBannerText = "";
                }

                PushState();
            });
            return;
        }

        var mSeq = SeqRegex.Match(line);
        if (mSeq.Success && int.TryParse(mSeq.Groups[1].Value, out int parsedSeq))
        {
            _lastSeq = parsedSeq;
        }
        var mMatch = MatchIdRegex.Match(line);
        if (mMatch.Success)
        {
            _lastMatchId = mMatch.Groups[1].Value;
        }

        int pauseIdx = line.IndexOf("ПАУЗА:", StringComparison.Ordinal);
        if (pauseIdx >= 0)
        {
            string pauseText = line[pauseIdx..].Trim();
            BeginInvoke(() =>
            {
                if (_sidecarProcess != proc) return;
                _isPaused = true;
                _matchState = "paused";
                _pauseBannerText = pauseText;
                PushState();
            });
            return;
        }

        if (line.Contains("ReconnectAccepted", StringComparison.Ordinal) ||
            line.Contains("Guest B reconnected", StringComparison.Ordinal))
        {
            BeginInvoke(() =>
            {
                if (_sidecarProcess != proc) return;
                _isPaused = false;
                _pauseReason = "";
                _pauseBannerText = "";
                _matchState = "playing";
                PushState();
            });
            return;
        }

        if (line.StartsWith("[STEAM", StringComparison.Ordinal))
        {
            BeginInvoke(() =>
            {
                if (_sidecarProcess != proc) return;
                _steamRaw = line;
                var mLobby = SteamLobbyRegex.Match(line);
                if (mLobby.Success)
                {
                    _steamLobbyId = mLobby.Groups[1].Value;
                    _steamConnected = true;
                    changed = true;
                }
                var mOverlay = SteamOverlayRegex.Match(line);
                if (mOverlay.Success)
                {
                    _steamOverlayOn = mOverlay.Groups[1].Value.Equals("on", StringComparison.OrdinalIgnoreCase);
                    changed = true;
                }
                var mPeer = SteamPeerRegex.Match(line);
                if (mPeer.Success)
                {
                    string rawName = mPeer.Groups[1].Value.Trim();
                    // Clean garbled ??? names if Windows console encoding mangled non-ASCII
                    _steamPeerName = rawName.All(c => c == '?' || c == '\uFFFD') ? "Steam Friend" : rawName;
                    string newPeerId = mPeer.Groups[2].Value;
                    if (!string.Equals(_steamPeerId, newPeerId, StringComparison.Ordinal))
                    {
                        _steamPeerId = newPeerId;
                        _peerSteamAvatar = null;
                        _loadedPeerAvatarForId = "";
                        _ = LoadPeerSteamAvatarAsync(newPeerId);
                    }
                    changed = true;
                }

                if (changed || line.StartsWith("[STEAM]", StringComparison.Ordinal))
                    PushState();
            });
        }
    }

    private static bool IsProcessAlive(Process? proc)
    {
        if (proc is null) return false;
        try { return !proc.HasExited; }
        catch { return false; }
    }

    private static int? TryGetExitCode(Process? proc)
    {
        if (proc is null) return null;
        try { return proc.ExitCode; }
        catch { return null; }
    }

    private void SendLobbyCommand(string command)
    {
        var proc = _sidecarProcess;
        if (!IsProcessAlive(proc)) return;
        try
        {
            proc!.StandardInput.WriteLine(command);
            proc.StandardInput.Flush();
        }
        catch (Exception ex)
        {
            AppendLog("[ERR] " + ex.Message);
        }
    }

    private void SendSidecarCommand(string cmd)
    {
        var proc = _sidecarProcess;
        if (string.IsNullOrEmpty(cmd) || !IsProcessAlive(proc))
            return;

        try
        {
            proc!.StandardInput.WriteLine(cmd);
            proc.StandardInput.Flush();
            AppendLog($"> {cmd}");
        }
        catch (Exception ex)
        {
            AppendLog($"[ERR] Ошибка отправки команды: {ex.Message}");
        }
    }

    private void StopAll(bool pushState = true)
    {
        try { _opCts?.Cancel(); } catch { /* ignore */ }
        _opCts?.Dispose();
        _opCts = null;

        if (_syncServer is not null)
        {
            _syncServer.Stop();
            _syncServer.Dispose();
            _syncServer = null;
        }

        var procToStop = _sidecarProcess;
        _sidecarProcess = null;
        if (procToStop is not null)
        {
            try
            {
                if (!procToStop.HasExited)
                {
                    try { procToStop.StandardInput.WriteLine("leave"); } catch { /* ignore */ }
                    if (!procToStop.WaitForExit(1000))
                        procToStop.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Ignore cleanup error.
            }
            try { procToStop.Dispose(); } catch { /* ignore */ }
            AppendLog("Sidecar остановлен.");
        }

        SetRunningState(false, pushState);
    }

    private bool TryFocusRunningGame()
    {
        try
        {
            string[] names = ["PUKEY_GODDESS_SHOT_TRICK-Win64-Shipping", "PUKEY_GODDESS_SHOT_TRICK"];
            foreach (string procName in names)
            {
                foreach (var p in Process.GetProcessesByName(procName))
                {
                    try
                    {
                        if (p.MainWindowHandle != IntPtr.Zero)
                        {
                            if (IsIconic(p.MainWindowHandle))
                                ShowWindow(p.MainWindowHandle, SwRestore);
                            SetForegroundWindow(p.MainWindowHandle);
                            return true;
                        }
                    }
                    finally
                    {
                        p.Dispose();
                    }
                }
            }
        }
        catch
        {
            // Fall through to launch.
        }
        return false;
    }

    private void LaunchGame()
    {
        if (TryFocusRunningGame())
        {
            PushToast("Переключение в окно игры…", "info");
            return;
        }

        string gameDir = _config.GameDirectory.Trim();
        if (!GameModInstaller.IsValidGameDirectory(gameDir))
        {
            AppendLog("ОШИБКА: укажи корректную папку игры перед запуском.");
            PushToast("Укажи папку игры в Установщике", "warn");
            return;
        }

        string exe = GameModInstaller.ResolveGameExePath(gameDir);
        if (!File.Exists(exe))
        {
            AppendLog($"ОШИБКА: не найден исполняемый файл игры: {exe}");
            PushToast("Не найден .exe файл игры", "error");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? gameDir,
                UseShellExecute = true,
            });
            AppendLog($"Игра запущена: {exe}");
            PushToast("Игра запускается...", "success");
        }
        catch (Exception ex)
        {
            AppendLog($"[ERR] Не удалось запустить игру: {ex.Message}");
            PushToast("Не удалось запустить игру", "error");
        }
    }

    private void OpenFirewallPorts()
    {
        int matchPort = ClampPort(_config.MatchPort, 7777);
        int syncPort = ClampPort(_config.SyncPort, 7778);
        string cmd =
            $"netsh advfirewall firewall delete rule name=\"PUKEY Online Host\" >nul 2>&1 & " +
            $"netsh advfirewall firewall add rule name=\"PUKEY Online Host\" dir=in action=allow protocol=TCP localport={matchPort},{syncPort}";

        try
        {
            var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {cmd}",
                Verb = "runas",
                UseShellExecute = true,
            });
            proc?.WaitForExit(5000);
            AppendLog($"Правило брандмауэра Windows обновлено для TCP портов {matchPort}, {syncPort}.");
            PushToast($"Порты {matchPort}/{syncPort} открыты", "success");
        }
        catch (Exception ex)
        {
            AppendLog($"[ERR] Открытие портов отменено или не удалось: {ex.Message}");
            PushToast("Открытие портов отменено", "warn");
        }
    }

    private void SetRunningState(bool running, bool pushState = true)
    {
        _isRunning = running;
        if (running)
        {
            _roomRaw = "Подключение…";
            _matchState = "connecting";
        }
        else
        {
            _roomRaw = "Вне комнаты";
            _hostStatus = "offline";
            _guestStatus = "offline";
            _matchState = "idle";
            _isPaused = false;
            _pauseReason = "";
            _pauseBannerText = "";
            _steamRaw = "Steam: не подключён";
            _steamConnected = false;
            _steamLobbyId = "";
            _steamOverlayOn = null;
            _steamPeerName = "";
            _steamPeerId = "";
            _peerSteamAvatar = null;
            _loadedPeerAvatarForId = "";
        }

        if (pushState)
            PushState();
    }

    private void AppendLog(string line)
    {
        if (IsDisposed) return;

        if (InvokeRequired)
        {
            BeginInvoke(() => AppendLog(line));
            return;
        }

        string level = ClassifyLog(line);
        var entry = new LogEntry(DateTime.Now.ToString("HH:mm:ss"), line, level);
        _logHistory.Add(entry);
        if (_logHistory.Count > 500)
            _logHistory.RemoveAt(0);

        if (_webReady)
            PostJson(new { type = "log", entry });

        int idx = line.IndexOf("ФИНАЛ ПАРТИИ:", StringComparison.Ordinal);
        if (idx >= 0)
        {
            _matchOutcome = line[idx..].Trim();
            _matchState = "finished";
            PushState();
        }
    }

    private static string ClassifyLog(string line)
    {
        if (line.StartsWith("[ERR]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("ОШИБКА", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("ERROR", StringComparison.OrdinalIgnoreCase))
            return "error";
        if (line.StartsWith("[ROOM]", StringComparison.OrdinalIgnoreCase))
            return "room";
        if (line.StartsWith("[STEAM", StringComparison.OrdinalIgnoreCase))
            return "steam";
        if (line.StartsWith("[HOST]", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("[GUEST]", StringComparison.OrdinalIgnoreCase))
            return "host";
        if (line.StartsWith("> ", StringComparison.Ordinal))
            return "cmd";
        return "info";
    }

    private void PushState()
    {
        if (!_webReady || IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(PushState);
            return;
        }

        PostJson(new
        {
            type = "state",
            config = _config,
            running = _isRunning,
            sidecarAlive = IsProcessAlive(_sidecarProcess),
            lanIps = GetLocalLanIpv4Addresses(),
            gameDirValid = GameModInstaller.IsValidGameDirectory(_config.GameDirectory),
            ue4ssInstalled = GameModInstaller.IsUe4ssInstalled(_config.GameDirectory),
            ue58PatchApplied = GameModInstaller.IsUe58PatchApplied(_config.GameDirectory),
            steamDllInstalled = GameModInstaller.IsSteamDllInstalled(_config.GameDirectory),
            installingUe4ss = _installingUe4ss,
            installProgress = new
            {
                active = _installingUe4ss,
                step = _installStep,
                pct = _installPct,
                detail = _installDetail,
            },
            modInstalled = GameModInstaller.IsModInstalled(_config.GameDirectory),
            modUpToDate = GameModInstaller.IsModUpToDate(_config.GameDirectory),
            modShaShort = GameModInstaller.GetInstalledMainLuaSha256Short(_config.GameDirectory),
            modVersion = _modVersion,
            update = new
            {
                checking = _checkingUpdate,
                available = _latestRelease?.UpdateAvailable ?? false,
                latestVersion = _latestRelease?.LatestVersion ?? _modVersion,
                hasDownload = !string.IsNullOrEmpty(_latestRelease?.DownloadUrl),
            },
            room = new
            {
                raw = _roomRaw,
                hostStatus = _hostStatus,
                guestStatus = _guestStatus,
                matchState = _matchState,
                paused = _isPaused,
                pauseReason = _pauseReason,
                pauseBannerText = _pauseBannerText,
                lastMatchId = _lastMatchId,
                lastSeq = _lastSeq,
            },
            steam = new
            {
                raw = _steamRaw,
                connected = _steamConnected,
                lobbyId = _steamLobbyId,
                overlayOn = _steamOverlayOn,
                peerName = _steamPeerName,
                peerId = _steamPeerId,
                localId = _localSteamId,
                localName = _localSteamName,
                localAvatar = _localSteamAvatar,
                peerAvatar = _peerSteamAvatar,
            },
            matchOutcome = _matchOutcome,
            isMaximized = WindowState == FormWindowState.Maximized,
        });
    }

    private void PushToast(string text, string kind = "info")
    {
        if (!_webReady || IsDisposed) return;
        PostJson(new { type = "toast", text, kind });
    }

    private void PostJson(object payload)
    {
        try
        {
            _webView.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(payload, JsonOpts));
        }
        catch
        {
            // Ignore post errors while closing.
        }
    }

    private static string[] GetLocalLanIpv4Addresses()
    {
        var list = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up && ni.OperationalStatus != OperationalStatus.Unknown)
                    continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;
                    string ip = ua.Address.ToString();
                    if (ip.StartsWith("127.", StringComparison.Ordinal) || ip.StartsWith("169.254.", StringComparison.Ordinal))
                        continue;
                    if (!list.Contains(ip, StringComparer.Ordinal))
                        list.Add(ip);
                }
            }
        }
        catch
        {
            // Fall back below (e.g. under Wine/Proton).
        }

        if (list.Count == 0)
        {
            try
            {
                using var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                udp.Connect("8.8.8.8", 65530);
                if (udp.LocalEndPoint is System.Net.IPEndPoint ep)
                {
                    string ip = ep.Address.ToString();
                    if (!ip.StartsWith("127.", StringComparison.Ordinal) && !ip.StartsWith("169.254.", StringComparison.Ordinal))
                        list.Add(ip);
                }
            }
            catch
            {
                // Best effort.
            }
        }

        if (list.Count == 0)
        {
            try
            {
                foreach (var addr in System.Net.Dns.GetHostAddresses(System.Net.Dns.GetHostName()))
                {
                    if (addr.AddressFamily != AddressFamily.InterNetwork)
                        continue;
                    string ip = addr.ToString();
                    if (!ip.StartsWith("127.", StringComparison.Ordinal) && !ip.StartsWith("169.254.", StringComparison.Ordinal) && !list.Contains(ip, StringComparer.Ordinal))
                        list.Add(ip);
                }
            }
            catch
            {
                // Best effort.
            }
        }

        return list.ToArray();
    }

    private sealed record LogEntry(string Time, string Text, string Level);
}
