using System.Collections.Concurrent;
using ChatRoom.Api.Services;

namespace ChatRoom.Tests;

public sealed class FakeCallProvider : ICallProvider
{
    private readonly ConcurrentDictionary<string, CallParticipantSnapshot[]> _participants = new();
    private readonly ConcurrentDictionary<string, byte> _removed = new();
    private readonly ConcurrentDictionary<string, byte> _ended = new();
    private readonly ConcurrentDictionary<string, byte> _muted = new();

    public bool IsConfigured => true;

    public string CreateToken(string identity, string displayName, string roomName, TimeSpan ttl) =>
        $"fake.{identity}.{displayName}.{roomName}.{(int)ttl.TotalSeconds}";

    public Task<IReadOnlyList<CallParticipantSnapshot>> ListParticipantsAsync(
        string roomName,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<CallParticipantSnapshot>>(
            _participants.TryGetValue(roomName, out var participants) ? participants : Array.Empty<CallParticipantSnapshot>());
    }

    public Task MuteAudioTracksAsync(string roomName, string identity, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _muted[$"{roomName}:{identity}"] = 0;
        return Task.CompletedTask;
    }

    public Task RemoveParticipantAsync(string roomName, string identity, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _removed[$"{roomName}:{identity}"] = 0;
        return Task.CompletedTask;
    }

    public Task EndRoomAsync(string roomName, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _ended[roomName] = 0;
        return Task.CompletedTask;
    }

    public CallWebhookEvent VerifyWebhook(byte[] body, string authorization)
    {
        if (authorization != "test-webhook-signature")
            throw new CallWebhookVerificationException(new UnauthorizedAccessException());
        using var parsed = System.Text.Json.JsonDocument.Parse(body);
        var root = parsed.RootElement;
        return new CallWebhookEvent(
            root.GetProperty("event").GetString() ?? "",
            root.GetProperty("room_name").GetString(),
            root.TryGetProperty("identity", out var identity) ? identity.GetString() : null);
    }

    public void SetParticipants(string roomName, params CallParticipantSnapshot[] participants) =>
        _participants[roomName] = participants;

    public bool WasRemoved(string roomName, string identity) => _removed.ContainsKey($"{roomName}:{identity}");
    public bool WasEnded(string roomName) => _ended.ContainsKey(roomName);
    public bool WasMuted(string roomName, string identity) => _muted.ContainsKey($"{roomName}:{identity}");
}
