using Steamworks;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace EscapeFromDuckovCoopMod
{
    internal enum SteamLobbyFilter { All, FriendsPlaying, FriendsOnly, Public }

    public class SteamLobbyManager : MonoBehaviour
    {
        public readonly struct LobbyInfo
        {
            public LobbyInfo(CSteamID lobbyId, string lobbyName, string hostName, int memberCount, int maxMembers, bool requiresPassword)
                : this(lobbyId, lobbyName, hostName, memberCount, maxMembers, requiresPassword, null) { }

            public LobbyInfo(CSteamID lobbyId, string lobbyName, string hostName, int memberCount, int maxMembers, bool requiresPassword, bool? sharedMode)
                : this(lobbyId, lobbyName, hostName, memberCount, maxMembers, requiresPassword, sharedMode, null, null) { }

            internal LobbyInfo(CSteamID lobbyId, string lobbyName, string hostName, int memberCount, int maxMembers,
                bool requiresPassword, bool? sharedMode, SteamLobbyVisibility? visibility, string friendNames, string modVersion = null)
            {
                LobbyId = lobbyId;
                LobbyName = lobbyName;
                HostName = hostName;
                MemberCount = memberCount;
                MaxMembers = maxMembers;
                RequiresPassword = requiresPassword;
                SharedMode = sharedMode;
                Visibility = visibility;
                FriendNames = friendNames;
                ModVersion = modVersion;
            }

            public CSteamID LobbyId { get; }
            public string LobbyName { get; }
            public string HostName { get; }
            public int MemberCount { get; }
            public int MaxMembers { get; }
            public bool RequiresPassword { get; }
            public bool? SharedMode { get; }
            public SteamLobbyVisibility? Visibility { get; }
            public string ModVersion { get; }
            // Local Steam presence only. Never publish or log the user's friend list.
            internal string FriendNames { get; }
            internal bool HasFriend => FriendNames != null;

            internal bool Matches(SteamLobbyFilter filter, string term)
            {
                if (filter == SteamLobbyFilter.FriendsPlaying && !HasFriend ||
                    filter == SteamLobbyFilter.FriendsOnly && Visibility != SteamLobbyVisibility.FriendsOnly ||
                    filter == SteamLobbyFilter.Public && Visibility != SteamLobbyVisibility.Public) return false;
                return string.IsNullOrEmpty(term) ||
                    LobbyName?.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    HostName?.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    FriendNames?.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }

        public enum LobbyJoinError
        {
            None,
            SteamNotInitialized,
            LobbyMetadataUnavailable,
            IncorrectPassword,
            VersionMismatch
        }

        private sealed class LobbyMetadata
        {
            public LobbyInfo Info;
            public string PasswordHash = string.Empty;
        }

        public static SteamLobbyManager Instance { get; private set; }

        private const string LobbyModIdKey = "mod_id";
        private const string LobbyPasswordKey = "password";
        private const string LobbyPasswordProtectedKey = "password_protected";
        private const string LobbyNameKey = "name";
        private const string LobbyHostKey = "host";
        private const string LobbyVersionKey = "version";
        private const string LobbyProtocolKey = "transport_protocol";
        private const string LobbyCoopModeKey = "coop_mode";
        private const string LobbyVisibilityKey = "coop_visibility";
        private const string LobbyModIdentifier = "EscapeFromDuckovCoopMod_v1.0";

        private CSteamID _currentLobbyId = CSteamID.Nil;
        private bool _isHost;
        private SteamLobbyOptions _pendingLobbyOptions = SteamLobbyOptions.CreateDefault();

        private readonly Dictionary<CSteamID, LobbyMetadata> _lobbyMetadata = new();
        private readonly HashSet<CSteamID> _publicLobbies = new();
        private readonly HashSet<CSteamID> _requestedLobbyData = new();
        private readonly Dictionary<CSteamID, string> _friendsInLobbies = new();
        private int _searchGeneration;
        private readonly List<LobbyInfo> _availableLobbies = new();
        private readonly Dictionary<CSteamID, string> _lobbyMembersCache = new();  // SteamID -> 用户名缓存

        public IReadOnlyList<LobbyInfo> AvailableLobbies => _availableLobbies;

        public event Action<IReadOnlyList<LobbyInfo>>? LobbyListUpdated;
        public event Action? LobbyJoined;  // 新增：Lobby 加入成功事件

        public bool IsInLobby => _currentLobbyId != CSteamID.Nil;
        public bool IsLobbyRequestPending { get; private set; }
        private CSteamID _pendingJoinId = CSteamID.Nil;
        private readonly HashSet<CSteamID> _cancelledJoins = new();
        private bool _creationPending;
        private bool _awaitingCreatedLobbyEntry;
        private bool _released;
        public bool IsHost => _isHost;
        public CSteamID CurrentLobbyId => _currentLobbyId;

        private CallResult<LobbyCreated_t> _lobbyCreatedCallback = null!;
        private CallResult<LobbyEnter_t> _lobbyJoinResult = null!;
        private Callback<LobbyEnter_t> _lobbyEnterCallback = null!;
        private Callback<LobbyChatUpdate_t> _lobbyChatUpdateCallback = null!;
        private CallResult<LobbyMatchList_t> _lobbyMatchListCallback = null!;
        private Callback<GameLobbyJoinRequested_t> _gameLobbyJoinRequestedCallback = null!;
        private Callback<LobbyDataUpdate_t> _lobbyDataUpdateCallback = null!;

        private void Awake()
        {
            if (Instance != null)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            DontDestroyOnLoad(gameObject);
            InitializeCallbacks();
        }

        private void InitializeCallbacks()
        {
            if (!SteamManager.Initialized)
            {
                Debug.LogError("[SteamLobby] Steam未初始化");
                return;
            }

            _lobbyCreatedCallback = CallResult<LobbyCreated_t>.Create(OnLobbyCreated);
            _lobbyJoinResult = CallResult<LobbyEnter_t>.Create();
            // Explicit joins use their own call result. Only the host's automatic
            // entry after CreateLobby needs the global notification.
            _lobbyEnterCallback = Callback<LobbyEnter_t>.Create(callback =>
            {
                var id = new CSteamID(callback.m_ulSteamIDLobby);
                var success = callback.m_EChatRoomEnterResponse == (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess;
                // Cancel stops our call result, but Steam can still complete the join.
                if (_cancelledJoins.Remove(id))
                {
                    if (success && id != _currentLobbyId && id != _pendingJoinId)
                        SteamMatchmaking.LeaveLobby(id);
                    return;
                }
                if (!success || !_awaitingCreatedLobbyEntry || SteamMatchmaking.GetLobbyOwner(id) != SteamUser.GetSteamID()) return;
                _awaitingCreatedLobbyEntry = false;
                OnLobbyEnter(callback);
            });
            _lobbyChatUpdateCallback = Callback<LobbyChatUpdate_t>.Create(OnLobbyChatUpdate);
            _lobbyMatchListCallback = CallResult<LobbyMatchList_t>.Create(OnLobbyMatchList);
            _gameLobbyJoinRequestedCallback = Callback<GameLobbyJoinRequested_t>.Create(OnGameLobbyJoinRequested);
            _lobbyDataUpdateCallback = Callback<LobbyDataUpdate_t>.Create(OnLobbyDataUpdate);

            Debug.Log("[SteamLobby] 回调已设置（包括邀请监听和数据更新）");
        }

        public void CreateLobby(SteamLobbyOptions? options = null)
        {
            if (!IndependentSessionEntry.Check(CoopAISettings.ActiveGeneral.PrivateSharedHome)) return;
            if (!SteamManager.Initialized)
            {
                Debug.LogError("[SteamLobby] Steam未初始化");
                return;
            }

            _pendingLobbyOptions = options ?? SteamLobbyOptions.CreateDefault();
            _pendingLobbyOptions.MaxPlayers = Mathf.Clamp(_pendingLobbyOptions.MaxPlayers, 2, 16);

            var lobbyType = _pendingLobbyOptions.Visibility == SteamLobbyVisibility.Public
                ? ELobbyType.k_ELobbyTypePublic
                : ELobbyType.k_ELobbyTypeFriendsOnly;

            Debug.Log($"[SteamLobby] 创建Lobby，最大玩家数: {_pendingLobbyOptions.MaxPlayers}，可见性: {_pendingLobbyOptions.Visibility}");

            CancelPendingJoin();
            if (ConnectionRecovery.Pending) ConnectionRecovery.Cancel();
            _awaitingCreatedLobbyEntry = true;
            _creationPending = true;
            IsLobbyRequestPending = true;
            SteamAPICall_t apiCall = SteamMatchmaking.CreateLobby(
                lobbyType,
                _pendingLobbyOptions.MaxPlayers
            );
            _lobbyCreatedCallback.Set(apiCall);
        }

        public void RequestLobbyList()
        {
            if (IsInLobby || IsLobbyRequestPending)
            {
                CoopSessionLog.Write("SteamLobby", $"Search skipped inLobby={IsInLobby} pending={IsLobbyRequestPending}");
                return;
            }
            if (!SteamManager.Initialized)
            {
                Debug.LogWarning("[SteamLobby] 无法请求Lobby列表：Steam未初始化");
                return;
            }

            CoopSessionLog.Write("SteamLobby", $"Search start version={BuildInfo.ModVersion} protocol={SteamPacketCodec.LobbyProtocol}");
            _publicLobbies.Clear();
            _requestedLobbyData.Clear();
            _friendsInLobbies.Clear();
            _lobbyMetadata.Clear();
            _availableLobbies.Clear();
            LobbyListUpdated?.Invoke(_availableLobbies);

            SteamMatchmaking.AddRequestLobbyListDistanceFilter(ELobbyDistanceFilter.k_ELobbyDistanceFilterWorldwide);
            SteamMatchmaking.AddRequestLobbyListResultCountFilter(50);
            SteamMatchmaking.AddRequestLobbyListStringFilter(LobbyModIdKey, LobbyModIdentifier, ELobbyComparison.k_ELobbyComparisonEqual);
            SteamMatchmaking.AddRequestLobbyListStringFilter(LobbyProtocolKey, SteamPacketCodec.LobbyProtocol, ELobbyComparison.k_ELobbyComparisonEqual);
            SteamAPICall_t apiCall = SteamMatchmaking.RequestLobbyList();
            _lobbyMatchListCallback.Set(apiCall);
            StartCoroutine(FindFriendLobbies(++_searchGeneration));
        }

        private IEnumerator FindFriendLobbies(int generation)
        {
            // RequestLobbyList excludes friends-only lobbies. Steam exposes a
            // visible friend's lobby through their current game instead.
            const EFriendFlags flags = EFriendFlags.k_EFriendFlagImmediate;
            var app = SteamUtils.GetAppID();
            var count = SteamFriends.GetFriendCount(flags);
            for (var i = 0; i < count; i++)
            {
                if (i > 0 && i % 64 == 0)
                {
                    yield return null;
                    if (generation != _searchGeneration || !SteamManager.Initialized || IsInLobby || IsLobbyRequestPending) yield break;
                }
                var friend = SteamFriends.GetFriendByIndex(i, flags);
                if (!SteamFriends.GetFriendGamePlayed(friend, out var game) || game.m_gameID.AppID() != app) continue;
                var id = game.m_steamIDLobby;
                if (!id.IsValid() || !id.IsLobby()) continue;
                var name = SteamFriends.GetFriendPersonaName(friend) ?? string.Empty;
                _friendsInLobbies[id] = _friendsInLobbies.TryGetValue(id, out var names) ? names + "\n" + name : name;
            }

            foreach (var id in _friendsInLobbies.Keys)
            {
                if (_publicLobbies.Contains(id)) CacheLobbySnapshot(id, false);
                else RequestSearchData(id);
            }
            if (_friendsInLobbies.Count > 0) RefreshLobbyListCache();
        }

        private void RequestSearchData(CSteamID id)
        {
            // Friend presence and public search can return the same lobby in either order.
            if (_requestedLobbyData.Add(id) && !SteamMatchmaking.RequestLobbyData(id))
            {
                _requestedLobbyData.Remove(id);
                CoopSessionLog.Write("SteamLobby", "Metadata request failed");
            }
        }

        public bool TryGetLobbyInfo(CSteamID lobbyId, out LobbyInfo info)
        {
            if (_lobbyMetadata.TryGetValue(lobbyId, out var meta))
            {
                info = meta.Info;
                return true;
            }

            info = default;
            return false;
        }

        public bool TryJoinLobbyWithPassword(CSteamID lobbyId, string password, out LobbyJoinError error)
        {
            if (!ValidateLobbyJoin(lobbyId, password, out error)) return false;
            JoinLobby(lobbyId);
            return true;
        }

        internal bool ValidateLobbyJoin(CSteamID lobbyId, string password, out LobbyJoinError error)
        {
            error = LobbyJoinError.None;

            if (!SteamManager.Initialized)
            {
                error = LobbyJoinError.SteamNotInitialized;
                return false;
            }

            if (!_lobbyMetadata.TryGetValue(lobbyId, out var meta) || string.IsNullOrWhiteSpace(meta.Info.ModVersion) ||
                (meta.Info.RequiresPassword && string.IsNullOrEmpty(meta.PasswordHash)))
            {
                error = LobbyJoinError.LobbyMetadataUnavailable;
                SteamMatchmaking.RequestLobbyData(lobbyId);
                return false;
            }

            if (meta.Info.ModVersion != BuildInfo.ModVersion)
            {
                error = LobbyJoinError.VersionMismatch;
                return false;
            }

            if (!string.IsNullOrEmpty(meta.PasswordHash))
            {
                var providedHash = HashPassword(password);
                if (!string.Equals(providedHash, meta.PasswordHash, StringComparison.Ordinal))
                {
                    error = LobbyJoinError.IncorrectPassword;
                    return false;
                }
            }

            return true;
        }

        public void JoinLobby(CSteamID lobbyId) => JoinLobby(lobbyId, null);

        internal void JoinLobby(CSteamID lobbyId, Action onMissing)
        {
            if (!SharedHomeConnectionEntry.Check()) return;
            if (!IndependentSessionEntry.Check(CoopAISettings.ActiveGeneral.PrivateSharedHome)) return;
            if (!SteamManager.Initialized)
            {
                Debug.LogError("[SteamLobby] Steam未初始化");
                return;
            }

            Debug.Log($"[SteamLobby] 加入Lobby: {lobbyId}");
            if (onMissing == null && ConnectionRecovery.Pending) ConnectionRecovery.Cancel();
            CancelPendingJoin();
            _cancelledJoins.Remove(lobbyId);
            _pendingJoinId = lobbyId;
            _awaitingCreatedLobbyEntry = false;
            _creationPending = false;
            IsLobbyRequestPending = true;
            // Set replaces the previous handle, even when retrying the same lobby.
            _lobbyJoinResult.Set(SteamMatchmaking.JoinLobby(lobbyId), (result, ioFailure) =>
            {
                if (!IsLobbyRequestPending || _pendingJoinId != lobbyId) return;
                if (!ioFailure && result.m_ulSteamIDLobby != 0 && result.m_ulSteamIDLobby != lobbyId.m_SteamID) return;
                _pendingJoinId = CSteamID.Nil;
                if (ioFailure)
                {
                    IsLobbyRequestPending = false;
                    Debug.LogError("[SteamLobby] 加入Lobby失败: I/O");
                    return;
                }
                var response = (EChatRoomEnterResponse)result.m_EChatRoomEnterResponse;
                if (onMissing != null && response == EChatRoomEnterResponse.k_EChatRoomEnterResponseDoesntExist)
                {
                    IsLobbyRequestPending = false;
                    onMissing();
                    return;
                }
                OnLobbyEnter(result);
            });
        }

        public void UpdateLobbySettings(SteamLobbyOptions options)
        {
            if (!IsHost || _currentLobbyId == CSteamID.Nil)
            {
                return;
            }

            if (_pendingLobbyOptions.Visibility != options.Visibility &&
                !SteamMatchmaking.SetLobbyType(_currentLobbyId, options.Visibility == SteamLobbyVisibility.Public
                    ? ELobbyType.k_ELobbyTypePublic : ELobbyType.k_ELobbyTypeFriendsOnly)) return;
            ApplyLobbyMetadata(options);
        }

        private void CancelPendingJoin()
        {
            _lobbyJoinResult?.Cancel();
            if (_pendingJoinId == CSteamID.Nil) return;
            _cancelledJoins.Add(_pendingJoinId);
            _pendingJoinId = CSteamID.Nil;
        }

        public void LeaveLobby()
        {
            if (_released) return;
            CancelPendingJoin();
            _awaitingCreatedLobbyEntry = false;
            _creationPending = false;
            IsLobbyRequestPending = false;
            if (_currentLobbyId != CSteamID.Nil)
            {
                Debug.Log($"[SteamLobby] 离开Lobby: {_currentLobbyId}");
                SteamMatchmaking.LeaveLobby(_currentLobbyId);
                if (_isHost && _lobbyMetadata.Remove(_currentLobbyId)) RefreshLobbyListCache();
                _currentLobbyId = CSteamID.Nil;
                _isHost = false;
                _lobbyMembersCache.Clear();  // 清空成员缓存
            }
        }

        public void InviteFriend()
        {
            if (_currentLobbyId == CSteamID.Nil)
            {
                Debug.LogWarning("[SteamLobby] 当前不在Lobby中");
                return;
            }

            SteamFriends.ActivateGameOverlayInviteDialog(_currentLobbyId);
            Debug.Log("[SteamLobby] 打开Steam邀请对话框");
        }

        public CSteamID GetLobbyOwner()
        {
            if (_currentLobbyId == CSteamID.Nil)
            {
                return CSteamID.Nil;
            }

            return SteamMatchmaking.GetLobbyOwner(_currentLobbyId);
        }

        /// <summary>
        /// 从缓存中获取 Lobby 成员的用户名
        /// </summary>
        public string GetCachedMemberName(CSteamID steamId)
        {
            if (_lobbyMembersCache.TryGetValue(steamId, out string name))
            {
                return name;
            }
            return null;
        }

        /// <summary>
        /// 检查 SteamID 是否在当前 Lobby 的成员缓存中
        /// </summary>
        public bool IsCachedMember(CSteamID steamId)
        {
            return _lobbyMembersCache.ContainsKey(steamId);
        }

        /// <summary>
        /// 获取所有已缓存的 Lobby 成员（SteamID 和用户名）
        /// </summary>
        public IReadOnlyDictionary<CSteamID, string> GetAllCachedMembers()
        {
            return _lobbyMembersCache;
        }

        private void OnGameLobbyJoinRequested(GameLobbyJoinRequested_t callback)
        {
            Debug.Log("╔════════════════════════════════════════════╗");
            Debug.Log("║   Steam邀请：玩家点击了加入游戏！          ║");
            Debug.Log("╚════════════════════════════════════════════╝");
            CSteamID lobbyId = callback.m_steamIDLobby;
            CSteamID friendId = callback.m_steamIDFriend;
            Debug.Log("[SteamLobby] 收到加入Lobby邀请");
            Debug.Log($"[SteamLobby] Lobby ID: {lobbyId}");
            Debug.Log($"[SteamLobby] 来自好友: {friendId} ({SteamFriends.GetFriendPersonaName(friendId)})");
            JoinLobby(lobbyId);
        }

        private void OnLobbyCreated(LobbyCreated_t callback, bool bIOFailure)
        {
            // Accepting an invitation can supersede creation. A late create
            // result must not clear the pending join or replace the new lobby.
            if (!_creationPending)
            {
                var id = new CSteamID(callback.m_ulSteamIDLobby);
                if (!bIOFailure && callback.m_eResult == EResult.k_EResultOK &&
                    id != _currentLobbyId && id != _pendingJoinId)
                    SteamMatchmaking.LeaveLobby(id);
                return;
            }
            _creationPending = false;
            IsLobbyRequestPending = false;
            if (bIOFailure || callback.m_eResult != EResult.k_EResultOK)
            {
                _awaitingCreatedLobbyEntry = false;
                Debug.LogError($"[SteamLobby] 创建Lobby失败: {callback.m_eResult}");
                var service = NetService.Instance;
                if (!IsInLobby && service && service.IsServer && service.TransportMode == NetworkTransportMode.SteamP2P)
                {
                    service.StopNetwork();
                    service.status = CoopLocalization.Get("net.startFailed");
                }
                return;
            }

            _currentLobbyId = new CSteamID(callback.m_ulSteamIDLobby);
            _isHost = true;

            Debug.Log($"[SteamLobby] Lobby创建成功: {_currentLobbyId}");
            Debug.Log("[SteamLobby] ✓ 设置为主机模式");

            ApplyLobbyMetadata(_pendingLobbyOptions);
        }

        private void ApplyLobbyMetadata(SteamLobbyOptions options)
        {
            if (_currentLobbyId == CSteamID.Nil)
            {
                return;
            }

            _pendingLobbyOptions = options;
            var lobbyName = string.IsNullOrWhiteSpace(options.LobbyName)
                ? "Duckov Lobby"
                : options.LobbyName.Trim();

            var maxPlayers = Mathf.Clamp(options.MaxPlayers, 2, 16);
            SteamMatchmaking.SetLobbyMemberLimit(_currentLobbyId, maxPlayers);
            SteamMatchmaking.SetLobbyData(_currentLobbyId, LobbyModIdKey, LobbyModIdentifier);
            SteamMatchmaking.SetLobbyData(_currentLobbyId, LobbyVersionKey, BuildInfo.ModVersion);
            SteamMatchmaking.SetLobbyData(_currentLobbyId, LobbyProtocolKey, SteamPacketCodec.LobbyProtocol);
            SteamMatchmaking.SetLobbyData(_currentLobbyId, LobbyNameKey, lobbyName);
            SteamMatchmaking.SetLobbyData(_currentLobbyId, LobbyVisibilityKey,
                options.Visibility == SteamLobbyVisibility.FriendsOnly ? "friends" : "public");
            var sharedMode = SharedHome.Enabled;
            SteamMatchmaking.SetLobbyData(_currentLobbyId, LobbyCoopModeKey, sharedMode ? "shared" : "independent");

            var hostName = SteamFriends.GetPersonaName();
            if (string.IsNullOrWhiteSpace(hostName))
            {
                hostName = "Host";
            }
            SteamMatchmaking.SetLobbyData(_currentLobbyId, LobbyHostKey, hostName);

            var passwordHash = HashPassword(options.Password);
            SteamMatchmaking.SetLobbyData(_currentLobbyId, LobbyPasswordKey, passwordHash);
            SteamMatchmaking.SetLobbyData(_currentLobbyId, LobbyPasswordProtectedKey, string.IsNullOrEmpty(passwordHash) ? "0" : "1");
            SteamMatchmaking.SetLobbyJoinable(_currentLobbyId, true);

            var metadata = new LobbyMetadata
            {
                Info = new LobbyInfo(
                    _currentLobbyId,
                    lobbyName,
                    hostName,
                    SteamMatchmaking.GetNumLobbyMembers(_currentLobbyId),
                    maxPlayers,
                    !string.IsNullOrEmpty(passwordHash),
                    sharedMode,
                    options.Visibility,
                    null,
                    BuildInfo.ModVersion
                ),
                PasswordHash = passwordHash
            };

            _lobbyMetadata[_currentLobbyId] = metadata;
            RefreshLobbyListCache();
        }

        private void OnLobbyEnter(LobbyEnter_t callback)
        {
            IsLobbyRequestPending = false;
            _currentLobbyId = new CSteamID(callback.m_ulSteamIDLobby);

            if (callback.m_EChatRoomEnterResponse == (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                Debug.Log($"[SteamLobby] 成功加入Lobby: {_currentLobbyId}");
                CSteamID hostId = SteamMatchmaking.GetLobbyOwner(_currentLobbyId);
                CSteamID myId = SteamUser.GetSteamID();
                Debug.Log($"[SteamLobby] Lobby主机: {hostId}");
                Debug.Log($"[SteamLobby] 我的Steam ID: {myId}");

                // 初始化缓存：加载所有已存在的成员
                _lobbyMembersCache.Clear();
                int memberCount = SteamMatchmaking.GetNumLobbyMembers(_currentLobbyId);
                for (int i = 0; i < memberCount; i++)
                {
                    CSteamID memberId = SteamMatchmaking.GetLobbyMemberByIndex(_currentLobbyId, i);
                    string memberName = SteamFriends.GetFriendPersonaName(memberId);
                    _lobbyMembersCache[memberId] = memberName;
                    Debug.Log($"[SteamLobby] 缓存成员: {memberName} (SteamID: {memberId.m_SteamID})");
                }

                if (hostId == myId)
                {
                    Debug.Log("[SteamLobby] ✓ 我是主机，启动联机服务器");
                    _isHost = true;
                    SteamLobbyHelper.TriggerMultiplayerHost();
                }
                else
                {
                    Debug.Log("[SteamLobby] ✓ 我是客户端，准备连接到主机");
                    _isHost = false;

                    if (SteamMatchmaking.GetLobbyData(_currentLobbyId, LobbyProtocolKey) != SteamPacketCodec.LobbyProtocol ||
                        SteamMatchmaking.GetLobbyData(_currentLobbyId, LobbyVersionKey) != BuildInfo.ModVersion)
                    {
                        Debug.LogError("[SteamLobby] 房主的联机版本或 Steam 网络协议不兼容");
                        MModUI.ShowTip(CoopLocalization.Get("ui.steam.protocolMismatch"));
                        LeaveLobby();
                        return;
                    }

                    if (!_lobbyMetadata.ContainsKey(_currentLobbyId)) CacheLobbySnapshot(_currentLobbyId);
                    Debug.Log("[SteamLobby] Lobby加入成功，自动连接到主机");
                    SteamLobbyHelper.TriggerMultiplayerConnect(hostId);
                }

                // 触发 Lobby 加入成功事件
                LobbyJoined?.Invoke();
            }
            else
            {
                Debug.LogError($"[SteamLobby] 加入Lobby失败: {callback.m_EChatRoomEnterResponse}");
                _currentLobbyId = CSteamID.Nil;
            }
        }

        private void OnLobbyChatUpdate(LobbyChatUpdate_t callback)
        {
            CSteamID lobbyId = new CSteamID(callback.m_ulSteamIDLobby);
            if (lobbyId != _currentLobbyId) return;
            CSteamID userId = new CSteamID(callback.m_ulSteamIDUserChanged);
            EChatMemberStateChange stateChange = (EChatMemberStateChange)callback.m_rgfChatMemberStateChange;
            string userName = SteamFriends.GetFriendPersonaName(userId);

            if ((stateChange & (EChatMemberStateChange.k_EChatMemberStateChangeLeft |
                EChatMemberStateChange.k_EChatMemberStateChangeDisconnected |
                EChatMemberStateChange.k_EChatMemberStateChangeKicked |
                EChatMemberStateChange.k_EChatMemberStateChangeBanned)) != 0)
            {
                var network = NetService.Instance?.netManager;
                if (network != null)
                    foreach (var peer in network.ConnectedPeerList)
                    {
                        if (peer.SteamId != userId.m_SteamID) continue;
                        // The lobby event may arrive before the socket close notification.
                        if (!_isHost && stateChange == EChatMemberStateChange.k_EChatMemberStateChangeLeft)
                            network.RoomClosedBy = peer;
                        peer.Disconnect();
                    }
            }

            switch (stateChange)
            {
                case EChatMemberStateChange.k_EChatMemberStateChangeEntered:
                    Debug.Log($"[SteamLobby] {userName} (SteamID: {userId.m_SteamID}) 加入了Lobby");
                    // 缓存成员信息
                    _lobbyMembersCache[userId] = userName;
                    break;
                case EChatMemberStateChange.k_EChatMemberStateChangeLeft:
                    Debug.Log($"[SteamLobby] {userName} 离开了Lobby");
                    // 移除缓存
                    _lobbyMembersCache.Remove(userId);
                    break;
                case EChatMemberStateChange.k_EChatMemberStateChangeDisconnected:
                    Debug.Log($"[SteamLobby] {userName} 断开连接");
                    _lobbyMembersCache.Remove(userId);
                    break;
                case EChatMemberStateChange.k_EChatMemberStateChangeKicked:
                    Debug.Log($"[SteamLobby] {userName} 被踢出");
                    _lobbyMembersCache.Remove(userId);
                    break;
                case EChatMemberStateChange.k_EChatMemberStateChangeBanned:
                    Debug.Log($"[SteamLobby] {userName} 被封禁");
                    _lobbyMembersCache.Remove(userId);
                    break;
            }

            if (_lobbyMetadata.TryGetValue(lobbyId, out var meta))
            {
                meta.Info = new LobbyInfo(
                    meta.Info.LobbyId,
                    meta.Info.LobbyName,
                    meta.Info.HostName,
                    SteamMatchmaking.GetNumLobbyMembers(lobbyId),
                    SteamMatchmaking.GetLobbyMemberLimit(lobbyId),
                    meta.Info.RequiresPassword,
                    meta.Info.SharedMode,
                    meta.Info.Visibility,
                    meta.Info.FriendNames,
                    meta.Info.ModVersion
                );
                _lobbyMetadata[lobbyId] = meta;
                RefreshLobbyListCache();
            }
        }

        private void OnLobbyMatchList(LobbyMatchList_t callback, bool bIOFailure)
        {
            if (bIOFailure)
            {
                CoopSessionLog.Write("SteamLobby", "Public search failed (Steam I/O)");
                Debug.LogError("[SteamLobby] 获取Lobby列表失败");
                return;
            }

            Debug.Log($"[SteamLobby] 找到 {callback.m_nLobbiesMatching} 个Lobby");

            for (int i = 0; i < callback.m_nLobbiesMatching; i++)
            {
                var lobbyId = SteamMatchmaking.GetLobbyByIndex(i);

                if (!_publicLobbies.Add(lobbyId)) continue;
                CacheLobbySnapshot(lobbyId, publish: false, requestMissing: true);
            }
            RefreshLobbyListCache();
            var visible = _availableLobbies.Count(info => _publicLobbies.Contains(info.LobbyId));
            var compatible = _availableLobbies.Count(info => _publicLobbies.Contains(info.LobbyId) && info.ModVersion == BuildInfo.ModVersion);
            CoopSessionLog.Write("SteamLobby", $"Public returned={callback.m_nLobbiesMatching} visible={visible} sameVersion={compatible} metadataRequested={_publicLobbies.Count(_requestedLobbyData.Contains)}");
        }

        private void OnLobbyDataUpdate(LobbyDataUpdate_t callback)
        {
            var lobbyId = new CSteamID(callback.m_ulSteamIDLobby);
            // The callback is global, including other mods and old searches.
            if (lobbyId != _currentLobbyId && !_publicLobbies.Contains(lobbyId) && !_friendsInLobbies.ContainsKey(lobbyId)) return;
            if (callback.m_bSuccess == 0)
            {
                // A failed presence lookup can race a valid result from the public search.
                var overlappingLookup = _publicLobbies.Contains(lobbyId) && _requestedLobbyData.Contains(lobbyId);
                if (lobbyId != _currentLobbyId && !overlappingLookup && _lobbyMetadata.Remove(lobbyId))
                    RefreshLobbyListCache();
                return;
            }

            var wasVisible = _lobbyMetadata.ContainsKey(lobbyId);
            CacheLobbySnapshot(lobbyId);
            if (!wasVisible && _publicLobbies.Contains(lobbyId) && _lobbyMetadata.ContainsKey(lobbyId))
                CoopSessionLog.Write("SteamLobby", $"Public metadata received visible={_publicLobbies.Count(_lobbyMetadata.ContainsKey)}");
        }

        private void CacheLobbySnapshot(CSteamID lobbyId, bool publish = true, bool requestMissing = false)
        {
            // A friend's lobby can belong to another mod sharing the same AppID.
            // Older hosts don't advertise visibility. A limited public search
            // missing a lobby does not prove that the lobby is friends-only.
            var hasFriend = _friendsInLobbies.TryGetValue(lobbyId, out var friendNames);
            SteamLobbyVisibility? visibility = SteamMatchmaking.GetLobbyData(lobbyId, LobbyVisibilityKey) switch
            {
                "friends" => SteamLobbyVisibility.FriendsOnly,
                "public" => SteamLobbyVisibility.Public,
                _ => _publicLobbies.Contains(lobbyId) ? SteamLobbyVisibility.Public : null
            };
            var modId = SteamMatchmaking.GetLobbyData(lobbyId, LobbyModIdKey);
            var protocol = SteamMatchmaking.GetLobbyData(lobbyId, LobbyProtocolKey);
            var version = SteamMatchmaking.GetLobbyData(lobbyId, LobbyVersionKey);
            // Steam may deliver the list before the lobby data. Only the initial
            // result can trigger a retry, never the data update callback itself.
            if (requestMissing && (string.IsNullOrEmpty(modId) || string.IsNullOrEmpty(protocol) || string.IsNullOrWhiteSpace(version)))
                RequestSearchData(lobbyId);

            // Version gates joining, not discovery. Older hosts share the same protocol.
            if (lobbyId != _currentLobbyId &&
                ((!hasFriend && visibility == SteamLobbyVisibility.FriendsOnly) ||
                 modId != LobbyModIdentifier || protocol != SteamPacketCodec.LobbyProtocol))
            {
                if (_lobbyMetadata.Remove(lobbyId) && publish) RefreshLobbyListCache();
                return;
            }

            var lobbyName = SteamMatchmaking.GetLobbyData(lobbyId, LobbyNameKey);
            if (string.IsNullOrWhiteSpace(lobbyName))
            {
                lobbyName = $"Lobby {lobbyId}";
            }

            var hostName = SteamMatchmaking.GetLobbyData(lobbyId, LobbyHostKey);
            if (string.IsNullOrWhiteSpace(hostName))
            {
                hostName = "Host";
            }

            var passwordHash = SteamMatchmaking.GetLobbyData(lobbyId, LobbyPasswordKey);
            var passwordProtectedFlag = SteamMatchmaking.GetLobbyData(lobbyId, LobbyPasswordProtectedKey);
            var requiresPassword = !string.IsNullOrEmpty(passwordHash) || passwordProtectedFlag == "1";
            bool? sharedMode = SteamMatchmaking.GetLobbyData(lobbyId, LobbyCoopModeKey) switch
            {
                "shared" => true,
                "independent" => false,
                _ => null
            };
            var memberCount = SteamMatchmaking.GetNumLobbyMembers(lobbyId);
            var maxMembers = SteamMatchmaking.GetLobbyMemberLimit(lobbyId);
            if (maxMembers <= 0)
            {
                maxMembers = Mathf.Max(memberCount, 2);
            }

            _lobbyMetadata[lobbyId] = new LobbyMetadata
            {
                Info = new LobbyInfo(lobbyId, lobbyName, hostName, memberCount, maxMembers, requiresPassword,
                    sharedMode, visibility, friendNames, version),
                PasswordHash = passwordHash
            };

            if (publish) RefreshLobbyListCache();
        }

        private void RefreshLobbyListCache()
        {
            _availableLobbies.Clear();
            _availableLobbies.AddRange(_lobbyMetadata.Values.Select(meta => meta.Info)
                .OrderByDescending(info => info.HasFriend).ThenByDescending(info => info.ModVersion == BuildInfo.ModVersion)
                .ThenBy(info => info.LobbyName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(info => info.LobbyId.m_SteamID));
            LobbyListUpdated?.Invoke(_availableLobbies);
        }

        private static string HashPassword(string password)
        {
            if (string.IsNullOrEmpty(password))
                return string.Empty;

            using (var sha = SHA256.Create())
            {
                var bytes = Encoding.UTF8.GetBytes(password);
                var hashBytes = sha.ComputeHash(bytes);

                // 手工把 byte[] 转十六进制（大写）
                var sb = new StringBuilder(hashBytes.Length * 2);
                for (int i = 0; i < hashBytes.Length; i++)
                    sb.Append(hashBytes[i].ToString("X2"));
                return sb.ToString();
            }
        }

        // Also covers exiting with a pending lobby search and no transport.
        private void OnApplicationQuit()
        {
            // Leaving the lobby can make the host disconnect this peer. Always
            // submit the final loadout first, regardless of Unity script order.
            try { if (NetService.Instance) NetService.Instance.ShutdownForExit(); }
            finally { ReleaseLobby(); }
        }
        private void OnDestroy() => ReleaseLobby();

        private void ReleaseLobby()
        {
            if (_released) return;
            LobbyListUpdated = null;
            LobbyJoined = null;
            try { LeaveLobby(); }
            finally
            {
                _released = true;
                _lobbyCreatedCallback?.Dispose();
                _lobbyJoinResult?.Dispose();
                _lobbyEnterCallback?.Dispose();
                _lobbyChatUpdateCallback?.Dispose();
                _lobbyMatchListCallback?.Dispose();
                _gameLobbyJoinRequestedCallback?.Dispose();
                _lobbyDataUpdateCallback?.Dispose();
            }
            _availableLobbies.Clear();
            _lobbyMetadata.Clear();
            if (Instance == this) Instance = null;
        }
    }
}
