using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace ChatRoom.Api.Services;

// Phase 2: short-lived, single-use WebSocket tickets (30s TTL).
// A ticket is bound to user + token_version (+ optional kind/room/client binding)
// and carries the access token's expiry so a socket reauth can extend it.
public sealed record WsTicketInfo(
    long UserId,
    int TokenVersion,
    DateTime AccessExpiresAt,
    string? FamilyId,
    string Kind,
    string? RoomSlug,
    string? ClientId);

public interface IWsTicketService
{
    string Create(WsTicketInfo info);
    bool TryConsume(string ticket, string kind, out WsTicketInfo? info);
}

public sealed class WebSocketsOptions
{
    public bool AllowQueryToken { get; set; } = false;
    public int TicketTtlSeconds { get; set; } = 30;
}

public sealed class InMemoryWsTicketService : IWsTicketService
{
    private readonly ConcurrentDictionary<string, (WsTicketInfo Info, DateTime ExpiresAt)> _tickets = new();
    private readonly WebSocketsOptions _options;

    public InMemoryWsTicketService(WebSocketsOptions? options = null) =>
        _options = options ?? new WebSocketsOptions();

    public string Create(WsTicketInfo info)
    {
        Prune();
        var raw = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        _tickets[Hash(raw)] = (info, DateTime.UtcNow.AddSeconds(_options.TicketTtlSeconds));
        return raw;
    }

    public bool TryConsume(string ticket, string kind, out WsTicketInfo? info)
    {
        info = null;
        if (string.IsNullOrWhiteSpace(ticket)) return false;
        var key = Hash(ticket);
        if (!_tickets.TryGetValue(key, out var entry)) return false;
        if (entry.Info.Kind != kind) return false; // wrong socket kind: do not burn the ticket
        // A successful removal is the single-use claim; concurrent callers that
        // observed the entry above must not proceed after another caller wins.
        if (!_tickets.TryRemove(key, out var removed)) return false;
        entry = removed;
        if (entry.ExpiresAt <= DateTime.UtcNow) return false;
        info = entry.Info;
        return true;
    }

    private void Prune()
    {
        var now = DateTime.UtcNow;
        foreach (var kv in _tickets)
            if (kv.Value.ExpiresAt <= now)
                _tickets.TryRemove(kv.Key, out _);
    }

    private static string Hash(string ticket) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticket)));
}
