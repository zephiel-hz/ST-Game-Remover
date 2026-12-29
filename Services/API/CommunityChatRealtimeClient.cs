using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SteamPluginManager.Models;

namespace SteamPluginManager.Services.API
{
    public static class CommunityChatRealtimeClient
    {
        private static ClientWebSocket? _webSocket;
        private static CancellationTokenSource? _cts;
        private static bool _isRunning;
        private static bool _messagesChannelJoined;
        private static string _localDeviceId = string.Empty;
        private static UserProfile? _localProfile;
        private static readonly object _lock = new();
        private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };
        private static readonly HashSet<string> _onlineUsers = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Dictionary<string, UserProfile>> _presenceByKey = new(StringComparer.OrdinalIgnoreCase);

        public static event Action<ChatMessage>? OnMessageReceived;
        public static event Action<long>? OnMessageDeleted;
        public static event Action<UserProfile>? OnUserProfileUpdated;
        public static event Action<bool>? OnConnectionStatusChanged;
        public static event Action<HashSet<string>>? OnOnlineUsersChanged;
        public static event Action<string?, string?>? OnUserOffline;
        public static event Action<List<UserProfile>>? OnPresenceSynced;

        public static bool IsConnected => _webSocket != null && _webSocket.State == WebSocketState.Open;

        public static bool IsUserOnline(string? username)
        {
            if (string.IsNullOrWhiteSpace(username)) return false;
            lock (_onlineUsers)
            {
                return _onlineUsers.Contains(username.Trim().TrimStart('@'));
            }
        }

        public static void RegisterOnlineUser(string? username)
        {
            if (string.IsNullOrWhiteSpace(username)) return;
            string clean = username.Trim().TrimStart('@');
            bool changed = false;
            lock (_onlineUsers)
            {
                if (_onlineUsers.Add(clean))
                {
                    changed = true;
                }
            }
            if (changed)
            {
                HashSet<string> copy;
                lock (_onlineUsers) { copy = new HashSet<string>(_onlineUsers, StringComparer.OrdinalIgnoreCase); }
                OnOnlineUsersChanged?.Invoke(copy);
            }
        }

        public static void UnregisterOnlineUser(string? username)
        {
            if (string.IsNullOrWhiteSpace(username)) return;
            string clean = username.Trim().TrimStart('@');
            bool changed = false;
            lock (_onlineUsers)
            {
                if (_onlineUsers.Remove(clean))
                {
                    changed = true;
                }
            }
            if (changed)
            {
                HashSet<string> copy;
                lock (_onlineUsers) { copy = new HashSet<string>(_onlineUsers, StringComparer.OrdinalIgnoreCase); }
                OnOnlineUsersChanged?.Invoke(copy);
            }
        }

        public static void SetOnlineUsers(IEnumerable<string> users)
        {
            lock (_onlineUsers)
            {
                _onlineUsers.Clear();
                foreach (var u in users)
                {
                    if (!string.IsNullOrWhiteSpace(u))
                    {
                        _onlineUsers.Add(u.Trim().TrimStart('@'));
                    }
                }
            }
            HashSet<string> copy;
            lock (_onlineUsers) { copy = new HashSet<string>(_onlineUsers, StringComparer.OrdinalIgnoreCase); }
            OnOnlineUsersChanged?.Invoke(copy);
        }

        public static HashSet<string> GetOnlineUsersSnapshot()
        {
            lock (_onlineUsers)
            {
                return new HashSet<string>(_onlineUsers, StringComparer.OrdinalIgnoreCase);
            }
        }

        public static List<UserProfile> GetLivePresenceUsers()
        {
            lock (_presenceByKey)
            {
                return BuildPresenceSnapshotLocked();
            }
        }

        public static bool IsDeviceOrNamePresent(string? deviceId, string? username)
        {
            string cleanName = string.IsNullOrWhiteSpace(username) ? string.Empty : username.Trim().TrimStart('@');
            lock (_presenceByKey)
            {
                foreach (var refs in _presenceByKey.Values)
                {
                    foreach (var p in refs.Values)
                    {
                        if (!string.IsNullOrWhiteSpace(deviceId) &&
                            !string.IsNullOrWhiteSpace(p.DeviceId) &&
                            string.Equals(deviceId, p.DeviceId, StringComparison.OrdinalIgnoreCase))
                            return true;

                        if (!string.IsNullOrEmpty(cleanName) &&
                            !string.IsNullOrWhiteSpace(p.DisplayName) &&
                            string.Equals(cleanName, p.DisplayName.Trim().TrimStart('@'), StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }
            return false;
        }

        public static void SetCurrentUserPresence(UserProfile? profile, string? deviceId)
        {
            _localProfile = profile;
            _localDeviceId = !string.IsNullOrWhiteSpace(deviceId)
                ? deviceId.Trim()
                : (profile?.DeviceId?.Trim() ?? string.Empty);

            if (!string.IsNullOrWhiteSpace(profile?.DisplayName))
                RegisterOnlineUser(profile.DisplayName);

            var ws = _webSocket;
            if (_messagesChannelJoined && ws != null && ws.State == WebSocketState.Open)
                _ = TrackPresenceAsync(ws, CancellationToken.None);
        }

        private static List<UserProfile> BuildPresenceSnapshotLocked()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<UserProfile>();
            foreach (var refs in _presenceByKey.Values)
            {
                foreach (var meta in refs.Values)
                {
                    string identity = !string.IsNullOrWhiteSpace(meta.DeviceId)
                        ? $"d:{meta.DeviceId}"
                        : (!string.IsNullOrWhiteSpace(meta.DisplayName) ? $"n:{meta.DisplayName.Trim().TrimStart('@')}" : string.Empty);
                    if (string.IsNullOrEmpty(identity) || !seen.Add(identity))
                        continue;

                    list.Add(meta);
                }
            }
            return list;
        }

        public static void Start()
        {
            lock (_lock)
            {
                if (_isRunning) return;
                _isRunning = true;
                _cts = new CancellationTokenSource();
                Task.Run(() => ConnectionLoopAsync(_cts.Token));
            }
        }

        public static void Stop()
        {
            ClientWebSocket? oldWs;
            CancellationTokenSource? oldCts;

            lock (_lock)
            {
                _isRunning = false;
                _messagesChannelJoined = false;
                lock (_presenceByKey)
                {
                    _presenceByKey.Clear();
                }

                oldCts = _cts;
                _cts = null;
                oldWs = _webSocket;
                _webSocket = null;
            }

            try
            {
                oldCts?.Cancel();
                oldCts?.Dispose();
            }
            catch { }

            if (oldWs != null)
            {
                _ = Task.Run(() =>
                {
                    try
                    {
                        if (oldWs.State == WebSocketState.Open)
                        {
                            oldWs.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", CancellationToken.None).Wait(1000);
                        }
                    }
                    catch { }
                    finally
                    {
                        try { oldWs.Dispose(); } catch { }
                    }
                });
            }

            OnConnectionStatusChanged?.Invoke(false);
        }

        public static async Task BroadcastProfileUpdatedAsync(UserProfile profile)
        {
            if (_webSocket == null || _webSocket.State != WebSocketState.Open || profile == null) return;
            try
            {
                var msg = new
                {
                    topic = "realtime:public:community_messages",
                    @event = "broadcast",
                    payload = new
                    {
                        type = "broadcast",
                        @event = "user_profile_updated",
                        record = new
                        {
                            id = profile.Id,
                            device_id = profile.DeviceId,
                            display_name = profile.DisplayName,
                            bio = profile.Bio,
                            avatar_url = profile.AvatarUrl,
                            level = profile.Level,
                            updated_at = DateTime.UtcNow.ToString("o")
                        }
                    },
                    @ref = $"broadcast_prof_{DateTime.UtcNow.Ticks}"
                };
                string json = JsonSerializer.Serialize(msg);
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                await _webSocket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None);
                Logger.Log($"[CommunityChatRealtime] Broadcasted profile update for {profile.DisplayName}");
            }
            catch (Exception ex)
            {
                Logger.Log($"[CommunityChatRealtime] BroadcastProfileUpdatedAsync error: {ex.Message}");
            }
        }

        public static void BroadcastUserOffline(string? username, string? deviceId)
        {
            _ = BroadcastUserOfflineAsync(username, deviceId, CancellationToken.None);
        }

        public static async Task BroadcastUserOfflineAsync(string? username, string? deviceId, CancellationToken ct = default)
        {
            var ws = _webSocket;
            if (ws == null || ws.State != WebSocketState.Open) return;
            try
            {
                var untrack = new
                {
                    topic = "realtime:public:community_messages",
                    @event = "presence",
                    payload = new
                    {
                        type = "presence",
                        @event = "untrack"
                    },
                    @ref = $"presence_untrack_{DateTime.UtcNow.Ticks}"
                };
                byte[] untrackBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(untrack));
                await ws.SendAsync(new ArraySegment<byte>(untrackBytes), WebSocketMessageType.Text, true, ct);

                var msg = new
                {
                    topic = "realtime:public:community_messages",
                    @event = "broadcast",
                    payload = new
                    {
                        type = "broadcast",
                        @event = "user_offline",
                        username = username ?? string.Empty,
                        device_id = deviceId ?? string.Empty
                    },
                    @ref = $"broadcast_off_{DateTime.UtcNow.Ticks}"
                };
                string json = JsonSerializer.Serialize(msg);
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
                Logger.Log($"[CommunityChatRealtime] Broadcasted user offline: {username} ({deviceId})");
            }
            catch (Exception ex)
            {
                Logger.Log($"[CommunityChatRealtime] BroadcastUserOffline error: {ex.Message}");
            }
        }

        private static async Task ConnectionLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _isRunning)
            {
                try
                {
                    string rawUrl = SupabaseConfig.SupabaseUrl?.Trim() ?? string.Empty;
                    if (string.IsNullOrEmpty(rawUrl))
                    {
                        await Task.Delay(5000, ct);
                        continue;
                    }

                    string wsUrl = rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                        ? "wss://" + rawUrl.Substring(8)
                        : (rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                            ? "ws://" + rawUrl.Substring(7)
                            : "wss://" + rawUrl);

                    wsUrl = wsUrl.TrimEnd('/') + $"/realtime/v1/websocket?apikey={SupabaseConfig.SupabaseKey}&vsn=1.0.0";

                    using var ws = new ClientWebSocket();
                    _webSocket = ws;

                    Logger.Log("[CommunityChatRealtime] Connecting to Supabase Realtime WebSocket...");
                    await ws.ConnectAsync(new Uri(wsUrl), ct);

                    if (ws.State == WebSocketState.Open)
                    {
                        Logger.Log("[CommunityChatRealtime] Connected to Supabase Realtime!");
                        OnConnectionStatusChanged?.Invoke(true);

                        _messagesChannelJoined = false;
                        // Join community_messages channel (INSERT, DELETE, Broadcast, and Presence)
                        await JoinChannelAsync(ws, ct);

                        // Start heartbeat task
                        using var hbCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        var hbTask = Task.Run(() => HeartbeatLoopAsync(ws, hbCts.Token), hbCts.Token);

                        // Receive loop
                        await ReceiveLoopAsync(ws, ct);

                        hbCts.Cancel();
                        try { await hbTask; } catch { }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Logger.Log($"[CommunityChatRealtime] WebSocket error: {ex.Message}");
                    OnConnectionStatusChanged?.Invoke(false);
                }

                if (!ct.IsCancellationRequested && _isRunning)
                {
                    // Reconnect delay
                    await Task.Delay(3000, ct);
                }
            }

            OnConnectionStatusChanged?.Invoke(false);
        }

        private static async Task JoinChannelAsync(ClientWebSocket ws, CancellationToken ct)
        {
            string presenceKey = !string.IsNullOrWhiteSpace(_localDeviceId)
                ? _localDeviceId
                : (_localProfile?.Id?.ToString() ?? string.Empty);

            // 1. Join community_messages (INSERT & DELETE & BROADCAST & PRESENCE)
            var joinMessages = new
            {
                topic = "realtime:public:community_messages",
                @event = "phx_join",
                payload = new
                {
                    config = new
                    {
                        broadcast = new { ack = false, self = false },
                        presence = new { key = presenceKey },
                        postgres_changes = new object[]
                        {
                            new
                            {
                                @event = "INSERT",
                                schema = "public",
                                table = "community_messages"
                            },
                            new
                            {
                                @event = "DELETE",
                                schema = "public",
                                table = "community_messages"
                            }
                        }
                    }
                },
                @ref = "join_messages"
            };

            string jsonMessages = JsonSerializer.Serialize(joinMessages);
            byte[] bytesMessages = Encoding.UTF8.GetBytes(jsonMessages);
            await ws.SendAsync(new ArraySegment<byte>(bytesMessages), WebSocketMessageType.Text, true, ct);
            Logger.Log("[CommunityChatRealtime] Sent phx_join for community_messages (INSERT & DELETE)");

            // 2. Join user_profiles (INSERT & UPDATE) for realtime name and badge updates
            var joinProfiles = new
            {
                topic = "realtime:public:user_profiles",
                @event = "phx_join",
                payload = new
                {
                    config = new
                    {
                        postgres_changes = new object[]
                        {
                            new
                            {
                                @event = "INSERT",
                                schema = "public",
                                table = "user_profiles"
                            },
                            new
                            {
                                @event = "UPDATE",
                                schema = "public",
                                table = "user_profiles"
                            }
                        }
                    }
                },
                @ref = "join_profiles"
            };

            string jsonProfiles = JsonSerializer.Serialize(joinProfiles);
            byte[] bytesProfiles = Encoding.UTF8.GetBytes(jsonProfiles);
            await ws.SendAsync(new ArraySegment<byte>(bytesProfiles), WebSocketMessageType.Text, true, ct);
            Logger.Log("[CommunityChatRealtime] Sent phx_join for user_profiles (INSERT & UPDATE)");
        }

        private static async Task TrackPresenceAsync(ClientWebSocket ws, CancellationToken ct)
        {
            if (ws.State != WebSocketState.Open) return;
            string deviceId = !string.IsNullOrWhiteSpace(_localDeviceId)
                ? _localDeviceId
                : (_localProfile?.DeviceId ?? string.Empty);
            string displayName = _localProfile?.DisplayName ?? string.Empty;
            if (string.IsNullOrWhiteSpace(deviceId) && string.IsNullOrWhiteSpace(displayName))
                return;

            try
            {
                var trackMsg = new
                {
                    topic = "realtime:public:community_messages",
                    @event = "presence",
                    payload = new
                    {
                        type = "presence",
                        @event = "track",
                        payload = new
                        {
                            id = _localProfile?.Id,
                            device_id = deviceId,
                            display_name = displayName,
                            bio = _localProfile?.Bio ?? string.Empty,
                            avatar_url = _localProfile?.AvatarUrl ?? string.Empty,
                            level = _localProfile?.Level ?? 1
                        }
                    },
                    @ref = $"presence_track_{DateTime.UtcNow.Ticks}"
                };

                byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(trackMsg));
                await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
            }
            catch (Exception ex)
            {
                Logger.Log($"[CommunityChatRealtime] TrackPresenceAsync error: {ex.Message}");
            }
        }

        private static async Task HeartbeatLoopAsync(ClientWebSocket ws, CancellationToken ct)
        {
            int hbCount = 0;
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                try
                {
                    await Task.Delay(25000, ct);
                    if (ws.State != WebSocketState.Open) break;

                    hbCount++;
                    var hb = new
                    {
                        topic = "phoenix",
                        @event = "heartbeat",
                        payload = new { },
                        @ref = $"hb_{hbCount}"
                    };

                    byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(hb));
                    await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
                }
                catch { break; }
            }
        }

        private static async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
        {
            var buffer = new byte[8192];
            using var ms = new MemoryStream();

            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                WebSocketReceiveResult result;
                ms.SetLength(0);

                do
                {
                    result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closed by server", ct);
                        return;
                    }
                    ms.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Text)
                {
                    string messageText = Encoding.UTF8.GetString(ms.ToArray());
                    ProcessIncomingMessage(messageText);
                }
            }
        }

        private static void ProcessIncomingMessage(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                string topic = root.TryGetProperty("topic", out var topicProp) ? topicProp.GetString() ?? "" : "";
                string eventName = root.TryGetProperty("event", out var ev) ? ev.GetString() ?? "" : "";

                if (string.Equals(eventName, "phx_reply", StringComparison.OrdinalIgnoreCase))
                {
                    string msgRef = root.TryGetProperty("ref", out var refProp) ? refProp.GetString() ?? "" : "";
                    if (string.Equals(msgRef, "join_messages", StringComparison.OrdinalIgnoreCase) &&
                        root.TryGetProperty("payload", out var replyPayload) &&
                        replyPayload.TryGetProperty("status", out var statusProp) &&
                        string.Equals(statusProp.GetString(), "ok", StringComparison.OrdinalIgnoreCase))
                    {
                        _messagesChannelJoined = true;
                        var ws = _webSocket;
                        if (ws != null && ws.State == WebSocketState.Open)
                            _ = TrackPresenceAsync(ws, CancellationToken.None);
                    }
                    return;
                }

                if (string.Equals(eventName, "presence_state", StringComparison.OrdinalIgnoreCase))
                {
                    if (root.TryGetProperty("payload", out var statePayload))
                        ApplyPresenceState(statePayload);
                    return;
                }

                if (string.Equals(eventName, "presence_diff", StringComparison.OrdinalIgnoreCase))
                {
                    if (root.TryGetProperty("payload", out var diffPayload))
                        ApplyPresenceDiff(diffPayload);
                    return;
                }

                if (!string.Equals(eventName, "postgres_changes", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(eventName, "broadcast", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(eventName, "INSERT", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(eventName, "UPDATE", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(eventName, "DELETE", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (!root.TryGetProperty("payload", out var payload))
                    return;

                // ==========================================
                // 0. Handle Broadcast Events (Direct WebSocket relay)
                // ==========================================
                if (string.Equals(eventName, "broadcast", StringComparison.OrdinalIgnoreCase) ||
                    (payload.TryGetProperty("type", out var typeCheck) && string.Equals(typeCheck.GetString(), "broadcast", StringComparison.OrdinalIgnoreCase)))
                {
                    string bEvent = "";
                    if (payload.TryGetProperty("event", out var bEv))
                        bEvent = bEv.GetString() ?? "";

                    if (string.Equals(bEvent, "user_profile_updated", StringComparison.OrdinalIgnoreCase))
                    {
                        JsonElement recordElem;
                        if (payload.TryGetProperty("record", out var rec1))
                            recordElem = rec1;
                        else if (payload.TryGetProperty("payload", out var pl) && pl.TryGetProperty("record", out var rec2))
                            recordElem = rec2;
                        else
                            return;

                        var profile = JsonSerializer.Deserialize<UserProfile>(recordElem.GetRawText(), _jsonOptions);
                        if (profile != null && (profile.Id.HasValue || !string.IsNullOrWhiteSpace(profile.DeviceId)))
                        {
                            Logger.Log($"[CommunityChatRealtime] Broadcast UserProfile updated: {profile.DisplayName} (Level: {profile.Level})");
                            OnUserProfileUpdated?.Invoke(profile);
                        }
                        return;
                    }
                    else if (string.Equals(bEvent, "user_offline", StringComparison.OrdinalIgnoreCase))
                    {
                        string? username = payload.TryGetProperty("username", out var u) ? u.GetString() : null;
                        string? devId = payload.TryGetProperty("device_id", out var d) ? d.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(username))
                        {
                            UnregisterOnlineUser(username);
                        }
                        Logger.Log($"[CommunityChatRealtime] Broadcast UserOffline received: {username} ({devId})");
                        OnUserOffline?.Invoke(username, devId);
                        return;
                    }
                }

                string changeType = "";
                string tableName = "";

                if (payload.TryGetProperty("data", out var dataElement))
                {
                    if (dataElement.TryGetProperty("type", out var typeProp))
                        changeType = typeProp.GetString() ?? "";
                    if (dataElement.TryGetProperty("table", out var tableProp))
                        tableName = tableProp.GetString() ?? "";
                }
                else
                {
                    if (payload.TryGetProperty("type", out var rootTypeProp))
                        changeType = rootTypeProp.GetString() ?? "";
                    if (payload.TryGetProperty("table", out var rootTableProp))
                        tableName = rootTableProp.GetString() ?? "";
                }

                if (string.IsNullOrEmpty(tableName))
                {
                    if (topic.Contains("user_profiles", StringComparison.OrdinalIgnoreCase))
                        tableName = "user_profiles";
                    else if (topic.Contains("community_messages", StringComparison.OrdinalIgnoreCase))
                        tableName = "community_messages";
                }

                // ==========================================
                // 1. Table: user_profiles (INSERT & UPDATE)
                // ==========================================
                if (string.Equals(tableName, "user_profiles", StringComparison.OrdinalIgnoreCase))
                {
                    JsonElement recordElement;
                    if (payload.TryGetProperty("data", out var d) && d.TryGetProperty("record", out var rec1))
                    {
                        recordElement = rec1;
                    }
                    else if (payload.TryGetProperty("record", out var rec2))
                    {
                        recordElement = rec2;
                    }
                    else
                    {
                        return;
                    }

                    var profile = JsonSerializer.Deserialize<UserProfile>(recordElement.GetRawText(), _jsonOptions);
                    if (profile != null && (profile.Id.HasValue || !string.IsNullOrWhiteSpace(profile.DeviceId)))
                    {
                        Logger.Log($"[CommunityChatRealtime] PostgresChanges UserProfile updated: {profile.DisplayName} (Level: {profile.Level})");
                        OnUserProfileUpdated?.Invoke(profile);
                    }
                    return;
                }

                // ==========================================
                // 2. Table: community_messages
                // ==========================================
                // Handle DELETE event
                if (string.Equals(changeType, "DELETE", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(eventName, "DELETE", StringComparison.OrdinalIgnoreCase))
                {
                    JsonElement oldRec;
                    if (payload.TryGetProperty("data", out var d) && d.TryGetProperty("old_record", out var o1))
                    {
                        oldRec = o1;
                    }
                    else if (payload.TryGetProperty("old_record", out var o2))
                    {
                        oldRec = o2;
                    }
                    else
                    {
                        return;
                    }

                    if (oldRec.TryGetProperty("id", out var idProp) && idProp.TryGetInt64(out long deletedId))
                    {
                        Logger.Log($"[CommunityChatRealtime] Message deleted: {deletedId}");
                        OnMessageDeleted?.Invoke(deletedId);
                    }
                    return;
                }

                // Handle INSERT event
                JsonElement msgRecordElement;
                if (payload.TryGetProperty("data", out var data) && data.TryGetProperty("record", out var mrec1))
                {
                    msgRecordElement = mrec1;
                }
                else if (payload.TryGetProperty("record", out var mrec2))
                {
                    msgRecordElement = mrec2;
                }
                else
                {
                    return;
                }

                var msg = JsonSerializer.Deserialize<ChatMessage>(msgRecordElement.GetRawText(), _jsonOptions);
                if (msg != null && msg.Id > 0 && !string.IsNullOrWhiteSpace(msg.Message))
                {
                    if (!string.IsNullOrWhiteSpace(msg.SenderName))
                    {
                        RegisterOnlineUser(msg.SenderName);
                    }
                    OnMessageReceived?.Invoke(msg);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[CommunityChatRealtime] ProcessIncomingMessage error: {ex.Message}");
            }
        }

        private static void ApplyPresenceState(JsonElement payload)
        {
            if (payload.ValueKind != JsonValueKind.Object) return;

            List<UserProfile> snapshot;
            HashSet<string> onlineCopy;
            lock (_presenceByKey)
            {
                _presenceByKey.Clear();
                MergePresenceEntriesLocked(payload, isJoin: true);
                snapshot = BuildPresenceSnapshotLocked();
                SyncOnlineNamesLocked(snapshot);
                lock (_onlineUsers)
                {
                    onlineCopy = new HashSet<string>(_onlineUsers, StringComparer.OrdinalIgnoreCase);
                }
            }

            OnPresenceSynced?.Invoke(snapshot);
            OnOnlineUsersChanged?.Invoke(onlineCopy);
        }

        private static void ApplyPresenceDiff(JsonElement payload)
        {
            if (payload.ValueKind != JsonValueKind.Object) return;

            List<UserProfile> leftUsers = new();
            List<UserProfile> snapshot;
            HashSet<string> onlineCopy;

            lock (_presenceByKey)
            {
                if (payload.TryGetProperty("joins", out var joinsEl) && joinsEl.ValueKind == JsonValueKind.Object)
                    MergePresenceEntriesLocked(joinsEl, isJoin: true);

                if (payload.TryGetProperty("leaves", out var leavesEl) && leavesEl.ValueKind == JsonValueKind.Object)
                    leftUsers = RemovePresenceEntriesLocked(leavesEl);

                snapshot = BuildPresenceSnapshotLocked();
                SyncOnlineNamesLocked(snapshot);
                foreach (var left in leftUsers)
                {
                    if (!string.IsNullOrWhiteSpace(left.DisplayName))
                    {
                        string clean = left.DisplayName.Trim().TrimStart('@');
                        if (!snapshot.Exists(s => string.Equals(s.DisplayName?.Trim().TrimStart('@'), clean, StringComparison.OrdinalIgnoreCase)))
                        {
                            lock (_onlineUsers) { _onlineUsers.Remove(clean); }
                        }
                    }
                }
                lock (_onlineUsers)
                {
                    onlineCopy = new HashSet<string>(_onlineUsers, StringComparer.OrdinalIgnoreCase);
                }
            }

            foreach (var left in leftUsers)
            {
                bool stillPresent = snapshot.Exists(s =>
                    (!string.IsNullOrWhiteSpace(left.DeviceId) && string.Equals(s.DeviceId, left.DeviceId, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(left.DisplayName) && string.Equals(s.DisplayName, left.DisplayName, StringComparison.OrdinalIgnoreCase)));
                if (!stillPresent)
                    OnUserOffline?.Invoke(left.DisplayName, left.DeviceId);
            }

            OnPresenceSynced?.Invoke(snapshot);
            OnOnlineUsersChanged?.Invoke(onlineCopy);
        }

        private static void MergePresenceEntriesLocked(JsonElement mapElement, bool isJoin)
        {
            if (!isJoin) return;
            foreach (var prop in mapElement.EnumerateObject())
            {
                if (!prop.Value.TryGetProperty("metas", out var metasEl) || metasEl.ValueKind != JsonValueKind.Array)
                    continue;

                if (!_presenceByKey.TryGetValue(prop.Name, out var refs))
                {
                    refs = new Dictionary<string, UserProfile>(StringComparer.OrdinalIgnoreCase);
                    _presenceByKey[prop.Name] = refs;
                }

                foreach (var meta in metasEl.EnumerateArray())
                {
                    string phxRef = meta.TryGetProperty("phx_ref", out var refEl) ? refEl.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
                    var profile = ParsePresenceMeta(meta, prop.Name);
                    if (profile != null)
                        refs[phxRef] = profile;
                }

                if (refs.Count == 0)
                    _presenceByKey.Remove(prop.Name);
            }
        }

        private static List<UserProfile> RemovePresenceEntriesLocked(JsonElement mapElement)
        {
            var removed = new List<UserProfile>();
            foreach (var prop in mapElement.EnumerateObject())
            {
                if (!_presenceByKey.TryGetValue(prop.Name, out var refs))
                    continue;

                if (prop.Value.TryGetProperty("metas", out var metasEl) && metasEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var meta in metasEl.EnumerateArray())
                    {
                        string phxRef = meta.TryGetProperty("phx_ref", out var refEl) ? refEl.GetString() ?? string.Empty : string.Empty;
                        if (!string.IsNullOrEmpty(phxRef) && refs.TryGetValue(phxRef, out var existing))
                        {
                            removed.Add(existing);
                            refs.Remove(phxRef);
                        }
                    }
                }

                if (refs.Count == 0)
                    _presenceByKey.Remove(prop.Name);
            }
            return removed;
        }

        private static UserProfile? ParsePresenceMeta(JsonElement meta, string fallbackKey)
        {
            string displayName = meta.TryGetProperty("display_name", out var dnEl) ? dnEl.GetString() ?? string.Empty : string.Empty;
            string deviceId = meta.TryGetProperty("device_id", out var devEl) ? devEl.GetString() ?? fallbackKey : fallbackKey;
            if (string.IsNullOrWhiteSpace(displayName) && string.IsNullOrWhiteSpace(deviceId))
                return null;

            return new UserProfile
            {
                Id = meta.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out int uid) ? uid : null,
                DeviceId = deviceId,
                DisplayName = displayName,
                Bio = meta.TryGetProperty("bio", out var bioEl) ? bioEl.GetString() ?? string.Empty : string.Empty,
                AvatarUrl = meta.TryGetProperty("avatar_url", out var avEl) ? avEl.GetString() ?? string.Empty : string.Empty,
                Level = meta.TryGetProperty("level", out var lvlEl) && lvlEl.TryGetInt32(out int lvl) ? lvl : 1,
                IsOnline = true,
                LastSeen = DateTime.UtcNow
            };
        }

        private static void SyncOnlineNamesLocked(List<UserProfile> snapshot)
        {
            lock (_onlineUsers)
            {
                _onlineUsers.Clear();
                foreach (var p in snapshot)
                {
                    if (!string.IsNullOrWhiteSpace(p.DisplayName))
                        _onlineUsers.Add(p.DisplayName.Trim().TrimStart('@'));
                }
            }
        }
    }
}
