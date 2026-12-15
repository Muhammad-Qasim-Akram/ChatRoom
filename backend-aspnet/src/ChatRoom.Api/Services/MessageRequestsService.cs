using System.Globalization;
using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Dtos;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ChatRoom.Api.Services;

// Phase 3A: message requests between users who are not contacts yet.
// Silent-success cases (decline cooldown; blocks in Phase 3B) return the normal
// 201 DTO shape with id=0 and create nothing, so they are indistinguishable.
public interface IMessageRequestsService
{
    Task<MessageRequestDto> CreateAsync(long fromUserId, string toUsername, string? firstMessage, CancellationToken ct);
    Task<List<MessageRequestDto>> ListAsync(long userId, string? direction, CancellationToken ct);
    Task<RoomDto> AcceptAsync(long userId, long requestId, CancellationToken ct);
    Task<MessageRequestDto> DeclineAsync(long userId, long requestId, CancellationToken ct);
    Task<MessageRequestDto> CancelAsync(long userId, long requestId, CancellationToken ct);
}

public sealed class MessageRequestsService : IMessageRequestsService
{
    private readonly AppDbContext _db;
    private readonly IRoomsService _rooms;
    private readonly RequestsOptions _options;

    public MessageRequestsService(AppDbContext db, IRoomsService rooms, IOptions<RequestsOptions> options)
    {
        _db = db;
        _rooms = rooms;
        _options = options.Value;
    }

    public async Task<MessageRequestDto> CreateAsync(long fromUserId, string toUsername, string? firstMessage, CancellationToken ct)
    {
        var first = firstMessage?.Trim() ?? "";
        if (new StringInfo(first).LengthInTextElements > _options.FirstMessageMaxLength)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["first_message"] = new[] { $"ensure this field has no more than {_options.FirstMessageMaxLength} characters" },
            });

        var target = await _db.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.NormalizedUsername == toUsername.Trim().ToLowerInvariant(), ct);
        if (target is null)
            throw new ApiErrorException(StatusCodes.Status404NotFound, "user_not_found");
        if (target.Id == fromUserId)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "cannot_request_self");

        // Phase 3B: blocked pairs get the same silent success, creating nothing.
        if (await BlocksService.IsBlockedEitherWayAsync(_db, fromUserId, target.Id, ct))
            return await SilentDtoAsync(fromUserId, target.Username, first, ct);

        await ExpireStaleAsync(fromUserId, target.Id, ct);

        // Reverse pending request: point the sender at the incoming request.
        var reverse = await _db.MessageRequests.AsNoTracking().FirstOrDefaultAsync(r =>
            r.FromUserId == target.Id && r.ToUserId == fromUserId && r.Status == MessageRequestStatuses.Pending, ct);
        if (reverse is not null)
        {
            var ex = new ApiErrorException(StatusCodes.Status409Conflict, "incoming_request_exists");
            ex.Data["id"] = reverse.Id;
            ex.Data["from_username"] = target.Username;
            throw ex;
        }

        // Same-direction pending: idempotent, return it.
        var pending = await _db.MessageRequests.AsNoTracking().FirstOrDefaultAsync(r =>
            r.FromUserId == fromUserId && r.ToUserId == target.Id && r.Status == MessageRequestStatuses.Pending, ct);
        if (pending is not null)
            return Map(pending, await UsernameAsync(pending.FromUserId, ct), target.Username, await AvatarUrlAsync(pending.FromUserId, ct));

        // Declined within cooldown: silent success, create nothing.
        var cutoff = DateTime.UtcNow.AddDays(-_options.DeclineCooldownDays);
        var recentlyDeclined = await _db.MessageRequests.AsNoTracking().AnyAsync(r =>
            r.FromUserId == fromUserId && r.ToUserId == target.Id
            && r.Status == MessageRequestStatuses.Declined && r.RespondedAt != null && r.RespondedAt > cutoff, ct);
        if (recentlyDeclined)
            return await SilentDtoAsync(fromUserId, target.Username, first, ct);

        var dayStart = DateTime.UtcNow.Date;
        var sentToday = await _db.MessageRequests.CountAsync(r =>
            r.FromUserId == fromUserId && r.CreatedAt >= dayStart, ct);
        if (sentToday >= _options.MaxPerDay)
        {
            var retryAt = dayStart.AddDays(1);
            var retry = Math.Max(1, (int)Math.Ceiling((retryAt - DateTime.UtcNow).TotalSeconds));
            throw new ApiErrorException(StatusCodes.Status429TooManyRequests, "request_limit_reached", retry);
        }

        var now = DateTime.UtcNow;
        var request = new MessageRequest
        {
            FromUserId = fromUserId,
            ToUserId = target.Id,
            Status = MessageRequestStatuses.Pending,
            FirstMessage = first,
            CreatedAt = now,
            ExpiresAt = now.AddDays(_options.ExpiryDays),
        };
        _db.MessageRequests.Add(request);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Concurrent create won the partial-unique race; return the winner.
            _db.ChangeTracker.Clear();
            var winner = await _db.MessageRequests.AsNoTracking().FirstOrDefaultAsync(r =>
                r.FromUserId == fromUserId && r.ToUserId == target.Id && r.Status == MessageRequestStatuses.Pending, ct);
            if (winner is null) throw;
            return Map(winner, await UsernameAsync(winner.FromUserId, ct), target.Username, await AvatarUrlAsync(winner.FromUserId, ct));
        }

        // Phase 3C: notify the recipient (message_request is allowed even for
        // notify_mentions_only users).
        var fromUsername = await UsernameAsync(fromUserId, ct);
        _db.Notifications.Add(NotificationFactory.Create(
            target.Id, fromUserId, Notification.TypeMessageRequest,
            $"{fromUsername} sent you a message request", null,
            new { request_id = request.Id, from_username = fromUsername }));
        await _db.SaveChangesAsync(ct);

        return Map(request, fromUsername, target.Username, await AvatarUrlAsync(fromUserId, ct));
    }

    public async Task<List<MessageRequestDto>> ListAsync(long userId, string? direction, CancellationToken ct)
    {
        await ExpireStaleForUserAsync(userId, ct);

        var query = _db.MessageRequests.AsNoTracking()
            .Where(r => r.FromUserId == userId || r.ToUserId == userId);
        var dir = (direction ?? "all").ToLowerInvariant();
        if (dir == "incoming")
            query = query.Where(r => r.ToUserId == userId && r.Status == MessageRequestStatuses.Pending);
        else if (dir == "outgoing")
            query = query.Where(r => r.FromUserId == userId && r.Status == MessageRequestStatuses.Pending);

        var rows = await query.OrderByDescending(r => r.CreatedAt).Take(100).ToListAsync(ct);
        var names = await UsernamesAsync(rows.SelectMany(r => new[] { r.FromUserId, r.ToUserId }).Distinct(), ct);
        var avatars = await UserAvatarsAsync(rows.Select(r => r.FromUserId).Distinct(), ct);
        return rows.Select(r => Map(r,
            names.GetValueOrDefault(r.FromUserId, ""), names.GetValueOrDefault(r.ToUserId, ""),
            avatars.GetValueOrDefault(r.FromUserId, ""))).ToList();
    }

    public async Task<RoomDto> AcceptAsync(long userId, long requestId, CancellationToken ct)
    {
        var request = await _db.MessageRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null || request.ToUserId != userId)
            throw new ApiErrorException(StatusCodes.Status404NotFound, "request_not_found");

        ExpireIfStale(request);
        if (await _db.SaveChangesAsync(ct) >= 0 && request.Status == MessageRequestStatuses.Expired)
            throw new ApiErrorException(StatusCodes.Status409Conflict, "request_not_pending");

        if (request.Status == MessageRequestStatuses.Accepted)
            return await _rooms.CreateDirectBetweenAsync(userId, request.FromUserId, ct);

        if (request.Status != MessageRequestStatuses.Pending)
            throw new ApiErrorException(StatusCodes.Status409Conflict, "request_not_pending");

        request.Status = MessageRequestStatuses.Accepted;
        request.RespondedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        // Race-safe: CreateDirectAsync returns the existing room on pair_key conflict.
        var roomDto = await _rooms.CreateDirectBetweenAsync(userId, request.FromUserId, ct);

        // Phase 3C: notify the original sender that their request was accepted.
        var accepterName = await UsernameAsync(userId, ct);
        _db.Notifications.Add(NotificationFactory.Create(
            request.FromUserId, userId, Notification.TypeRequestAccepted,
            $"{accepterName} accepted your message request", roomDto.Id == 0 ? null : roomDto.Id,
            new { request_id = request.Id, room_slug = roomDto.Slug, from_username = accepterName }));
        await _db.SaveChangesAsync(ct);

        return roomDto;
    }

    public async Task<MessageRequestDto> DeclineAsync(long userId, long requestId, CancellationToken ct)
    {
        var request = await _db.MessageRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null || request.ToUserId != userId)
            throw new ApiErrorException(StatusCodes.Status404NotFound, "request_not_found");
        return await TransitionAsync(request, MessageRequestStatuses.Declined, ct);
    }

    public async Task<MessageRequestDto> CancelAsync(long userId, long requestId, CancellationToken ct)
    {
        var request = await _db.MessageRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null || request.FromUserId != userId)
            throw new ApiErrorException(StatusCodes.Status404NotFound, "request_not_found");
        return await TransitionAsync(request, MessageRequestStatuses.Cancelled, ct);
    }

    private async Task<MessageRequestDto> TransitionAsync(MessageRequest request, string targetStatus, CancellationToken ct)
    {
        ExpireIfStale(request);
        await _db.SaveChangesAsync(ct);

        if (request.Status != MessageRequestStatuses.Pending)
        {
            // Idempotent when already in the target state.
            if (request.Status == targetStatus)
                return Map(request, await UsernameAsync(request.FromUserId, ct), await UsernameAsync(request.ToUserId, ct), await AvatarUrlAsync(request.FromUserId, ct));
            throw new ApiErrorException(StatusCodes.Status409Conflict, "request_not_pending");
        }

        request.Status = targetStatus;
        request.RespondedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Map(request, await UsernameAsync(request.FromUserId, ct), await UsernameAsync(request.ToUserId, ct), await AvatarUrlAsync(request.FromUserId, ct));
    }

    private static bool ExpireIfStale(MessageRequest request)
    {
        if (request.Status == MessageRequestStatuses.Pending && request.ExpiresAt <= DateTime.UtcNow)
        {
            request.Status = MessageRequestStatuses.Expired;
            request.RespondedAt = DateTime.UtcNow;
            return true;
        }
        return false;
    }

    private async Task ExpireStaleAsync(long userA, long userB, CancellationToken ct)
    {
        var stale = await _db.MessageRequests
            .Where(r => ((r.FromUserId == userA && r.ToUserId == userB) || (r.FromUserId == userB && r.ToUserId == userA))
                && r.Status == MessageRequestStatuses.Pending && r.ExpiresAt <= DateTime.UtcNow)
            .ToListAsync(ct);
        foreach (var r in stale) ExpireIfStale(r);
        if (stale.Count > 0) await _db.SaveChangesAsync(ct);
    }

    private async Task ExpireStaleForUserAsync(long userId, CancellationToken ct)
    {
        var stale = await _db.MessageRequests
            .Where(r => (r.FromUserId == userId || r.ToUserId == userId)
                && r.Status == MessageRequestStatuses.Pending && r.ExpiresAt <= DateTime.UtcNow)
            .ToListAsync(ct);
        foreach (var r in stale) ExpireIfStale(r);
        if (stale.Count > 0) await _db.SaveChangesAsync(ct);
    }

    private async Task<string> UsernameAsync(long userId, CancellationToken ct) =>
        await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.Username).FirstOrDefaultAsync(ct) ?? "";

    private async Task<Dictionary<long, string>> UsernamesAsync(IEnumerable<long> ids, CancellationToken ct)
    {
        var list = ids.ToList();
        return (await _db.Users.AsNoTracking()
            .Where(u => list.Contains(u.Id))
            .Select(u => new { u.Id, u.Username })
            .ToListAsync(ct)).ToDictionary(u => u.Id, u => u.Username);
    }

    private static string AvatarUrlOf(long? avatarFileId, string? profileUrl) =>
        avatarFileId is not null ? $"/api/files/avatars/{avatarFileId.Value}" : profileUrl ?? "";

    private async Task<string> AvatarUrlAsync(long userId, CancellationToken ct)
    {
        var row = await _db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.AvatarFileId, ProfileUrl = u.Profile != null ? u.Profile.AvatarUrl : null })
            .FirstOrDefaultAsync(ct);
        return row is null ? "" : AvatarUrlOf(row.AvatarFileId, row.ProfileUrl);
    }

    private async Task<Dictionary<long, string>> UserAvatarsAsync(IEnumerable<long> ids, CancellationToken ct)
    {
        var list = ids.ToList();
        var rows = await _db.Users.AsNoTracking()
            .Where(u => list.Contains(u.Id))
            .Select(u => new { u.Id, u.AvatarFileId, ProfileUrl = u.Profile != null ? u.Profile.AvatarUrl : null })
            .ToListAsync(ct);
        return rows.ToDictionary(u => u.Id, u => AvatarUrlOf(u.AvatarFileId, u.ProfileUrl));
    }

    private async Task<MessageRequestDto> SilentDtoAsync(long fromUserId, string toUsername, string first, CancellationToken ct)
    {
        return new MessageRequestDto
        {
            Id = 0,
            FromUsername = await UsernameAsync(fromUserId, ct),
            FromAvatarUrl = await AvatarUrlAsync(fromUserId, ct),
            ToUsername = toUsername,
            Status = MessageRequestStatuses.Pending,
            FirstMessage = first,
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddDays(_options.ExpiryDays),
        };
    }

    private static MessageRequestDto Map(MessageRequest r, string fromUsername, string toUsername, string fromAvatarUrl = "") => new()
    {
        Id = r.Id,
        FromUsername = fromUsername,
        FromAvatarUrl = fromAvatarUrl,
        ToUsername = toUsername,
        Status = r.Status,
        FirstMessage = r.FirstMessage,
        CreatedAt = r.CreatedAt,
        ExpiresAt = r.ExpiresAt,
        RespondedAt = r.RespondedAt,
    };
}
