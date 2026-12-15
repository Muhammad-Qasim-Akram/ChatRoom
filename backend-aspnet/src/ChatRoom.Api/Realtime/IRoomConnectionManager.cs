using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;

namespace ChatRoom.Api.Realtime;

// Abstraction over the realtime fan-out (Django's channel layer + group_send).
// Kept as an interface so the raw-WebSocket implementation below can later be
// swapped for a SignalR/Redis-backplane one WITHOUT touching the middleware or
// the frontend (decision: Option A, same URL + frames).
public interface IRoomConnectionManager
{
    Task AddAsync(string group, RoomConnection connection, CancellationToken ct);
    Task RemoveAsync(string group, RoomConnection connection, CancellationToken ct);
    Task BroadcastAsync(string group, string json, CancellationToken ct);
    // Send only to connections in the group owned by the given users (Phase 1 item 2:
    // per-recipient read-receipt filtering; Phase 2 typing uses it too).
    Task SendToUsersInGroupAsync(string group, IEnumerable<long> userIds, string json, CancellationToken ct);
    Task CloseAllForUserAsync(long userId, CancellationToken ct);
    Task CloseAllForUserExceptAsync(long userId, string? exceptClientId, CancellationToken ct);
    Task CloseAllForUserFamilyAsync(long userId, string familyId, CancellationToken ct);
}

// A single WebSocket plus a per-connection send lock.
// ASP.NET forbids concurrent SendAsync on one socket, so sends are serialized.
public sealed class RoomConnection
{
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    public WebSocket Socket { get; }
    public string ClientId { get; }
    public long UserId { get; }

    // Phase 2 per-socket auth lifecycle (set by the WebSocket middleware):
    // access-token expiry for the auth_expiring/4401 watchdog, the refresh-token
    // family for session-scoped closes (Phase 4), and ping/idle tracking.
    public DateTime? ExpiresAt { get; set; }
    public string? FamilyId { get; set; }
    public int TokenVersion { get; set; }
    public DateTime LastActivityAt { get; set; } = DateTime.UtcNow;
    public bool AuthExpiringSent { get; set; }

    public async Task CloseAsync(WebSocketCloseStatus code, string reason)
    {
        if (Socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
        try
        {
            await _sendLock.WaitAsync(CancellationToken.None);
            try
            {
                if (Socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    // CloseOutputAsync (not the full CloseAsync handshake) so a
                    // client that never replies can't block the caller (e.g. an
                    // HTTP session-revoke request) forever. Bounded by a timeout.
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await Socket.CloseOutputAsync(code, reason, timeout.Token);
                }
            }
            finally
            {
                _sendLock.Release();
            }
        }
        catch
        {
            // Socket already gone; the receive loop's finally removes it.
        }
    }

    public RoomConnection(WebSocket socket, long userId, string? clientId = null)
    {
        Socket = socket;
        UserId = userId;
        ClientId = string.IsNullOrWhiteSpace(clientId) ? Guid.NewGuid().ToString("N") : clientId;
    }

    public async Task SendAsync(string json, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct);
        try
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            await Socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
        }
        finally
        {
            _sendLock.Release();
        }
    }
}

// Default implementation: in-memory groups keyed by "chat_<slug>" (mirrors Django).
public class WebSocketRoomConnectionManager : IRoomConnectionManager
{
    // group name -> set of connections
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<RoomConnection, byte>> _groups = new();
    // userId -> set of connections (for efficient close-all-for-user)
    private readonly ConcurrentDictionary<long, ConcurrentDictionary<RoomConnection, byte>> _userConnections = new();

    public Task AddAsync(string group, RoomConnection connection, CancellationToken ct)
    {
        var conns = _groups.GetOrAdd(group, _ => new ConcurrentDictionary<RoomConnection, byte>());
        conns[connection] = 0;

        var userConns = _userConnections.GetOrAdd(connection.UserId, _ => new ConcurrentDictionary<RoomConnection, byte>());
        userConns[connection] = 0;

        return Task.CompletedTask;
    }

    public Task RemoveAsync(string group, RoomConnection connection, CancellationToken ct)
    {
        if (_groups.TryGetValue(group, out var conns))
        {
            conns.TryRemove(connection, out _);
            if (conns.IsEmpty) _groups.TryRemove(group, out _);
        }

        if (_userConnections.TryGetValue(connection.UserId, out var userConns))
        {
            userConns.TryRemove(connection, out _);
            if (userConns.IsEmpty) _userConnections.TryRemove(connection.UserId, out _);
        }

        return Task.CompletedTask;
    }

    public async Task BroadcastAsync(string group, string json, CancellationToken ct)
    {
        if (!_groups.TryGetValue(group, out var conns)) return;

        foreach (var conn in conns.Keys.ToList())
        {
            try
            {
                await conn.SendAsync(json, ct);
            }
            catch
            {
                // Dead socket: drop it so future broadcasts skip it.
                await RemoveAsync(group, conn, CancellationToken.None);
            }
        }
    }

    public async Task SendToUsersInGroupAsync(string group, IEnumerable<long> userIds, string json, CancellationToken ct)
    {
        if (!_groups.TryGetValue(group, out var conns)) return;
        var wanted = userIds.ToHashSet();
        foreach (var conn in conns.Keys.ToList())
        {
            if (!wanted.Contains(conn.UserId)) continue;
            try
            {
                await conn.SendAsync(json, ct);
            }
            catch
            {
                await RemoveAsync(group, conn, CancellationToken.None);
            }
        }
    }

    public async Task CloseAllForUserAsync(long userId, CancellationToken ct)
    {
        if (_userConnections.TryGetValue(userId, out var connections))
        {
            foreach (var connection in connections.Keys)
            {
                try
                {
                    if (connection.Socket.State == WebSocketState.Open)
                        await connection.Socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Token revoked", CancellationToken.None);
                    else if (connection.Socket.State == WebSocketState.CloseReceived)
                        await connection.Socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "Token revoked", CancellationToken.None);
                }
                catch { }
            }
            connections.Clear();
            _userConnections.TryRemove(userId, out _);
        }
    }

    public async Task CloseAllForUserFamilyAsync(long userId, string familyId, CancellationToken ct)
    {
        if (_userConnections.TryGetValue(userId, out var connections))
        {
            foreach (var connection in connections.Keys.Where(c => c.FamilyId == familyId))
            {
                await connection.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Session revoked");
                connections.TryRemove(connection, out _);
            }
        }
    }

    public async Task CloseAllForUserExceptAsync(long userId, string? exceptClientId, CancellationToken ct)
    {
        if (_userConnections.TryGetValue(userId, out var connections))
        {
            foreach (var connection in connections.Keys.Where(c => c.ClientId != exceptClientId))
            {
                try
                {
                    if (connection.Socket.State == WebSocketState.Open)
                        await connection.Socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Token revoked", CancellationToken.None);
                    else if (connection.Socket.State == WebSocketState.CloseReceived)
                        await connection.Socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "Token revoked", CancellationToken.None);
                }
                catch { }
                connections.TryRemove(connection, out _);
            }
        }
    }
}