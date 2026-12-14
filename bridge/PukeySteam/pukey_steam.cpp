// IAM-21: Native x64 Steam Lobby, Overlay Invite & Valve SDR Gateway DLL (pukey_steam.dll).
// Loaded inside PUKEY_GODDESS_SHOT_TRICK-Win64-Shipping.exe via UE4SS Lua package.loadlib.
// Shares the live steam_api64.dll (Steamworks v164) session and Steam Overlay with the game.
// Bridges local C# Sidecar over 127.0.0.1:7779 (JSONL v0) to remote friend over ISteamNetworkingMessages.

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif

#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>

#include <atomic>
#include <cctype>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <fstream>
#include <mutex>
#include <sstream>
#include <string>
#include <thread>
#include <vector>

#include "steam_flat.h"

#pragma comment(lib, "ws2_32.lib")

namespace pukey_steam {

static constexpr uint16_t kDefaultGatewayPort = 7779;
static constexpr int kSteamChannel = 0;
static constexpr size_t kMaxLineBytes = 256 * 1024;
static constexpr int kMaxLobbyMembers = 2;

// -----------------------------------------------------------------------------
// Logging (never logs game JSONL payload contents to preserve T07)
// -----------------------------------------------------------------------------
class Logger {
public:
    void Init() {
        std::lock_guard<std::mutex> lock(mu_);
        if (initialized_) return;
        initialized_ = true;

        char localAppData[MAX_PATH] = {};
        DWORD len = GetEnvironmentVariableA("LOCALAPPDATA", localAppData, MAX_PATH);
        std::string dir = (len > 0 && len < MAX_PATH) ? std::string(localAppData) : ".";
        dir += "\\PUKEYOnline";
        CreateDirectoryA(dir.c_str(), nullptr);
        dir += "\\logs";
        CreateDirectoryA(dir.c_str(), nullptr);
        logPath_ = dir + "\\pukey_steam.log";
    }

    void Log(const std::string& msg) {
        std::lock_guard<std::mutex> lock(mu_);
        if (!initialized_) return;

        SYSTEMTIME st;
        GetLocalTime(&st);
        char prefix[64];
        std::snprintf(
            prefix, sizeof(prefix),
            "[%02u:%02u:%02u.%03u] ",
            st.wHour, st.wMinute, st.wSecond, st.wMilliseconds);

        std::ofstream ofs(logPath_, std::ios::app | std::ios::binary);
        if (ofs.is_open()) {
            ofs << prefix << msg << "\r\n";
        }
    }

private:
    std::mutex mu_;
    bool initialized_ = false;
    std::string logPath_;
};

// -----------------------------------------------------------------------------
// Minimal JSON helpers (escape & flat string field peek)
// -----------------------------------------------------------------------------
static std::string JsonEscape(const std::string& s) {
    std::string out;
    out.reserve(s.size() + 8);
    for (unsigned char c : s) {
        switch (c) {
            case '\\': out += "\\\\"; break;
            case '"':  out += "\\\""; break;
            case '\r': out += "\\r";  break;
            case '\n': out += "\\n";  break;
            case '\t': out += "\\t";  break;
            default:
                if (c < 0x20) {
                    char buf[8];
                    std::snprintf(buf, sizeof(buf), "\\u%04x", c);
                    out += buf;
                } else {
                    out.push_back(static_cast<char>(c));
                }
                break;
        }
    }
    return out;
}

static std::string PeekJsonStringField(const std::string& json, const char* fieldName) {
    std::string key = std::string("\"") + fieldName + "\"";
    size_t pos = json.find(key);
    if (pos == std::string::npos) return {};
    pos = json.find(':', pos + key.size());
    if (pos == std::string::npos) return {};
    pos++;
    while (pos < json.size() && std::isspace(static_cast<unsigned char>(json[pos]))) pos++;
    if (pos >= json.size() || json[pos] != '"') return {};
    pos++;
    std::string val;
    while (pos < json.size() && json[pos] != '"') {
        if (json[pos] == '\\' && pos + 1 < json.size()) {
            pos++;
        }
        val.push_back(json[pos++]);
    }
    return val;
}

static uint64_t ParseConnectLobbyFromCommandLine() {
    const char* cmd = GetCommandLineA();
    if (!cmd) return 0;
    const char* tag = std::strstr(cmd, "+connect_lobby");
    if (!tag) return 0;
    tag += std::strlen("+connect_lobby");
    while (*tag && std::isspace(static_cast<unsigned char>(*tag))) tag++;
    if (!*tag || !std::isdigit(static_cast<unsigned char>(*tag))) return 0;
    return std::strtoull(tag, nullptr, 10);
}

static uint16_t ResolveGatewayPort() {
    char buf[32] = {};
    DWORD len = GetEnvironmentVariableA("PUKEY_STEAM_PORT", buf, sizeof(buf));
    if (len > 0 && len < sizeof(buf)) {
        int parsed = std::atoi(buf);
        if (parsed >= 1024 && parsed <= 65535) {
            return static_cast<uint16_t>(parsed);
        }
    }
    return kDefaultGatewayPort;
}

// -----------------------------------------------------------------------------
// Steam Gateway Controller
// -----------------------------------------------------------------------------
class SteamGateway {
public:
    static SteamGateway& Instance() {
        static SteamGateway g;
        return g;
    }

    void Initialize() {
        std::lock_guard<std::mutex> lock(initMu_);
        if (started_) return;

        logger_.Init();
        port_ = ResolveGatewayPort();
        logger_.Log("PUKEY Steam Gateway initializing (port=" + std::to_string(port_) + ")");

        // Check command line for +connect_lobby <id>
        uint64_t cmdLobby = ParseConnectLobbyFromCommandLine();
        if (cmdLobby != 0) {
            logger_.Log("Detected +connect_lobby " + std::to_string(cmdLobby) + " in command line");
            pendingCmdLineLobby_ = cmdLobby;
        }

        // Start loopback TCP server thread immediately so Sidecar can connect even before Steam finishes init.
        stopRequested_.store(false);
        tcpThread_ = std::thread([this]() { TcpServerLoop(); });
        started_ = true;

        // Try immediate Steam attachment (also retried lazily in TickOnGameThread if steam_api64.dll loads later).
        TryAttachSteam();
    }

    void Shutdown() {
        std::lock_guard<std::mutex> lock(initMu_);
        if (!started_) return;
        logger_.Log("Shutting down PUKEY Steam Gateway");

        stopRequested_.store(true);
        if (tcpThread_.joinable()) {
            tcpThread_.join();
        }

        {
            std::lock_guard<std::mutex> sl(steamMu_);
            LeaveLobbyInternal(/*notifySidecar=*/false);
            UnregisterCallbacksInternal();
        }

        started_ = false;
    }

    void QueueCreateAndInvite() {
        std::lock_guard<std::mutex> ql(cmdMu_);
        cmdQueue_.push_back({CmdKind::CreateAndInvite, 0, {}});
    }

    void QueueInviteAgain() {
        std::lock_guard<std::mutex> ql(cmdMu_);
        cmdQueue_.push_back({CmdKind::InviteAgain, 0, {}});
    }

    void QueueLeaveLobby() {
        std::lock_guard<std::mutex> ql(cmdMu_);
        cmdQueue_.push_back({CmdKind::LeaveLobby, 0, {}});
    }

    void QueueStatus() {
        std::lock_guard<std::mutex> ql(cmdMu_);
        cmdQueue_.push_back({CmdKind::Status, 0, {}});
    }

    void QueueSendGameLine(std::string line) {
        std::lock_guard<std::mutex> ql(cmdMu_);
        if (cmdQueue_.size() < 2048) {
            cmdQueue_.push_back({CmdKind::SendGameLine, 0, std::move(line)});
        }
    }

    // Must be called periodically on the Unreal Engine game thread (via PukeyBridge LoopAsync + ExecuteInGameThread).
    void TickOnGameThread() {
        if (!started_) return;

        std::lock_guard<std::mutex> sl(steamMu_);
        if (!steamAttached_) {
            TryAttachSteamLocked();
        }

        if (steamAttached_) {
            // Pump Steam callbacks on UE game thread so lobby/SDR events fire reliably.
            if (api_.RunCallbacks) {
                api_.RunCallbacks();
            }

            // Auto-join +connect_lobby once Steam is attached.
            if (pendingCmdLineLobby_ != 0 && currentLobbyId_ == 0 && pendingJoinLobbyCall_ == k_uAPICallInvalid) {
                uint64_t lobbyToJoin = pendingCmdLineLobby_;
                pendingCmdLineLobby_ = 0;
                JoinLobbyInternal(lobbyToJoin);
            }

            PollApiCallsLocked();
            ReceiveSteamMessagesLocked();
        }

        DrainCommandsLocked();
    }

private:
    enum class CmdKind {
        CreateAndInvite,
        InviteAgain,
        LeaveLobby,
        Status,
        SendGameLine,
    };

    struct QueuedCommand {
        CmdKind kind;
        uint64_t arg;
        std::string payload;
    };

    // Concrete CCallbackBase adapters for Steamworks v164
    template <typename TParam, int KCallbackId>
    class CallbackAdapter final : public CCallbackBase {
    public:
        using HandlerFn = void (SteamGateway::*)(const TParam*);

        CallbackAdapter(SteamGateway* owner, HandlerFn handler)
            : owner_(owner), handler_(handler) {}

        void Run(void* pvParam) override {
            if (owner_ && handler_ && pvParam) {
                (owner_->*handler_)(reinterpret_cast<const TParam*>(pvParam));
            }
        }

        void Run(void* pvParam, bool /*bIOFailure*/, SteamAPICall_t /*hSteamAPICall*/) override {
            Run(pvParam);
        }

        int GetCallbackSizeBytes() override {
            return static_cast<int>(sizeof(TParam));
        }

    private:
        SteamGateway* owner_;
        HandlerFn handler_;
    };

    SteamGateway()
        : cbJoinRequested_(this, &SteamGateway::OnGameLobbyJoinRequested),
          cbLobbyEnter_(this, &SteamGateway::OnLobbyEnter),
          cbLobbyChatUpdate_(this, &SteamGateway::OnLobbyChatUpdate) {}

    void TryAttachSteam() {
        std::lock_guard<std::mutex> sl(steamMu_);
        TryAttachSteamLocked();
    }

    void TryAttachSteamLocked() {
        if (steamAttached_) return;
        if (!api_.LoadFromLoadedModule()) {
            return;
        }

        void* user = api_.SteamUser ? api_.SteamUser() : nullptr;
        void* utils = api_.SteamUtils ? api_.SteamUtils() : nullptr;
        void* mm = api_.SteamMatchmaking ? api_.SteamMatchmaking() : nullptr;
        void* friends = api_.SteamFriends ? api_.SteamFriends() : nullptr;
        void* netMsg = api_.SteamNetworkingMessages ? api_.SteamNetworkingMessages() : nullptr;
        void* netUtils = api_.SteamNetworkingUtils ? api_.SteamNetworkingUtils() : nullptr;

        if (!user || !utils || !mm || !friends || !netMsg || !netUtils) {
            return;
        }

        localSteamId_ = api_.GetSteamID(user);
        if (localSteamId_ == 0) {
            return;
        }

        const char* name = api_.GetPersonaName(friends);
        localName_ = name ? std::string(name) : "Player";
        appId_ = api_.GetAppID(utils);
        overlayEnabled_ = api_.IsOverlayEnabled(utils);

        // Initialize Valve SDR relay network access & session callbacks.
        api_.InitRelayNetworkAccess(netUtils);
        api_.SetGlobalCallback_MessagesSessionRequest(netUtils, &SteamGateway::StaticOnSessionRequest);
        api_.SetGlobalCallback_MessagesSessionFailed(netUtils, &SteamGateway::StaticOnSessionFailed);

        // Register lobby & invite callbacks.
        api_.RegisterCallback(&cbJoinRequested_, k_iCallback_GameLobbyJoinRequested);
        api_.RegisterCallback(&cbLobbyEnter_, k_iCallback_LobbyEnter);
        api_.RegisterCallback(&cbLobbyChatUpdate_, k_iCallback_LobbyChatUpdate);
        callbacksRegistered_ = true;

        steamAttached_ = true;
        logger_.Log(
            "Attached to live steam_api64.dll! AppID=" + std::to_string(appId_) +
            " SteamID=" + std::to_string(localSteamId_) +
            " Name=" + localName_ +
            " OverlayEnabled=" + std::string(overlayEnabled_ ? "true" : "false"));

        EnqueueToSidecar(BuildStatusJson());
    }

    void UnregisterCallbacksInternal() {
        if (callbacksRegistered_ && api_.UnregisterCallback) {
            api_.UnregisterCallback(&cbJoinRequested_);
            api_.UnregisterCallback(&cbLobbyEnter_);
            api_.UnregisterCallback(&cbLobbyChatUpdate_);
            callbacksRegistered_ = false;
        }
    }

    // -------------------------------------------------------------------------
    // Steam Callbacks
    // -------------------------------------------------------------------------
    static void StaticOnSessionRequest(SteamNetworkingMessagesSessionRequest_t* param) {
        if (!param) return;
        SteamGateway::Instance().OnSessionRequest(param);
    }

    static void StaticOnSessionFailed(SteamNetworkingMessagesSessionFailed_t* param) {
        if (!param) return;
        SteamGateway::Instance().OnSessionFailed(param);
    }

    void OnSessionRequest(const SteamNetworkingMessagesSessionRequest_t* param) {
        if (!steamAttached_ || !api_.IdentityGetSteamID64) return;
        uint64_t remoteId = api_.IdentityGetSteamID64(&param->m_identityRemote);
        if (remoteId == 0 || remoteId == localSteamId_) return;

        // Security check: ONLY accept SDR sessions from a member of our current 2-player lobby!
        bool allowed = (remoteId == peerSteamId_) || IsMemberOfCurrentLobbyLocked(remoteId);
        if (!allowed) {
            logger_.Log("Rejected SDR session request from non-lobby SteamID=" + std::to_string(remoteId));
            return;
        }

        void* netMsg = api_.SteamNetworkingMessages();
        if (netMsg && api_.AcceptSessionWithUser(netMsg, &param->m_identityRemote)) {
            logger_.Log("Accepted Valve SDR session with lobby peer SteamID=" + std::to_string(remoteId));
        }
    }

    void OnSessionFailed(const SteamNetworkingMessagesSessionFailed_t* /*param*/) {
        logger_.Log("Valve SDR session failed callback received");
    }

    void OnGameLobbyJoinRequested(const GameLobbyJoinRequested_t* param) {
        if (!param || param->m_steamIDLobby == 0) return;
        logger_.Log(
            "GameLobbyJoinRequested_t: lobby=" + std::to_string(param->m_steamIDLobby) +
            " fromFriend=" + std::to_string(param->m_steamIDFriend));
        JoinLobbyInternal(param->m_steamIDLobby);
    }

    void OnLobbyEnter(const LobbyEnter_t* param) {
        if (!param) return;
        logger_.Log(
            "LobbyEnter_t: lobby=" + std::to_string(param->m_ulSteamIDLobby) +
            " response=" + std::to_string(param->m_EChatRoomEnterResponse));

        if (param->m_EChatRoomEnterResponse != k_EChatRoomEnterResponseSuccess) {
            EnqueueToSidecar(BuildErrorJson("lobby_enter_failed", "Failed to enter Steam lobby (code=" + std::to_string(param->m_EChatRoomEnterResponse) + ")"));
            return;
        }

        void* mm = api_.SteamMatchmaking();
        if (!mm) return;

        int members = api_.GetNumLobbyMembers(mm, param->m_ulSteamIDLobby);
        if (members > kMaxLobbyMembers) {
            logger_.Log("Lobby has >2 members (" + std::to_string(members) + "); leaving.");
            api_.LeaveLobby(mm, param->m_ulSteamIDLobby);
            EnqueueToSidecar(BuildErrorJson("lobby_full", "Steam lobby already has 2 players"));
            return;
        }

        currentLobbyId_ = param->m_ulSteamIDLobby;
        uint64_t ownerId = api_.GetLobbyOwner(mm, currentLobbyId_);
        isHost_ = (ownerId == localSteamId_);

        if (!isHost_ && ownerId != 0) {
            SetPeerLocked(ownerId);
            EnqueueToSidecar(BuildLobbyJoinedJson(currentLobbyId_, ownerId, peerName_));
            EnqueueToSidecar(BuildPeerJoinedJson(currentLobbyId_, ownerId, peerName_, false));
        } else {
            // Scan existing members in case friend is already present.
            SyncPeerFromLobbyMembersLocked();
        }

        EnqueueToSidecar(BuildStatusJson());
    }

    void OnLobbyChatUpdate(const LobbyChatUpdate_t* param) {
        if (!param || param->m_ulSteamIDLobby != currentLobbyId_) return;

        uint64_t changedUser = param->m_ulSteamIDUserChanged;
        uint32_t change = param->m_rgfChatMemberStateChange;
        if (changedUser == localSteamId_) return;

        logger_.Log(
            "LobbyChatUpdate_t: lobby=" + std::to_string(param->m_ulSteamIDLobby) +
            " user=" + std::to_string(changedUser) +
            " flags=" + std::to_string(change));

        if (change & k_EChatMemberStateChangeEntered) {
            if (peerSteamId_ != 0 && peerSteamId_ != changedUser) {
                logger_.Log("Ignoring extra lobby member " + std::to_string(changedUser) + " (2-player limit)");
                return;
            }
            SetPeerLocked(changedUser);
            EnqueueToSidecar(BuildPeerJoinedJson(currentLobbyId_, peerSteamId_, peerName_, isHost_));
            EnqueueToSidecar(BuildStatusJson());
        } else if (change & (k_EChatMemberStateChangeLeft | k_EChatMemberStateChangeDisconnected | k_EChatMemberStateChangeKicked | k_EChatMemberStateChangeBanned)) {
            if (changedUser == peerSteamId_) {
                uint64_t leftId = peerSteamId_;
                ClosePeerSessionLocked();
                peerSteamId_ = 0;
                peerName_.clear();
                EnqueueToSidecar(BuildPeerLeftJson(currentLobbyId_, leftId, "peer_left_lobby"));
                EnqueueToSidecar(BuildStatusJson());
            }
        }
    }

    // -------------------------------------------------------------------------
    // Steam API Operations (called on UE game thread under steamMu_)
    // -------------------------------------------------------------------------
    void PollApiCallsLocked() {
        void* utils = api_.SteamUtils();
        if (!utils) return;

        if (pendingCreateLobbyCall_ != k_uAPICallInvalid) {
            bool failed = false;
            if (api_.IsAPICallCompleted(utils, pendingCreateLobbyCall_, &failed)) {
                LobbyCreated_t res{};
                bool callFailed = false;
                bool got = api_.GetAPICallResult(utils, pendingCreateLobbyCall_, &res, sizeof(res), k_iCallback_LobbyCreated, &callFailed);
                pendingCreateLobbyCall_ = k_uAPICallInvalid;

                if (got && !failed && !callFailed && res.m_eResult == k_EResultOK && res.m_ulSteamIDLobby != 0) {
                    currentLobbyId_ = res.m_ulSteamIDLobby;
                    isHost_ = true;
                    peerSteamId_ = 0;
                    peerName_.clear();
                    overlayEnabled_ = api_.IsOverlayEnabled(utils);

                    logger_.Log("LobbyCreated_t OK! lobbyId=" + std::to_string(currentLobbyId_) + " overlayEnabled=" + std::string(overlayEnabled_ ? "true" : "false"));

                    // Open native Steam Overlay "Invite Friends" dialog right over the game!
                    void* friends = api_.SteamFriends();
                    if (friends) {
                        api_.ActivateGameOverlayInviteDialog(friends, currentLobbyId_);
                        logger_.Log("Activated Steam Overlay Invite Dialog for lobby " + std::to_string(currentLobbyId_));
                    }

                    EnqueueToSidecar(BuildLobbyCreatedJson(currentLobbyId_, overlayEnabled_));
                    EnqueueToSidecar(BuildStatusJson());
                } else {
                    logger_.Log("CreateLobby failed: got=" + std::to_string(got) + " eResult=" + std::to_string(res.m_eResult));
                    EnqueueToSidecar(BuildErrorJson("create_lobby_failed", "Steam CreateLobby failed (EResult=" + std::to_string(res.m_eResult) + ")"));
                }
            }
        }

        if (pendingJoinLobbyCall_ != k_uAPICallInvalid) {
            bool failed = false;
            if (api_.IsAPICallCompleted(utils, pendingJoinLobbyCall_, &failed)) {
                LobbyEnter_t res{};
                bool callFailed = false;
                bool got = api_.GetAPICallResult(utils, pendingJoinLobbyCall_, &res, sizeof(res), k_iCallback_LobbyEnter, &callFailed);
                pendingJoinLobbyCall_ = k_uAPICallInvalid;
                if (got && !failed && !callFailed && res.m_ulSteamIDLobby != 0 && currentLobbyId_ != res.m_ulSteamIDLobby) {
                    OnLobbyEnter(&res);
                }
            }
        }
    }

    void CreateAndInviteInternal() {
        if (!steamAttached_) {
            EnqueueToSidecar(BuildErrorJson("steam_not_ready", "steam_api64.dll is not attached yet"));
            return;
        }

        // If already host of a lobby, just re-open the Steam Overlay invite dialog.
        if (currentLobbyId_ != 0 && isHost_) {
            InviteAgainInternal();
            return;
        }

        // Leave any previous lobby first.
        if (currentLobbyId_ != 0) {
            LeaveLobbyInternal(/*notifySidecar=*/false);
        }

        void* mm = api_.SteamMatchmaking();
        if (!mm) {
            EnqueueToSidecar(BuildErrorJson("matchmaking_unavailable", "ISteamMatchmaking unavailable"));
            return;
        }

        pendingCreateLobbyCall_ = api_.CreateLobby(mm, k_ELobbyTypeFriendsOnly, kMaxLobbyMembers);
        logger_.Log("CreateLobby(FriendsOnly, 2) requested, callHandle=" + std::to_string(pendingCreateLobbyCall_));
    }

    void InviteAgainInternal() {
        if (!steamAttached_ || currentLobbyId_ == 0) {
            EnqueueToSidecar(BuildErrorJson("no_lobby", "No active Steam lobby to invite into"));
            return;
        }
        void* friends = api_.SteamFriends();
        void* utils = api_.SteamUtils();
        if (utils) overlayEnabled_ = api_.IsOverlayEnabled(utils);
        if (friends) {
            api_.ActivateGameOverlayInviteDialog(friends, currentLobbyId_);
            logger_.Log("Re-opened Steam Overlay Invite Dialog for lobby " + std::to_string(currentLobbyId_));
            EnqueueToSidecar(BuildLobbyCreatedJson(currentLobbyId_, overlayEnabled_));
        }
    }

    void JoinLobbyInternal(uint64_t lobbyId) {
        if (!steamAttached_ || lobbyId == 0) return;
        if (currentLobbyId_ == lobbyId) return;
        if (currentLobbyId_ != 0) {
            LeaveLobbyInternal(/*notifySidecar=*/false);
        }
        void* mm = api_.SteamMatchmaking();
        if (!mm) return;
        pendingJoinLobbyCall_ = api_.JoinLobby(mm, lobbyId);
        logger_.Log("JoinLobby(" + std::to_string(lobbyId) + ") requested, callHandle=" + std::to_string(pendingJoinLobbyCall_));
    }

    void LeaveLobbyInternal(bool notifySidecar) {
        uint64_t oldLobby = currentLobbyId_;
        uint64_t oldPeer = peerSteamId_;

        ClosePeerSessionLocked();
        if (steamAttached_ && oldLobby != 0) {
            void* mm = api_.SteamMatchmaking();
            if (mm) {
                api_.LeaveLobby(mm, oldLobby);
                logger_.Log("Left Steam lobby " + std::to_string(oldLobby));
            }
        }

        currentLobbyId_ = 0;
        isHost_ = false;
        peerSteamId_ = 0;
        peerName_.clear();
        pendingCreateLobbyCall_ = k_uAPICallInvalid;
        pendingJoinLobbyCall_ = k_uAPICallInvalid;

        if (notifySidecar) {
            if (oldPeer != 0) {
                EnqueueToSidecar(BuildPeerLeftJson(oldLobby, oldPeer, "local_leave"));
            }
            EnqueueToSidecar(BuildStatusJson());
        }
    }

    void SetPeerLocked(uint64_t remoteId) {
        peerSteamId_ = remoteId;
        peerSessionAccepted_ = false;
        void* friends = api_.SteamFriends();
        const char* name = (friends && remoteId != 0) ? api_.GetFriendPersonaName(friends, remoteId) : nullptr;
        peerName_ = (name && *name) ? std::string(name) : std::to_string(remoteId);
        logger_.Log("Active lobby peer set: SteamID=" + std::to_string(peerSteamId_) + " Name=" + peerName_);
    }

    void SyncPeerFromLobbyMembersLocked() {
        if (!steamAttached_ || currentLobbyId_ == 0) return;
        void* mm = api_.SteamMatchmaking();
        if (!mm) return;
        int count = api_.GetNumLobbyMembers(mm, currentLobbyId_);
        for (int i = 0; i < count; ++i) {
            uint64_t member = api_.GetLobbyMemberByIndex(mm, currentLobbyId_, i);
            if (member != 0 && member != localSteamId_) {
                if (peerSteamId_ != member) {
                    SetPeerLocked(member);
                    EnqueueToSidecar(BuildPeerJoinedJson(currentLobbyId_, peerSteamId_, peerName_, isHost_));
                }
                break;
            }
        }
    }

    bool IsMemberOfCurrentLobbyLocked(uint64_t steamId) {
        if (!steamAttached_ || currentLobbyId_ == 0 || steamId == 0) return false;
        void* mm = api_.SteamMatchmaking();
        if (!mm) return false;
        int count = api_.GetNumLobbyMembers(mm, currentLobbyId_);
        for (int i = 0; i < count; ++i) {
            if (api_.GetLobbyMemberByIndex(mm, currentLobbyId_, i) == steamId) {
                return true;
            }
        }
        return false;
    }

    void ClosePeerSessionLocked() {
        if (!steamAttached_ || peerSteamId_ == 0) return;
        void* netMsg = api_.SteamNetworkingMessages();
        if (!netMsg) return;
        SteamNetworkingIdentity id{};
        api_.IdentityClear(&id);
        api_.IdentitySetSteamID64(&id, peerSteamId_);
        api_.CloseSessionWithUser(netMsg, &id);
    }

    void SendGameLineToPeerLocked(const std::string& line) {
        if (!steamAttached_ || peerSteamId_ == 0 || line.empty()) return;
        void* netMsg = api_.SteamNetworkingMessages();
        if (!netMsg) return;

        SteamNetworkingIdentity id{};
        api_.IdentityClear(&id);
        api_.IdentitySetSteamID64(&id, peerSteamId_);

        int flags = k_nSteamNetworkingSend_Reliable | k_nSteamNetworkingSend_AutoRestartBrokenSession;
        int er = api_.SendMessageToUser(
            netMsg,
            &id,
            line.data(),
            static_cast<uint32_t>(line.size()),
            flags,
            kSteamChannel);

        if (er != k_EResultOK) {
            logger_.Log("SendMessageToUser failed: EResult=" + std::to_string(er) + " bytes=" + std::to_string(line.size()));
            EnqueueToSidecar(BuildErrorJson("sdr_send_failed", "SendMessageToUser failed (EResult=" + std::to_string(er) + ")"));
        }
    }

    void ReceiveSteamMessagesLocked() {
        if (!steamAttached_) return;
        void* netMsg = api_.SteamNetworkingMessages();
        if (!netMsg) return;

        // Fallback for builds where SetGlobalCallback_MessagesSessionRequest does not fire:
        // periodically accept any pending session request from our active lobby peer.
        if (peerSteamId_ != 0 && !peerSessionAccepted_ && api_.AcceptSessionWithUser && api_.IdentityClear && api_.IdentitySetSteamID64) {
            SteamNetworkingIdentity id{};
            api_.IdentityClear(&id);
            api_.IdentitySetSteamID64(&id, peerSteamId_);
            if (api_.AcceptSessionWithUser(netMsg, &id)) {
                peerSessionAccepted_ = true;
                logger_.Log("Accepted pending Valve SDR session with lobby peer SteamID=" + std::to_string(peerSteamId_));
            }
        }

        SteamNetworkingMessage_t* msgs[32] = {};
        int count = api_.ReceiveMessagesOnChannel(netMsg, kSteamChannel, msgs, 32);
        for (int i = 0; i < count; ++i) {
            SteamNetworkingMessage_t* m = msgs[i];
            if (!m) continue;

            uint64_t senderId = api_.IdentityGetSteamID64(&m->m_identityPeer);
            if (senderId != 0 && (senderId == peerSteamId_ || IsMemberOfCurrentLobbyLocked(senderId))) {
                if (peerSteamId_ == 0) {
                    SetPeerLocked(senderId);
                    EnqueueToSidecar(BuildPeerJoinedJson(currentLobbyId_, peerSteamId_, peerName_, isHost_));
                }
                if (m->m_pData && m->m_cbSize > 0 && static_cast<size_t>(m->m_cbSize) <= kMaxLineBytes) {
                    std::string payload(reinterpret_cast<const char*>(m->m_pData), static_cast<size_t>(m->m_cbSize));
                    while (!payload.empty() && (payload.back() == '\n' || payload.back() == '\r')) {
                        payload.pop_back();
                    }
                    if (!payload.empty()) {
                        // Blindly forward raw JSONL line to Sidecar without inspecting secrets (T07).
                        EnqueueToSidecar(std::move(payload));
                    }
                }
            }

            api_.MessageRelease(m);
        }
    }

    void DrainCommandsLocked() {
        std::deque<QueuedCommand> local;
        {
            std::lock_guard<std::mutex> ql(cmdMu_);
            local.swap(cmdQueue_);
        }

        for (const auto& cmd : local) {
            switch (cmd.kind) {
                case CmdKind::CreateAndInvite:
                    CreateAndInviteInternal();
                    break;
                case CmdKind::InviteAgain:
                    InviteAgainInternal();
                    break;
                case CmdKind::LeaveLobby:
                    LeaveLobbyInternal(/*notifySidecar=*/true);
                    break;
                case CmdKind::Status:
                    if (steamAttached_) {
                        void* utils = api_.SteamUtils();
                        if (utils) overlayEnabled_ = api_.IsOverlayEnabled(utils);
                    }
                    EnqueueToSidecar(BuildStatusJson());
                    break;
                case CmdKind::SendGameLine:
                    SendGameLineToPeerLocked(cmd.payload);
                    break;
            }
        }
    }

    // -------------------------------------------------------------------------
    // Control JSON builders (v: 0)
    // -------------------------------------------------------------------------
    std::string BuildStatusJson() const {
        std::ostringstream oss;
        oss << "{\"v\":0,\"type\":\"SteamStatus\""
            << ",\"steamReady\":" << (steamAttached_ ? "true" : "false")
            << ",\"overlayEnabled\":" << (overlayEnabled_ ? "true" : "false")
            << ",\"appId\":" << appId_
            << ",\"localSteamId\":\"" << localSteamId_ << "\""
            << ",\"localName\":\"" << JsonEscape(localName_) << "\""
            << ",\"lobbyId\":\"" << currentLobbyId_ << "\""
            << ",\"isHost\":" << (isHost_ ? "true" : "false")
            << ",\"peerSteamId\":\"" << peerSteamId_ << "\""
            << ",\"peerName\":\"" << JsonEscape(peerName_) << "\""
            << ",\"peerConnected\":" << (peerSteamId_ != 0 ? "true" : "false")
            << "}";
        return oss.str();
    }

    std::string BuildLobbyCreatedJson(uint64_t lobbyId, bool overlayOpened) const {
        std::ostringstream oss;
        oss << "{\"v\":0,\"type\":\"SteamLobbyCreated\""
            << ",\"lobbyId\":\"" << lobbyId << "\""
            << ",\"overlayOpened\":" << (overlayOpened ? "true" : "false")
            << "}";
        return oss.str();
    }

    std::string BuildLobbyJoinedJson(uint64_t lobbyId, uint64_t hostSteamId, const std::string& hostName) const {
        std::ostringstream oss;
        oss << "{\"v\":0,\"type\":\"SteamLobbyJoined\""
            << ",\"lobbyId\":\"" << lobbyId << "\""
            << ",\"hostSteamId\":\"" << hostSteamId << "\""
            << ",\"hostName\":\"" << JsonEscape(hostName) << "\""
            << "}";
        return oss.str();
    }

    std::string BuildPeerJoinedJson(uint64_t lobbyId, uint64_t peerId, const std::string& peerName, bool isHost) const {
        std::ostringstream oss;
        oss << "{\"v\":0,\"type\":\"SteamPeerJoined\""
            << ",\"lobbyId\":\"" << lobbyId << "\""
            << ",\"peerSteamId\":\"" << peerId << "\""
            << ",\"peerName\":\"" << JsonEscape(peerName) << "\""
            << ",\"isHost\":" << (isHost ? "true" : "false")
            << "}";
        return oss.str();
    }

    std::string BuildPeerLeftJson(uint64_t lobbyId, uint64_t peerId, const std::string& reason) const {
        std::ostringstream oss;
        oss << "{\"v\":0,\"type\":\"SteamPeerLeft\""
            << ",\"lobbyId\":\"" << lobbyId << "\""
            << ",\"peerSteamId\":\"" << peerId << "\""
            << ",\"reason\":\"" << JsonEscape(reason) << "\""
            << "}";
        return oss.str();
    }

    std::string BuildErrorJson(const std::string& code, const std::string& message) const {
        std::ostringstream oss;
        oss << "{\"v\":0,\"type\":\"SteamError\""
            << ",\"code\":\"" << JsonEscape(code) << "\""
            << ",\"message\":\"" << JsonEscape(message) << "\""
            << "}";
        return oss.str();
    }

    // -------------------------------------------------------------------------
    // Local Loopback TCP Gateway (127.0.0.1:7779)
    // -------------------------------------------------------------------------
    void EnqueueToSidecar(std::string line) {
        std::lock_guard<std::mutex> lock(outMu_);
        if (toSidecarQueue_.size() < 2048) {
            toSidecarQueue_.push_back(std::move(line));
        }
    }

    void HandleSidecarLine(const std::string& line) {
        std::string type = PeekJsonStringField(line, "type");
        if (type == "SteamCreateAndInvite") {
            QueueCreateAndInvite();
            return;
        }
        if (type == "SteamInviteAgain") {
            QueueInviteAgain();
            return;
        }
        if (type == "SteamLeaveLobby") {
            QueueLeaveLobby();
            return;
        }
        if (type == "SteamStatus") {
            QueueStatus();
            return;
        }

        // All other JSONL v0 messages are game/room lines -> transparently relay over Valve SDR.
        QueueSendGameLine(line);
    }

    void TcpServerLoop() {
        WSADATA wsa{};
        if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) {
            logger_.Log("WSAStartup failed");
            return;
        }

        SOCKET listenSock = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
        if (listenSock == INVALID_SOCKET) {
            logger_.Log("socket() failed");
            WSACleanup();
            return;
        }

        int reuse = 1;
        setsockopt(listenSock, SOL_SOCKET, SO_REUSEADDR, reinterpret_cast<const char*>(&reuse), sizeof(reuse));

        sockaddr_in addr{};
        addr.sin_family = AF_INET;
        addr.sin_port = htons(port_);
        inet_pton(AF_INET, "127.0.0.1", &addr.sin_addr);

        if (bind(listenSock, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) == SOCKET_ERROR) {
            logger_.Log("bind(127.0.0.1:" + std::to_string(port_) + ") failed: err=" + std::to_string(WSAGetLastError()));
            closesocket(listenSock);
            WSACleanup();
            return;
        }

        if (listen(listenSock, 2) == SOCKET_ERROR) {
            logger_.Log("listen() failed: err=" + std::to_string(WSAGetLastError()));
            closesocket(listenSock);
            WSACleanup();
            return;
        }

        u_long nonBlocking = 1;
        ioctlsocket(listenSock, FIONBIO, &nonBlocking);
        logger_.Log("Local loopback gateway listening on 127.0.0.1:" + std::to_string(port_));

        SOCKET clientSock = INVALID_SOCKET;
        std::string recvBuf;
        std::vector<char> chunk(8192);

        while (!stopRequested_.load()) {
            fd_set readSet;
            FD_ZERO(&readSet);
            FD_SET(listenSock, &readSet);
            if (clientSock != INVALID_SOCKET) {
                FD_SET(clientSock, &readSet);
            }

            timeval tv{};
            tv.tv_sec = 0;
            tv.tv_usec = 15000; // 15 ms

            int ready = select(0, &readSet, nullptr, nullptr, &tv);
            if (ready > 0) {
                if (FD_ISSET(listenSock, &readSet)) {
                    SOCKET accepted = accept(listenSock, nullptr, nullptr);
                    if (accepted != INVALID_SOCKET) {
                        if (clientSock != INVALID_SOCKET) {
                            closesocket(clientSock);
                        }
                        clientSock = accepted;
                        int nodelay = 1;
                        setsockopt(clientSock, IPPROTO_TCP, TCP_NODELAY, reinterpret_cast<const char*>(&nodelay), sizeof(nodelay));
                        ioctlsocket(clientSock, FIONBIO, &nonBlocking);
                        recvBuf.clear();
                        logger_.Log("Local Sidecar connected to Steam gateway");
                        QueueStatus();
                    }
                }

                if (clientSock != INVALID_SOCKET && FD_ISSET(clientSock, &readSet)) {
                    int n = recv(clientSock, chunk.data(), static_cast<int>(chunk.size()), 0);
                    if (n > 0) {
                        recvBuf.append(chunk.data(), static_cast<size_t>(n));
                        if (recvBuf.size() > kMaxLineBytes * 2) {
                            recvBuf.clear();
                        }
                        size_t nl = 0;
                        while ((nl = recvBuf.find('\n')) != std::string::npos) {
                            std::string line = recvBuf.substr(0, nl);
                            recvBuf.erase(0, nl + 1);
                            while (!line.empty() && line.back() == '\r') line.pop_back();
                            if (!line.empty()) {
                                HandleSidecarLine(line);
                            }
                        }
                    } else if (n == 0 || (n == SOCKET_ERROR && WSAGetLastError() != WSAEWOULDBLOCK)) {
                        logger_.Log("Local Sidecar disconnected from Steam gateway");
                        closesocket(clientSock);
                        clientSock = INVALID_SOCKET;
                        recvBuf.clear();
                    }
                }
            }

            // Flush outbound lines to Sidecar
            if (clientSock != INVALID_SOCKET) {
                std::deque<std::string> pending;
                {
                    std::lock_guard<std::mutex> lock(outMu_);
                    pending.swap(toSidecarQueue_);
                }

                bool writeFailed = false;
                for (const auto& line : pending) {
                    std::string wire = line + "\n";
                    size_t sent = 0;
                    while (sent < wire.size()) {
                        int r = send(clientSock, wire.data() + sent, static_cast<int>(wire.size() - sent), 0);
                        if (r > 0) {
                            sent += static_cast<size_t>(r);
                        } else if (r == SOCKET_ERROR && WSAGetLastError() == WSAEWOULDBLOCK) {
                            Sleep(1);
                        } else {
                            writeFailed = true;
                            break;
                        }
                    }
                    if (writeFailed) break;
                }

                if (writeFailed) {
                    logger_.Log("Local Sidecar write failed; closing socket");
                    closesocket(clientSock);
                    clientSock = INVALID_SOCKET;
                    recvBuf.clear();
                }
            }
        }

        if (clientSock != INVALID_SOCKET) {
            closesocket(clientSock);
        }
        closesocket(listenSock);
        WSACleanup();
    }

    Logger logger_;
    std::mutex initMu_;
    bool started_ = false;
    uint16_t port_ = kDefaultGatewayPort;
    std::atomic<bool> stopRequested_{false};
    std::thread tcpThread_;

    std::mutex steamMu_;
    SteamFlatApi api_;
    bool steamAttached_ = false;
    bool callbacksRegistered_ = false;
    uint32_t appId_ = 0;
    bool overlayEnabled_ = false;
    uint64_t localSteamId_ = 0;
    std::string localName_;

    uint64_t currentLobbyId_ = 0;
    bool isHost_ = false;
    uint64_t peerSteamId_ = 0;
    bool peerSessionAccepted_ = false;
    std::string peerName_;
    uint64_t pendingCmdLineLobby_ = 0;
    SteamAPICall_t pendingCreateLobbyCall_ = k_uAPICallInvalid;
    SteamAPICall_t pendingJoinLobbyCall_ = k_uAPICallInvalid;

    CallbackAdapter<GameLobbyJoinRequested_t, k_iCallback_GameLobbyJoinRequested> cbJoinRequested_;
    CallbackAdapter<LobbyEnter_t, k_iCallback_LobbyEnter> cbLobbyEnter_;
    CallbackAdapter<LobbyChatUpdate_t, k_iCallback_LobbyChatUpdate> cbLobbyChatUpdate_;

    std::mutex cmdMu_;
    std::deque<QueuedCommand> cmdQueue_;

    std::mutex outMu_;
    std::deque<std::string> toSidecarQueue_;
};

} // namespace pukey_steam

// -----------------------------------------------------------------------------
// Exported C / Lua-callable entry points (int (*)(void* lua_State), return 0)
// Compatible with Lua package.loadlib without linking lua54.lib!
// -----------------------------------------------------------------------------
extern "C" {

__declspec(dllexport) int pukey_steam_init(void* /*lua_state*/) {
    pukey_steam::SteamGateway::Instance().Initialize();
    return 0;
}

__declspec(dllexport) int pukey_steam_tick(void* /*lua_state*/) {
    pukey_steam::SteamGateway::Instance().TickOnGameThread();
    return 0;
}

__declspec(dllexport) int pukey_steam_create_and_invite(void* /*lua_state*/) {
    pukey_steam::SteamGateway::Instance().QueueCreateAndInvite();
    return 0;
}

__declspec(dllexport) int pukey_steam_invite_again(void* /*lua_state*/) {
    pukey_steam::SteamGateway::Instance().QueueInviteAgain();
    return 0;
}

__declspec(dllexport) int pukey_steam_leave(void* /*lua_state*/) {
    pukey_steam::SteamGateway::Instance().QueueLeaveLobby();
    return 0;
}

__declspec(dllexport) int pukey_steam_shutdown(void* /*lua_state*/) {
    pukey_steam::SteamGateway::Instance().Shutdown();
    return 0;
}

} // extern "C"

BOOL WINAPI DllMain(HINSTANCE /*hinstDLL*/, DWORD fdwReason, LPVOID /*lpvReserved*/) {
    if (fdwReason == DLL_PROCESS_DETACH) {
        pukey_steam::SteamGateway::Instance().Shutdown();
    }
    return TRUE;
}
