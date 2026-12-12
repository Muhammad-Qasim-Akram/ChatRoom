using System.Collections.Concurrent;
using System.Net.WebSockets;

namespace ChatRoom.Api.Realtime;

public interface IUserConnectionManager
{
    Task AddAsync(long userId, RoomConnection connection, CancellationToken ct);
    Task RemoveAsync(long userId, RoomConnection connection, CancellationToken ct);
    Task SendToUserAsync(long userId, string json, CancellationToken ct);
    Task SendToUsersAsync(IEnumerable<long> userIds, string json, CancellationToken ct);
    Task SendToUserExceptAsync(long userId, string clientId, string json, CancellationToken ct);
    Task CloseAllForUserAsync(long userId, CancellationToken ct);
    Task CloseAllForUserExceptAsync(long userId, string? exceptClientId, CancellationToken ct);
    Task CloseAllForUserFamilyAsync(long userId, string familyId, CancellationToken ct);
    bool IsConnected(long userId);
}

public sealed class WebSocketUserConnectionManager : IUserConnectionManager
{
    private readonly ConcurrentDictionary<long, ConcurrentDictionary<RoomConnection, byte>> _users = new();

    public Task AddAsync(long userId, RoomConnection connection, CancellationToken ct)
    {
        var connections = _users.GetOrAdd(userId, _ => new ConcurrentDictionary<RoomConnection, byte>());
        connections[connection] = 0;
        return Task.CompletedTask;
    }

    public Task RemoveAsync(long userId, RoomConnection connection, CancellationToken ct)
    {
        if (_users.TryGetValue(userId, out var connections))
        {
            connections.TryRemove(connection, out _);
            if (connections.IsEmpty)
                ((ICollection<KeyValuePair<long, ConcurrentDictionary<RoomConnection, byte>>>)_users)
                    .Remove(new KeyValuePair<long, ConcurrentDictionary<RoomConnection, byte>>(userId, connections));
        }

        return Task.CompletedTask;
    }

    public async Task SendToUserAsync(long userId, string json, CancellationToken ct)
    {
        if (!_users.TryGetValue(userId, out var connections))
            return;

        foreach (var connection in connections.Keys.ToArray())
        {
            try
            {
                await connection.SendAsync(json, ct);
            }
            catch (WebSocketException)
            {
                await RemoveAsync(userId, connection, CancellationToken.None);
            }
            catch (ObjectDisposedException)
            {
                await RemoveAsync(userId, connection, CancellationToken.None);
            }
        }
    }

    public async Task SendToUsersAsync(IEnumerable<long> userIds, string json, CancellationToken ct)
    {
        foreach (var userId in userIds.Distinct())
            await SendToUserAsync(userId, json, ct);
    }

    public async Task SendToUserExceptAsync(long userId, string clientId, string json, CancellationToken ct)
    {
        if (!_users.TryGetValue(userId, out var connections))
            return;

        foreach (var connection in connections.Keys.Where(connection => connection.ClientId != clientId).ToArray())
        {
            try
            {
                await connection.SendAsync(json, ct);
            }
            catch (WebSocketException)
            {
                await RemoveAsync(userId, connection, CancellationToken.None);
            }
            catch (ObjectDisposedException)
            {
                await RemoveAsync(userId, connection, CancellationToken.None);
            }
        }
    }

    public async Task CloseAllForUserAsync(long userId, CancellationToken ct)
    {
        if (_users.TryGetValue(userId, out var connections))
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
            ((ICollection<KeyValuePair<long, ConcurrentDictionary<RoomConnection, byte>>>)_users)
                .Remove(new KeyValuePair<long, ConcurrentDictionary<RoomConnection, byte>>(userId, connections));
        }
    }

    public async Task CloseAllForUserExceptAsync(long userId, string? exceptClientId, CancellationToken ct)
    {
        if (_users.TryGetValue(userId, out var connections))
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

    public async Task CloseAllForUserFamilyAsync(long userId, string familyId, CancellationToken ct)
    {
        if (_users.TryGetValue(userId, out var connections))
        {
            foreach (var connection in connections.Keys.Where(c => c.FamilyId == familyId))
            {
                await connection.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Session revoked");
                connections.TryRemove(connection, out _);
            }
        }
    }

    public bool IsConnected(long userId) =>
        _users.TryGetValue(userId, out var connections) && !connections.IsEmpty;
}
