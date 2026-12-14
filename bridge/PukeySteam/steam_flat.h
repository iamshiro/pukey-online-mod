#pragma once

#include <windows.h>
#include <cstdint>

namespace pukey_steam {

using SteamAPICall_t = uint64_t;
using HSteamNetConnection = uint32_t;
using SteamNetworkingMicroseconds = int64_t;

static constexpr SteamAPICall_t k_uAPICallInvalid = 0;

// ELobbyType
static constexpr int k_ELobbyTypePrivate = 0;
static constexpr int k_ELobbyTypeFriendsOnly = 1;
static constexpr int k_ELobbyTypePublic = 2;

// EResult
static constexpr int k_EResultOK = 1;

// EChatRoomEnterResponse
static constexpr uint32_t k_EChatRoomEnterResponseSuccess = 1;

// EChatMemberStateChange
static constexpr uint32_t k_EChatMemberStateChangeEntered = 0x0001;
static constexpr uint32_t k_EChatMemberStateChangeLeft = 0x0002;
static constexpr uint32_t k_EChatMemberStateChangeDisconnected = 0x0004;
static constexpr uint32_t k_EChatMemberStateChangeKicked = 0x0008;
static constexpr uint32_t k_EChatMemberStateChangeBanned = 0x0010;

// Send flags for ISteamNetworkingMessages::SendMessageToUser
static constexpr int k_nSteamNetworkingSend_Unreliable = 0;
static constexpr int k_nSteamNetworkingSend_NoNagle = 1;
static constexpr int k_nSteamNetworkingSend_Reliable = 8;
static constexpr int k_nSteamNetworkingSend_AutoRestartBrokenSession = 32;

// Callback IDs (Steamworks SDK v164)
static constexpr int k_iCallback_GameLobbyJoinRequested = 333; // k_iSteamFriendsCallbacks (300) + 33
static constexpr int k_iCallback_LobbyEnter = 504;             // k_iSteamMatchmakingCallbacks (500) + 4
static constexpr int k_iCallback_LobbyChatUpdate = 506;        // k_iSteamMatchmakingCallbacks (500) + 6
static constexpr int k_iCallback_LobbyCreated = 513;           // k_iSteamMatchmakingCallbacks (500) + 13

#pragma pack(push, 1)
struct SteamNetworkingIdentity {
    int32_t m_eType;
    int32_t m_cbSize;
    uint8_t m_reserved[128];
};
#pragma pack(pop)
static_assert(sizeof(SteamNetworkingIdentity) == 136, "SteamNetworkingIdentity must be 136 bytes");

#pragma pack(push, 8)
struct GameLobbyJoinRequested_t {
    uint64_t m_steamIDLobby;
    uint64_t m_steamIDFriend;
};

struct LobbyEnter_t {
    uint64_t m_ulSteamIDLobby;
    uint32_t m_rgfChatPermissions;
    bool m_bLocked;
    uint32_t m_EChatRoomEnterResponse;
};

struct LobbyChatUpdate_t {
    uint64_t m_ulSteamIDLobby;
    uint64_t m_ulSteamIDUserChanged;
    uint64_t m_ulSteamIDMakingChange;
    uint32_t m_rgfChatMemberStateChange;
};

struct LobbyCreated_t {
    int32_t m_eResult;
    uint64_t m_ulSteamIDLobby;
};

struct SteamNetworkingMessagesSessionRequest_t {
    SteamNetworkingIdentity m_identityRemote;
};

struct SteamNetworkingMessagesSessionFailed_t {
    uint8_t m_info[696]; // SteamNetConnectionInfo_t (opaque)
};
#pragma pack(pop)

// Layout of SteamNetworkingMessage_t in Steamworks SDK v164 (Win64).
struct SteamNetworkingMessage_t {
    void* m_pData;
    int32_t m_cbSize;
    HSteamNetConnection m_conn;
    SteamNetworkingIdentity m_identityPeer;
    int64_t m_nConnUserData;
    SteamNetworkingMicroseconds m_usecTimeReceived;
    int64_t m_nMessageNumber;
    void (*m_pfnFreeData)(SteamNetworkingMessage_t* pMsg);
    void (*m_pfnRelease)(SteamNetworkingMessage_t* pMsg);
    int32_t m_nChannel;
    int32_t m_nFlags;
    int64_t m_nUserData;
    uint16_t m_idxLane;
};
static_assert(offsetof(SteamNetworkingMessage_t, m_pData) == 0, "m_pData offset");
static_assert(offsetof(SteamNetworkingMessage_t, m_cbSize) == 8, "m_cbSize offset");
static_assert(offsetof(SteamNetworkingMessage_t, m_conn) == 12, "m_conn offset");
static_assert(offsetof(SteamNetworkingMessage_t, m_identityPeer) == 16, "m_identityPeer offset");

// Binary-compatible CCallbackBase for MSVC x64 (matches steam_api_common.h).
class CCallbackBase {
public:
    CCallbackBase() : m_nCallbackFlags(0), m_iCallback(0) {}
    virtual void Run(void* pvParam) = 0;
    virtual void Run(void* pvParam, bool bIOFailure, SteamAPICall_t hSteamAPICall) = 0;
    virtual int GetCallbackSizeBytes() = 0;

protected:
    uint8_t m_nCallbackFlags;
    int m_iCallback;
};

using FnSteamNetworkingMessagesSessionRequest = void (*)(SteamNetworkingMessagesSessionRequest_t*);
using FnSteamNetworkingMessagesSessionFailed = void (*)(SteamNetworkingMessagesSessionFailed_t*);

// Flat C API function pointers resolved from already-loaded steam_api64.dll (v164).
struct SteamFlatApi {
    HMODULE module = nullptr;

    // Interface accessors
    void* (*SteamMatchmaking)() = nullptr;
    void* (*SteamFriends)() = nullptr;
    void* (*SteamUser)() = nullptr;
    void* (*SteamUtils)() = nullptr;
    void* (*SteamNetworkingMessages)() = nullptr;
    void* (*SteamNetworkingUtils)() = nullptr;

    // Callbacks
    void (*RegisterCallback)(CCallbackBase* pCallback, int iCallback) = nullptr;
    void (*UnregisterCallback)(CCallbackBase* pCallback) = nullptr;
    void (*RunCallbacks)() = nullptr;

    // ISteamMatchmaking
    SteamAPICall_t (*CreateLobby)(void* self, int eLobbyType, int cMaxMembers) = nullptr;
    SteamAPICall_t (*JoinLobby)(void* self, uint64_t steamIDLobby) = nullptr;
    void (*LeaveLobby)(void* self, uint64_t steamIDLobby) = nullptr;
    uint64_t (*GetLobbyOwner)(void* self, uint64_t steamIDLobby) = nullptr;
    int (*GetNumLobbyMembers)(void* self, uint64_t steamIDLobby) = nullptr;
    uint64_t (*GetLobbyMemberByIndex)(void* self, uint64_t steamIDLobby, int iMember) = nullptr;

    // ISteamFriends
    void (*ActivateGameOverlayInviteDialog)(void* self, uint64_t steamIDLobby) = nullptr;
    const char* (*GetFriendPersonaName)(void* self, uint64_t steamIDFriend) = nullptr;
    const char* (*GetPersonaName)(void* self) = nullptr;

    // ISteamUser
    uint64_t (*GetSteamID)(void* self) = nullptr;

    // ISteamUtils
    uint32_t (*GetAppID)(void* self) = nullptr;
    bool (*IsOverlayEnabled)(void* self) = nullptr;
    bool (*IsAPICallCompleted)(void* self, SteamAPICall_t hSteamAPICall, bool* pbFailed) = nullptr;
    bool (*GetAPICallResult)(void* self, SteamAPICall_t hSteamAPICall, void* pCallback, int cubCallback, int iCallbackExpected, bool* pbFailed) = nullptr;

    // ISteamNetworkingMessages
    int (*SendMessageToUser)(void* self, const SteamNetworkingIdentity* identityRemote, const void* pubData, uint32_t cubData, int nSendFlags, int nRemoteChannel) = nullptr;
    int (*ReceiveMessagesOnChannel)(void* self, int nLocalChannel, SteamNetworkingMessage_t** ppOutMessages, int nMaxMessages) = nullptr;
    bool (*AcceptSessionWithUser)(void* self, const SteamNetworkingIdentity* identityRemote) = nullptr;
    bool (*CloseSessionWithUser)(void* self, const SteamNetworkingIdentity* identityRemote) = nullptr;

    // SteamNetworkingIdentity & Message helpers
    void (*IdentityClear)(SteamNetworkingIdentity* self) = nullptr;
    void (*IdentitySetSteamID64)(SteamNetworkingIdentity* self, uint64_t steamID) = nullptr;
    uint64_t (*IdentityGetSteamID64)(const SteamNetworkingIdentity* self) = nullptr;
    void (*MessageRelease)(SteamNetworkingMessage_t* self) = nullptr;

    // ISteamNetworkingUtils
    void (*InitRelayNetworkAccess)(void* self) = nullptr;
    bool (*SetGlobalCallback_MessagesSessionRequest)(void* self, FnSteamNetworkingMessagesSessionRequest fnCallback) = nullptr;
    bool (*SetGlobalCallback_MessagesSessionFailed)(void* self, FnSteamNetworkingMessagesSessionFailed fnCallback) = nullptr;

    template <typename Fn>
    static bool Resolve(HMODULE mod, const char* name, Fn& out) {
        out = reinterpret_cast<Fn>(GetProcAddress(mod, name));
        return out != nullptr;
    }

    bool LoadFromLoadedModule() {
        module = GetModuleHandleA("steam_api64.dll");
        if (!module) {
            return false;
        }

        bool ok = true;
        ok &= Resolve(module, "SteamAPI_SteamMatchmaking_v009", SteamMatchmaking);
        ok &= Resolve(module, "SteamAPI_SteamFriends_v018", SteamFriends);
        ok &= Resolve(module, "SteamAPI_SteamUser_v023", SteamUser);
        ok &= Resolve(module, "SteamAPI_SteamUtils_v010", SteamUtils);
        ok &= Resolve(module, "SteamAPI_SteamNetworkingMessages_SteamAPI_v002", SteamNetworkingMessages);
        ok &= Resolve(module, "SteamAPI_SteamNetworkingUtils_SteamAPI_v004", SteamNetworkingUtils);

        ok &= Resolve(module, "SteamAPI_RegisterCallback", RegisterCallback);
        ok &= Resolve(module, "SteamAPI_UnregisterCallback", UnregisterCallback);
        ok &= Resolve(module, "SteamAPI_RunCallbacks", RunCallbacks);

        ok &= Resolve(module, "SteamAPI_ISteamMatchmaking_CreateLobby", CreateLobby);
        ok &= Resolve(module, "SteamAPI_ISteamMatchmaking_JoinLobby", JoinLobby);
        ok &= Resolve(module, "SteamAPI_ISteamMatchmaking_LeaveLobby", LeaveLobby);
        ok &= Resolve(module, "SteamAPI_ISteamMatchmaking_GetLobbyOwner", GetLobbyOwner);
        ok &= Resolve(module, "SteamAPI_ISteamMatchmaking_GetNumLobbyMembers", GetNumLobbyMembers);
        ok &= Resolve(module, "SteamAPI_ISteamMatchmaking_GetLobbyMemberByIndex", GetLobbyMemberByIndex);

        ok &= Resolve(module, "SteamAPI_ISteamFriends_ActivateGameOverlayInviteDialog", ActivateGameOverlayInviteDialog);
        ok &= Resolve(module, "SteamAPI_ISteamFriends_GetFriendPersonaName", GetFriendPersonaName);
        ok &= Resolve(module, "SteamAPI_ISteamFriends_GetPersonaName", GetPersonaName);

        ok &= Resolve(module, "SteamAPI_ISteamUser_GetSteamID", GetSteamID);

        ok &= Resolve(module, "SteamAPI_ISteamUtils_GetAppID", GetAppID);
        ok &= Resolve(module, "SteamAPI_ISteamUtils_IsOverlayEnabled", IsOverlayEnabled);
        ok &= Resolve(module, "SteamAPI_ISteamUtils_IsAPICallCompleted", IsAPICallCompleted);
        ok &= Resolve(module, "SteamAPI_ISteamUtils_GetAPICallResult", GetAPICallResult);

        ok &= Resolve(module, "SteamAPI_ISteamNetworkingMessages_SendMessageToUser", SendMessageToUser);
        ok &= Resolve(module, "SteamAPI_ISteamNetworkingMessages_ReceiveMessagesOnChannel", ReceiveMessagesOnChannel);
        ok &= Resolve(module, "SteamAPI_ISteamNetworkingMessages_AcceptSessionWithUser", AcceptSessionWithUser);
        ok &= Resolve(module, "SteamAPI_ISteamNetworkingMessages_CloseSessionWithUser", CloseSessionWithUser);

        ok &= Resolve(module, "SteamAPI_SteamNetworkingIdentity_Clear", IdentityClear);
        ok &= Resolve(module, "SteamAPI_SteamNetworkingIdentity_SetSteamID64", IdentitySetSteamID64);
        ok &= Resolve(module, "SteamAPI_SteamNetworkingIdentity_GetSteamID64", IdentityGetSteamID64);
        ok &= Resolve(module, "SteamAPI_SteamNetworkingMessage_t_Release", MessageRelease);

        ok &= Resolve(module, "SteamAPI_ISteamNetworkingUtils_InitRelayNetworkAccess", InitRelayNetworkAccess);
        ok &= Resolve(module, "SteamAPI_ISteamNetworkingUtils_SetGlobalCallback_MessagesSessionRequest", SetGlobalCallback_MessagesSessionRequest);
        ok &= Resolve(module, "SteamAPI_ISteamNetworkingUtils_SetGlobalCallback_MessagesSessionFailed", SetGlobalCallback_MessagesSessionFailed);

        return ok;
    }
};

} // namespace pukey_steam
