using System.Collections.Concurrent;
using System.Text.Json;
using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Dtos;
using ChatRoom.Api.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ChatRoom.Api.Services;

public interface ICallsService
{
    Task<CallDto> StartAsync(long userId, StartCallRequest request, CancellationToken ct);
    Task<CallDto> InviteAsync(long userId, Guid callId, IReadOnlyCollection<long> userIds, CancellationToken ct);
    Task<CallDto> AnswerAsync(long userId, Guid callId, string clientId, CancellationToken ct);
    Task DeclineAsync(long userId, Guid callId, CancellationToken ct);
    Task<CallTokenDto> GetTokenAsync(long userId, Guid callId, CancellationToken ct);
    Task EndAsync(long userId, Guid callId, bool forAll, CancellationToken ct);
    Task MuteAsync(long userId, Guid callId, long participantUserId, CancellationToken ct);
    Task RemoveAsync(long userId, Guid callId, long participantUserId, CancellationToken ct);
    Task ReceiveWebhookAsync(CallWebhookEvent webhookEvent, CancellationToken ct);
    Task ReconcileAsync(CancellationToken ct);
}

public interface ICallInviteRateLimiter
{
    bool TryAcquire(long userId, int limit, DateTime now);
}

public sealed class InMemoryCallInviteRateLimiter : ICallInviteRateLimiter
{
    private readonly ConcurrentDictionary<long, Queue<DateTime>> _actions = new();

    public bool TryAcquire(long userId, int limit, DateTime now)
    {
        var actions = _actions.GetOrAdd(userId, _ => new Queue<DateTime>());
        lock (actions)
        {
            while (actions.Count > 0 && now - actions.Peek() >= TimeSpan.FromMinutes(1))
                actions.Dequeue();
            if (actions.Count >= limit)
                return false;
            actions.Enqueue(now);
            return true;
        }
    }
}

public sealed class CallsService : ICallsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new UtcDateTimeJsonConverter() },
    };

    private readonly AppDbContext _db;
    private readonly IRoomAccessService _roomAccess;
    private readonly IRoomConnectionManager _roomConnections;
    private readonly IUserConnectionManager _userConnections;
    private readonly ICallProvider _provider;
    private readonly CallsOptions _options;
    private readonly LiveKitOptions _liveKitOptions;
    private readonly ILogger<CallsService> _logger;
    private readonly ICallInviteRateLimiter _inviteRateLimiter;

    public CallsService(
        AppDbContext db,
        IRoomAccessService roomAccess,
        IRoomConnectionManager roomConnections,
        IUserConnectionManager userConnections,
        ICallProvider provider,
        ICallInviteRateLimiter inviteRateLimiter,
        IOptions<CallsOptions> options,
        IOptions<LiveKitOptions> liveKitOptions,
        ILogger<CallsService> logger)
    {
        _db = db;
        _roomAccess = roomAccess;
        _roomConnections = roomConnections;
        _userConnections = userConnections;
        _provider = provider;
        _inviteRateLimiter = inviteRateLimiter;
        _options = options.Value;
        _liveKitOptions = liveKitOptions.Value;
        _logger = logger;
    }

    public async Task<CallDto> StartAsync(long userId, StartCallRequest request, CancellationToken ct)
    {
        EnsureProviderConfigured();
        if (request.Type is not ("audio" or "video"))
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "type must be audio or video");
        if (!TakeInviteAction(userId))
            throw new ApiErrorException(StatusCodes.Status429TooManyRequests, "Call invite rate limit exceeded", 60);

        var room = await _roomAccess.GetAccessibleRoomBySlugAsync(userId, request.RoomSlug, ct);
        if (room is null)
            throw new ApiErrorException(StatusCodes.Status404NotFound, "Room not found");
        if (room.RoomType == RoomTypes.Public && !_options.EnablePublicRooms)
            throw new ApiErrorException(StatusCodes.Status403Forbidden, "Calls are disabled in public rooms");

        var existingInRoom = await _db.Calls
            .Include(call => call.Room)
            .Include(call => call.Participants)
            .FirstOrDefaultAsync(call =>
                call.RoomId == room.Id &&
                (call.Status == CallStatuses.Ringing || call.Status == CallStatuses.Active), ct);
        if (existingInRoom is not null)
        {
            if (room.RoomType == RoomTypes.Direct &&
                existingInRoom.Participants.Any(participant => participant.UserId == userId))
                return MapCall(existingInRoom);
            throw new ApiErrorException(StatusCodes.Status409Conflict, "A call is already in progress in this room");
        }

        if (await HasActiveCallAsync(userId, null, ct))
            throw new ApiErrorException(StatusCodes.Status409Conflict, "You are already in another call");
        await EnsureUsageAllowedAsync(userId, ct);

        var roomMembers = await _db.Rooms.AsNoTracking()
            .Where(candidate => candidate.Id == room.Id)
            .SelectMany(candidate => candidate.RoomMembers)
            .Select(member => new { Id = member.UserId, Username = member.User.Username })
            .ToListAsync(ct);
        var caller = roomMembers.FirstOrDefault(member => member.Id == userId);
        if (caller is null)
            throw new ApiErrorException(StatusCodes.Status404NotFound, "Room not found");

        // Phase 3B: members blocked with the caller are never rung; they get a
        // Busy participant (neutral "unavailable" to the caller, nothing to them).
        var blockedWithCaller = await BlocksService.BlockedWithAsync(_db, userId, ct);

        var onlineMembers = roomMembers
            .Where(member => member.Id != userId && _userConnections.IsConnected(member.Id))
            .ToArray();
        var ringedUserIds = onlineMembers
            .Where(member => !blockedWithCaller.Contains(member.Id))
            .Take(Math.Max(0, _options.MaxRingRecipients))
            .Select(member => member.Id)
            .ToHashSet();
        var now = DateTime.UtcNow;
        _db.Rooms.Attach(room);
        var call = new Call
        {
            Id = Guid.NewGuid(),
            RoomId = room.Id,
            Room = room,
            Type = request.Type,
            Status = CallStatuses.Ringing,
            StartedBy = userId,
            StartedAt = now,
            Participants =
            {
                new CallParticipant
                {
                    UserId = userId,
                    Status = CallParticipantStatuses.Joined,
                    InvitedAt = now,
                },
            },
        };

        foreach (var member in roomMembers.Where(member => member.Id != userId))
        {
            var busy = blockedWithCaller.Contains(member.Id)
                || await HasActiveCallAsync(member.Id, null, ct);
            call.Participants.Add(new CallParticipant
            {
                UserId = member.Id,
                Status = busy
                    ? CallParticipantStatuses.Busy
                    : ringedUserIds.Contains(member.Id)
                        ? CallParticipantStatuses.Ringing
                        : CallParticipantStatuses.Waiting,
                InvitedAt = now,
            });
        }

        var ringTargets = call.Participants
            .Where(participant => participant.Status == CallParticipantStatuses.Ringing)
            .Select(participant => roomMembers.First(member => member.Id == participant.UserId))
            .ToArray();
        var busyDirectTarget = room.RoomType == RoomTypes.Direct &&
            call.Participants.Any(participant => participant.Status == CallParticipantStatuses.Busy);
        if (busyDirectTarget)
        {
            foreach (var participant in call.Participants.Where(p => p.Status == CallParticipantStatuses.Ringing))
                participant.Status = CallParticipantStatuses.Busy;
        }

        _db.Calls.Add(call);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            _db.ChangeTracker.Clear();
            var concurrentCall = await _db.Calls
                .Include(candidate => candidate.Room)
                .Include(candidate => candidate.Participants)
                .FirstOrDefaultAsync(candidate =>
                    candidate.RoomId == room.Id &&
                    (candidate.Status == CallStatuses.Ringing || candidate.Status == CallStatuses.Active), ct);
            if (room.RoomType == RoomTypes.Direct && concurrentCall is not null)
                return MapCall(concurrentCall);

            if (await HasActiveCallAsync(userId, null, ct))
                throw new ApiErrorException(StatusCodes.Status409Conflict, "You are already in another call");

            var concurrentlyBusyMembers = new HashSet<long>();
            foreach (var member in roomMembers.Where(member => member.Id != userId))
            {
                if (await HasActiveCallAsync(member.Id, null, ct))
                    concurrentlyBusyMembers.Add(member.Id);
            }
            if (concurrentlyBusyMembers.Count == 0)
                throw;

            foreach (var participant in call.Participants)
            {
                if (concurrentlyBusyMembers.Contains(participant.UserId))
                    participant.Status = CallParticipantStatuses.Busy;
            }
            busyDirectTarget = room.RoomType == RoomTypes.Direct &&
                call.Participants.Any(participant => participant.Status == CallParticipantStatuses.Busy);
            ringTargets = call.Participants
                .Where(participant => participant.Status == CallParticipantStatuses.Ringing)
                .Select(participant => roomMembers.First(member => member.Id == participant.UserId))
                .ToArray();

            _db.Rooms.Attach(room);
            _db.Calls.Add(call);
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                _db.ChangeTracker.Clear();
                if (await HasActiveCallAsync(userId, null, ct))
                    throw new ApiErrorException(StatusCodes.Status409Conflict, "You are already in another call");
                throw;
            }
        }

        if (!busyDirectTarget)
        {
            var ringing = new
            {
                type = "call_ringing",
                call_id = call.Id.ToString(),
                room_slug = room.Slug,
                call_type = call.Type,
                caller_id = userId,
                caller_username = caller.Username,
                expires_at = now.AddSeconds(_options.RingTimeoutSeconds),
            };
            await _userConnections.SendToUsersAsync(ringTargets.Select(member => member.Id),
                JsonSerializer.Serialize(ringing, JsonOptions), ct);

            var waitingOnline = onlineMembers
                .Where(member => !ringedUserIds.Contains(member.Id) && !blockedWithCaller.Contains(member.Id))
                .Select(member => member.Id)
                .ToArray();
            if (room.RoomType == RoomTypes.Private && waitingOnline.Length > 0)
            {
                var inProgress = new
                {
                    type = "call_in_progress",
                    call_id = call.Id.ToString(),
                    room_slug = room.Slug,
                    call_type = call.Type,
                    participant_count = 1,
                };
                await _userConnections.SendToUsersAsync(waitingOnline,
                    JsonSerializer.Serialize(inProgress, JsonOptions), ct);
            }
        }
        else
        {
            await FinishCallAsync(call, CallStatuses.Busy, "busy", ct);
        }

        return await GetCallDtoAsync(call.Id, ct);
    }

    public async Task<CallDto> InviteAsync(
        long userId,
        Guid callId,
        IReadOnlyCollection<long> userIds,
        CancellationToken ct)
    {
        if (!TakeInviteAction(userId))
            throw new ApiErrorException(StatusCodes.Status429TooManyRequests, "Call invite rate limit exceeded", 60);

        var call = await GetCallAsync(callId, ct);
        EnsureHost(call, userId);
        if (call.Status is not (CallStatuses.Ringing or CallStatuses.Active))
            throw new ApiErrorException(StatusCodes.Status409Conflict, "Call has ended");
        EnsureRoomCallsEnabled(call);
        if (userIds.Count == 0)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "At least one user is required");

        var members = await _db.Rooms.AsNoTracking()
            .Where(room => room.Id == call.RoomId)
            .SelectMany(room => room.RoomMembers)
            .Where(user => userIds.Contains(user.UserId))
            .Select(user => new { Id = user.UserId, Username = user.User.Username })
            .ToListAsync(ct);
        if (members.Count != userIds.Distinct().Count())
            throw new ApiErrorException(StatusCodes.Status404NotFound, "One or more users are not room members");

        var currentCount = call.Participants.Count(participant =>
            participant.Status == CallParticipantStatuses.Joined ||
            participant.Status == CallParticipantStatuses.Ringing);
        var onlineRingingCount = await CountOnlineRingingAsync(callId, ct);
        var availableSlots = Math.Max(0, _options.MaxParticipants - currentCount);
        var ringTargets = new List<long>();
        var waitingTargets = new List<long>();
        // Phase 3B: a member blocked with the host is never rung.
        var blockedWithHost = await BlocksService.BlockedWithAsync(_db, userId, ct);
        foreach (var member in members)
        {
            if (member.Id == userId)
                continue;
            if (blockedWithHost.Contains(member.Id))
            {
                await UpsertParticipantAsync(callId, member.Id, CallParticipantStatuses.Busy, ct);
                continue;
            }
            var existing = call.Participants.FirstOrDefault(participant => participant.UserId == member.Id);
            if (existing?.Status is CallParticipantStatuses.Joined or CallParticipantStatuses.Ringing)
                continue;
            if (await HasActiveCallAsync(member.Id, callId, ct))
            {
                await UpsertParticipantAsync(callId, member.Id, CallParticipantStatuses.Busy, ct);
                continue;
            }

            if (_userConnections.IsConnected(member.Id) &&
                availableSlots > 0 &&
                onlineRingingCount < _options.MaxRingRecipients)
            {
                await UpsertParticipantAsync(callId, member.Id, CallParticipantStatuses.Ringing, ct);
                ringTargets.Add(member.Id);
                onlineRingingCount++;
                availableSlots--;
            }
            else
            {
                await UpsertParticipantAsync(callId, member.Id, CallParticipantStatuses.Waiting, ct);
                if (_userConnections.IsConnected(member.Id))
                    waitingTargets.Add(member.Id);
            }
        }

        if (ringTargets.Count > 0)
        {
            var starter = await _db.Users.AsNoTracking()
                .Where(user => user.Id == call.StartedBy)
                .Select(user => user.Username)
                .FirstAsync(ct);
            var ringing = new
            {
                type = "call_ringing",
                call_id = call.Id.ToString(),
                room_slug = call.Room.Slug,
                call_type = call.Type,
                caller_id = call.StartedBy,
                caller_username = starter,
                expires_at = DateTime.UtcNow.AddSeconds(_options.RingTimeoutSeconds),
            };
            await _userConnections.SendToUsersAsync(ringTargets,
                JsonSerializer.Serialize(ringing, JsonOptions), ct);
        }

        if (waitingTargets.Count > 0)
        {
            var inProgress = new
            {
                type = "call_in_progress",
                call_id = call.Id.ToString(),
                room_slug = call.Room.Slug,
                call_type = call.Type,
                participant_count = call.Participants.Count(
                    participant => participant.Status == CallParticipantStatuses.Joined),
            };
            await _userConnections.SendToUsersAsync(waitingTargets,
                JsonSerializer.Serialize(inProgress, JsonOptions), ct);
        }

        return await GetCallDtoAsync(callId, ct);
    }

    public async Task<CallDto> AnswerAsync(long userId, Guid callId, string clientId, CancellationToken ct)
    {
        EnsureProviderConfigured();
        var call = await GetCallAsync(callId, ct);
        if (call.Status is not (CallStatuses.Ringing or CallStatuses.Active))
            throw new ApiErrorException(StatusCodes.Status409Conflict, "Call has ended");
        EnsureRoomCallsEnabled(call);
        if (!await _roomAccess.CanAccessAsync(userId, call.RoomId, ct))
            throw new ApiErrorException(StatusCodes.Status404NotFound, "Call not found");
        if (await HasActiveCallAsync(userId, callId, ct))
            throw new ApiErrorException(StatusCodes.Status409Conflict, "You are already in another call");
        await EnsureUsageAllowedAsync(userId, ct);

        var participant = call.Participants.FirstOrDefault(candidate => candidate.UserId == userId);
        if (participant?.Status == CallParticipantStatuses.Removed)
            throw new ApiErrorException(StatusCodes.Status403Forbidden, "You were removed from this call");
        if (participant is not null &&
            participant.Status is not (CallParticipantStatuses.Ringing or CallParticipantStatuses.Waiting or CallParticipantStatuses.Joined))
            throw new ApiErrorException(StatusCodes.Status409Conflict, "You cannot join this call");
        if (participant is null)
        {
            participant = new CallParticipant
            {
                CallId = callId,
                UserId = userId,
                Status = CallParticipantStatuses.Waiting,
                InvitedAt = DateTime.UtcNow,
            };
            _db.CallParticipants.Add(participant);
            call.Participants.Add(participant);
        }

        var currentParticipants = call.Participants.Count(candidate =>
            candidate.Status == CallParticipantStatuses.Joined &&
            candidate.UserId != userId);
        if (participant.Status != CallParticipantStatuses.Joined &&
            currentParticipants >= _options.MaxParticipants)
            throw new ApiErrorException(StatusCodes.Status409Conflict, "Call has reached its participant limit");

        if (participant.Status != CallParticipantStatuses.Joined)
        {
            participant.Status = CallParticipantStatuses.Joined;
            participant.AnsweredAt = DateTime.UtcNow;
        }
        if (call.AnsweredAt is null)
            call.AnsweredAt = DateTime.UtcNow;
        call.Status = CallStatuses.Active;
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            if (await HasActiveCallAsync(userId, callId, ct))
                throw new ApiErrorException(StatusCodes.Status409Conflict, "You are already in another call");
            throw;
        }

        var elsewhere = new
        {
            type = "call_answered_elsewhere",
            call_id = call.Id.ToString(),
            answered_by_user_id = userId,
        };
        await _userConnections.SendToUserExceptAsync(userId, clientId,
            JsonSerializer.Serialize(elsewhere, JsonOptions), ct);
        return MapCall(call);
    }

    public async Task DeclineAsync(long userId, Guid callId, CancellationToken ct)
    {
        var call = await GetCallAsync(callId, ct);
        if (call.Status != CallStatuses.Ringing)
            throw new ApiErrorException(StatusCodes.Status409Conflict, "Call is no longer ringing");
        var participant = call.Participants.FirstOrDefault(candidate => candidate.UserId == userId);
        if (participant is null ||
            participant.Status is not (CallParticipantStatuses.Ringing or CallParticipantStatuses.Waiting))
            throw new ApiErrorException(StatusCodes.Status404NotFound, "Call not found");
        participant.Status = CallParticipantStatuses.Declined;
        await _db.SaveChangesAsync(ct);

        var remaining = await _db.CallParticipants.AnyAsync(candidate =>
            candidate.CallId == callId &&
            candidate.UserId != call.StartedBy &&
            (candidate.Status == CallParticipantStatuses.Ringing ||
             candidate.Status == CallParticipantStatuses.Waiting), ct);
        if (!remaining)
            await FinishCallAsync(call, CallStatuses.Declined, "declined", ct);
    }

    public async Task<CallTokenDto> GetTokenAsync(long userId, Guid callId, CancellationToken ct)
    {
        var call = await GetCallAsync(callId, ct);
        if (call.Status is not (CallStatuses.Ringing or CallStatuses.Active))
            throw new ApiErrorException(StatusCodes.Status409Conflict, "Call has ended");
        EnsureRoomCallsEnabled(call);
        if (!await _roomAccess.CanAccessAsync(userId, call.RoomId, ct))
            throw new ApiErrorException(StatusCodes.Status404NotFound, "Call not found");
        var participant = call.Participants.FirstOrDefault(candidate => candidate.UserId == userId);
        if (participant is null || participant.Status == CallParticipantStatuses.Removed)
            throw new ApiErrorException(StatusCodes.Status403Forbidden, "You are not allowed to join this call");
        if (participant.Status != CallParticipantStatuses.Joined)
            throw new ApiErrorException(StatusCodes.Status409Conflict, "Answer the call before requesting a token");
        await EnsureUsageAllowedAsync(userId, ct);

        var user = await _db.Users.AsNoTracking().FirstAsync(candidate => candidate.Id == userId, ct);
        var ttl = TimeSpan.FromMinutes(_options.TokenTtlMinutes);
        var token = _provider.CreateToken(user.Id.ToString(), user.Username, call.Id.ToString(), ttl);
        return new CallTokenDto
        {
            Call = MapCall(call),
            Token = token,
            ServerUrl = _liveKitOptions.Url,
            ExpiresAt = DateTime.UtcNow.Add(ttl),
        };
    }

    public async Task EndAsync(long userId, Guid callId, bool forAll, CancellationToken ct)
    {
        var call = await GetCallAsync(callId, ct);
        if (forAll)
        {
            EnsureHost(call, userId);
            await _provider.EndRoomAsync(call.Id.ToString(), ct);
            await FinishCallAsync(call, CallStatuses.Ended, "host_ended", ct);
            return;
        }

        var participant = call.Participants.FirstOrDefault(candidate => candidate.UserId == userId);
        if (participant is null || participant.Status != CallParticipantStatuses.Joined)
            throw new ApiErrorException(StatusCodes.Status404NotFound, "Call not found");
        if (call.Status == CallStatuses.Ringing && call.StartedBy == userId)
        {
            await FinishCallAsync(call, CallStatuses.Cancelled, "caller_cancelled", ct);
            return;
        }
        await SettleParticipantAsync(participant, CallParticipantStatuses.Left, ct);
        await _db.SaveChangesAsync(ct);
    }

    public async Task MuteAsync(long userId, Guid callId, long participantUserId, CancellationToken ct)
    {
        var call = await GetCallAsync(callId, ct);
        EnsureHost(call, userId);
        if (!call.Participants.Any(participant =>
                participant.UserId == participantUserId &&
                participant.Status == CallParticipantStatuses.Joined))
            throw new ApiErrorException(StatusCodes.Status404NotFound, "Participant not found");
        await _provider.MuteAudioTracksAsync(call.Id.ToString(), participantUserId.ToString(), ct);
    }

    public async Task RemoveAsync(long userId, Guid callId, long participantUserId, CancellationToken ct)
    {
        var call = await GetCallAsync(callId, ct);
        EnsureHost(call, userId);
        if (participantUserId == userId)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "Use end call to leave");
        var participant = call.Participants.FirstOrDefault(candidate => candidate.UserId == participantUserId);
        if (participant is null || participant.Status != CallParticipantStatuses.Joined)
            throw new ApiErrorException(StatusCodes.Status404NotFound, "Participant not found");

        await _provider.RemoveParticipantAsync(call.Id.ToString(), participantUserId.ToString(), ct);
        await SettleParticipantAsync(participant, CallParticipantStatuses.Removed, ct);
        participant.RemovedAt = DateTime.UtcNow;
        participant.RemovedBy = userId;
        await _db.SaveChangesAsync(ct);
    }

    public async Task ReceiveWebhookAsync(CallWebhookEvent webhookEvent, CancellationToken ct)
    {
        if (!Guid.TryParse(webhookEvent.RoomName, out var callId))
            return;

        var call = await _db.Calls
            .Include(candidate => candidate.Participants)
            .FirstOrDefaultAsync(candidate => candidate.Id == callId, ct);
        if (call is null || string.IsNullOrWhiteSpace(webhookEvent.ParticipantIdentity) ||
            !long.TryParse(webhookEvent.ParticipantIdentity, out var userId))
            return;

        var participant = call.Participants.FirstOrDefault(candidate => candidate.UserId == userId);
        if (participant is null)
        {
            _logger.LogWarning("LiveKit reported an unrecognized user {UserId} in call {CallId}", userId, callId);
            await _provider.RemoveParticipantAsync(callId.ToString(), webhookEvent.ParticipantIdentity, ct);
            return;
        }

        if (webhookEvent.Event == "participant_joined")
        {
            if (participant.Status == CallParticipantStatuses.Removed)
            {
                await _provider.RemoveParticipantAsync(callId.ToString(), webhookEvent.ParticipantIdentity, ct);
                return;
            }

            if (participant.ConnectedAt is null)
            {
                participant.ConnectedAt = DateTime.UtcNow;
                participant.Status = CallParticipantStatuses.Joined;
                if (call.AnsweredAt is null && userId != call.StartedBy)
                    call.AnsweredAt = DateTime.UtcNow;
                if (userId != call.StartedBy)
                    call.Status = CallStatuses.Active;
                await _db.SaveChangesAsync(ct);
            }
        }
        else if (webhookEvent.Event == "participant_left" && participant.ConnectedAt is not null)
        {
            var nextStatus = participant.Status == CallParticipantStatuses.Removed
                ? CallParticipantStatuses.Removed
                : CallParticipantStatuses.Left;
            await SettleParticipantAsync(participant, nextStatus, ct);
            await _db.SaveChangesAsync(ct);
        }
    }

    public async Task ReconcileAsync(CancellationToken ct)
    {
        var calls = await _db.Calls
            .Include(call => call.Room)
            .Include(call => call.Participants)
            .Where(call => call.Status == CallStatuses.Ringing || call.Status == CallStatuses.Active)
            .ToListAsync(ct);

        foreach (var call in calls)
        {
            var now = DateTime.UtcNow;
            if (call.Status == CallStatuses.Ringing &&
                now - call.StartedAt >= TimeSpan.FromSeconds(_options.RingTimeoutSeconds))
            {
                await FinishCallAsync(call, CallStatuses.Missed, "ring_timeout", ct);
                continue;
            }

            var durationFrom = call.AnsweredAt ?? call.StartedAt;
            if (call.Status == CallStatuses.Active &&
                now - durationFrom >= TimeSpan.FromMinutes(_options.MaxDurationMinutes))
            {
                await _provider.EndRoomAsync(call.Id.ToString(), ct);
                await FinishCallAsync(call, CallStatuses.Ended, "duration_limit", ct);
                continue;
            }

            if (call.Status == CallStatuses.Active &&
                call.WarningSentAt is null &&
                now - durationFrom >= TimeSpan.FromMinutes(_options.WarningAtMinutes))
            {
                call.WarningSentAt = now;
                await _db.SaveChangesAsync(ct);
                var warning = new
                {
                    type = "call_warning",
                    call_id = call.Id.ToString(),
                    warning = "duration_limit_5_minutes",
                };
                await _userConnections.SendToUsersAsync(
                    call.Participants.Select(participant => participant.UserId),
                    JsonSerializer.Serialize(warning, JsonOptions), ct);
            }

            if (call.Status != CallStatuses.Active)
                continue;

            IReadOnlyList<CallParticipantSnapshot> liveParticipants;
            try
            {
                liveParticipants = await _provider.ListParticipantsAsync(call.Id.ToString(), ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogWarning(exception, "Could not reconcile LiveKit room for call {CallId}", call.Id);
                continue;
            }

            var liveIdentities = liveParticipants
                .Select(participant => long.TryParse(participant.Identity, out var id) ? id : (long?)null)
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .ToHashSet();

            foreach (var participant in call.Participants)
            {
                if (participant.Status == CallParticipantStatuses.Removed)
                {
                    if (liveIdentities.Contains(participant.UserId))
                        await _provider.RemoveParticipantAsync(call.Id.ToString(), participant.UserId.ToString(), ct);
                    continue;
                }

                if (liveIdentities.Contains(participant.UserId) && participant.ConnectedAt is null)
                {
                    participant.ConnectedAt = now;
                    participant.Status = CallParticipantStatuses.Joined;
                }
                else if (!liveIdentities.Contains(participant.UserId) && participant.ConnectedAt is not null)
                {
                    await SettleParticipantAsync(participant, CallParticipantStatuses.Left, ct);
                }
            }
            await _db.SaveChangesAsync(ct);

            if (liveParticipants.Count == 0 &&
                now - (call.AnsweredAt ?? call.StartedAt) >= TimeSpan.FromSeconds(_options.RingTimeoutSeconds))
                await FinishCallAsync(call, CallStatuses.Ended, "empty_room", ct);
        }
    }

    private async Task FinishCallAsync(Call call, string status, string reason, CancellationToken ct)
    {
        if (call.Status is not (CallStatuses.Ringing or CallStatuses.Active))
            return;

        var now = DateTime.UtcNow;
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var claimed = await _db.Calls
            .Where(candidate => candidate.Id == call.Id &&
                                (candidate.Status == CallStatuses.Ringing ||
                                 candidate.Status == CallStatuses.Active))
            .ExecuteUpdateAsync(update => update
                .SetProperty(candidate => candidate.Status, status)
                .SetProperty(candidate => candidate.EndReason, reason)
                .SetProperty(candidate => candidate.EndedAt, now), ct);
        if (claimed == 0)
        {
            await transaction.RollbackAsync(ct);
            return;
        }

        call.Status = status;
        call.EndReason = reason;
        call.EndedAt = now;
        // Phase 3C: participants still ringing/waiting never answered.
        var missedRecipientIds = call.Participants
            .Where(p => p.UserId != call.StartedBy
                && p.Status is CallParticipantStatuses.Ringing or CallParticipantStatuses.Waiting)
            .Select(p => p.UserId).ToList();
        foreach (var participant in call.Participants)
        {
            var terminalParticipantStatus = participant.Status switch
            {
                CallParticipantStatuses.Removed => CallParticipantStatuses.Removed,
                CallParticipantStatuses.Busy => CallParticipantStatuses.Busy,
                CallParticipantStatuses.Declined => CallParticipantStatuses.Declined,
                _ => status switch
                {
                    CallStatuses.Missed => CallParticipantStatuses.Missed,
                    CallStatuses.Declined => CallParticipantStatuses.Declined,
                    CallStatuses.Busy => CallParticipantStatuses.Busy,
                    CallStatuses.Cancelled => CallParticipantStatuses.Cancelled,
                    _ => CallParticipantStatuses.Left,
                },
            };
            await SettleParticipantAsync(participant, terminalParticipantStatus, ct);
        }

        var elapsed = Math.Max(0, (int)Math.Round((now - (call.AnsweredAt ?? call.StartedAt)).TotalMinutes));
        var content = status == CallStatuses.Missed
            ? $"Missed {CallKindName(call.Type).ToLowerInvariant()} call"
            : status == CallStatuses.Declined
                ? $"{CallKindName(call.Type)} call declined"
                : status == CallStatuses.Busy
                    ? $"{CallKindName(call.Type)} call, busy"
                    : $"{CallKindName(call.Type)} call, {elapsed} min";
        var starterName = await _db.Users.AsNoTracking()
            .Where(user => user.Id == call.StartedBy)
            .Select(user => user.Username)
            .FirstOrDefaultAsync(ct) ?? "Call";
        var log = new Message
        {
            RoomId = call.RoomId,
            SenderId = call.StartedBy,
            Content = content,
            Timestamp = now,
            MessageType = "call_log",
            CallId = call.Id,
        };
        _db.Messages.Add(log);
        await _db.SaveChangesAsync(ct);

        // Step 3: call-log messages also advance the room's last-message pointer
        // (and the starter's read pointer), so previews show kind "call_log".
        var trackedRoom = await _db.Rooms.FirstOrDefaultAsync(r => r.Id == call.RoomId, ct);
        if (trackedRoom is not null)
        {
            trackedRoom.LastMessageId = log.Id;
            trackedRoom.LastMessageAt = log.Timestamp;
        }
        var starterMember = await _db.RoomMembers.FirstOrDefaultAsync(m => m.RoomId == call.RoomId && m.UserId == call.StartedBy, ct);
        if (starterMember is not null)
            starterMember.LastReadMessageId = log.Id;
        await _db.SaveChangesAsync(ct);

        // Phase 3C: missed-call notifications for everyone who never answered
        // (blocked pairs excluded; muted rooms still notify for missed calls).
        if (status == CallStatuses.Missed && missedRecipientIds.Count > 0)
        {
            var blockedWithCaller = await BlocksService.BlockedWithAsync(_db, call.StartedBy, ct);
            foreach (var recipientId in missedRecipientIds)
            {
                if (blockedWithCaller.Contains(recipientId)) continue;
                _db.Notifications.Add(NotificationFactory.Create(
                    recipientId, call.StartedBy, Notification.TypeMissedCall,
                    $"{starterName} missed call", call.RoomId,
                    new { call_id = call.Id.ToString(), room_slug = call.Room.Slug, caller_username = starterName }));
            }
            await _db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);

        var ended = new
        {
            type = "call_ended",
            call_id = call.Id.ToString(),
            room_slug = call.Room.Slug,
            status,
            end_reason = reason,
        };
        await _userConnections.SendToUsersAsync(
            call.Participants.Select(participant => participant.UserId),
            JsonSerializer.Serialize(ended, JsonOptions), ct);

        var roomFrame = new
        {
            type = "message",
            message_id = log.Id,
            message = log.Content,
            username = starterName,
            timestamp = log.Timestamp.ToString("yyyy-MM-dd HH:mm:ss+00:00"),
            client_message_id = (string?)null,
            attachments = Array.Empty<object>(),
            message_type = log.MessageType,
            call_id = call.Id.ToString(),
        };
        await _roomConnections.BroadcastAsync(
            $"chat_{call.Room.Slug}",
            JsonSerializer.Serialize(roomFrame, JsonOptions),
            ct);
    }

    private async Task SettleParticipantAsync(
        CallParticipant participant,
        string nextStatus,
        CancellationToken ct)
    {
        var connectedAt = participant.ConnectedAt;
        var now = DateTime.UtcNow;
        participant.Status = nextStatus;
        participant.DisconnectedAt = now;
        participant.ConnectedAt = null;
        if (connectedAt is null)
            return;

        var seconds = Math.Max(0, (long)(now - connectedAt.Value).TotalSeconds);
        var ownsTransaction = _db.Database.CurrentTransaction is null;
        await using var transaction = ownsTransaction
            ? await _db.Database.BeginTransactionAsync(ct)
            : null;
        var updated = await _db.CallParticipants
            .Where(candidate =>
                candidate.CallId == participant.CallId &&
                candidate.UserId == participant.UserId &&
                candidate.ConnectedAt == connectedAt)
            .ExecuteUpdateAsync(update => update
                .SetProperty(candidate => candidate.Status, nextStatus)
                .SetProperty(candidate => candidate.DisconnectedAt, now)
                .SetProperty(candidate => candidate.ConnectedAt, (DateTime?)null)
                .SetProperty(candidate => candidate.ConnectedSeconds, candidate => candidate.ConnectedSeconds + seconds), ct);
        if (updated == 1)
        {
            participant.ConnectedSeconds += seconds;
            await AddUsageIntervalAsync(participant.UserId, connectedAt.Value, now, ct);
        }
        if (transaction is not null)
            await transaction.CommitAsync(ct);
    }

    private async Task AddUsageIntervalAsync(long userId, DateTime start, DateTime end, CancellationToken ct)
    {
        var cursor = DateTime.SpecifyKind(start, DateTimeKind.Utc);
        var finish = DateTime.SpecifyKind(end, DateTimeKind.Utc);
        while (cursor < finish)
        {
            var monthStart = new DateOnly(cursor.Year, cursor.Month, 1);
            var nextMonth = new DateTime(cursor.Year, cursor.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1);
            var intervalEnd = finish < nextMonth ? finish : nextMonth;
            var minutes = (decimal)(intervalEnd - cursor).TotalSeconds / 60m;
            FormattableString statement =
                $"INSERT INTO call_usage (user_id, month_utc, participant_minutes) VALUES ({userId}, {monthStart}, {minutes}) ON CONFLICT (user_id, month_utc) DO UPDATE SET participant_minutes = call_usage.participant_minutes + excluded.participant_minutes";
            await _db.Database.ExecuteSqlInterpolatedAsync(statement, ct);
            cursor = intervalEnd;
        }
    }

    private async Task EnsureUsageAllowedAsync(long userId, CancellationToken ct)
    {
        var today = DateTime.UtcNow;
        var month = new DateOnly(today.Year, today.Month, 1);
        var perUserStored = await _db.CallUsage
            .Where(usage => usage.MonthUtc == month && usage.UserId == userId)
            .Select(usage => (decimal?)usage.ParticipantMinutes)
            .SumAsync(ct) ?? 0m;
        var globalStored = await _db.CallUsage
            .Where(usage => usage.MonthUtc == month)
            .Select(usage => (decimal?)usage.ParticipantMinutes)
            .SumAsync(ct) ?? 0m;

        var activeParticipants = await _db.CallParticipants
            .Where(participant =>
                participant.ConnectedAt != null &&
                participant.Call.Status == CallStatuses.Active &&
                participant.Call.AnsweredAt < today)
            .Select(participant => new { participant.UserId, participant.ConnectedAt })
            .ToListAsync(ct);
        var activeUserMinutes = activeParticipants
            .Where(participant => participant.UserId == userId)
            .Sum(participant => CurrentMonthMinutes(participant.ConnectedAt!.Value, today));
        var activeGlobalMinutes = activeParticipants
            .Sum(participant => CurrentMonthMinutes(participant.ConnectedAt!.Value, today));

        var userThreshold = _options.PerUserMonthlyParticipantMinutes * _options.UsageGatePercent / 100m;
        var globalThreshold = _options.GlobalMonthlyParticipantMinutes * _options.UsageGatePercent / 100m;
        if (perUserStored + activeUserMinutes >= userThreshold)
        {
            var nextMonth = new DateTime(today.Year, today.Month, 1).AddMonths(1);
            var retryAfter = (int)(nextMonth - today).TotalSeconds;
            throw new ApiErrorException(StatusCodes.Status429TooManyRequests, "Your per-user monthly call-minute limit has been reached", retryAfter);
        }
        if (globalStored + activeGlobalMinutes >= globalThreshold)
        {
            var nextMonth = new DateTime(today.Year, today.Month, 1).AddMonths(1);
            var retryAfter = (int)(nextMonth - today).TotalSeconds;
            throw new ApiErrorException(StatusCodes.Status429TooManyRequests, "The account-wide monthly call-minute limit has been reached", retryAfter);
        }
    }

    private static decimal CurrentMonthMinutes(DateTime startedAt, DateTime now)
    {
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var start = startedAt > monthStart ? startedAt : monthStart;
        return start >= now ? 0m : (decimal)(now - start).TotalSeconds / 60m;
    }

    private async Task<bool> HasActiveCallAsync(long userId, Guid? excludingCallId, CancellationToken ct) =>
        await _db.CallParticipants.AnyAsync(participant =>
            participant.UserId == userId &&
            participant.CallId != excludingCallId &&
            (participant.Status == CallParticipantStatuses.Ringing ||
             participant.Status == CallParticipantStatuses.Joined) &&
            (participant.Call.Status == CallStatuses.Ringing ||
             participant.Call.Status == CallStatuses.Active), ct);

    private async Task<int> CountOnlineRingingAsync(Guid callId, CancellationToken ct)
    {
        var ringingIds = await _db.CallParticipants
            .Where(participant => participant.CallId == callId &&
                                 participant.Status == CallParticipantStatuses.Ringing)
            .Select(participant => participant.UserId)
            .ToListAsync(ct);
        return ringingIds.Count(_userConnections.IsConnected);
    }

    private async Task UpsertParticipantAsync(Guid callId, long userId, string status, CancellationToken ct)
    {
        var participant = await _db.CallParticipants.FirstOrDefaultAsync(
            candidate => candidate.CallId == callId && candidate.UserId == userId, ct);
        if (participant is null)
        {
            participant = new CallParticipant
            {
                CallId = callId,
                UserId = userId,
                InvitedAt = DateTime.UtcNow,
            };
            _db.CallParticipants.Add(participant);
        }
        participant.Status = status;
        await _db.SaveChangesAsync(ct);
    }

    private async Task<Call> GetCallAsync(Guid callId, CancellationToken ct) =>
        await _db.Calls
            .Include(call => call.Room)
            .Include(call => call.Participants)
            .FirstOrDefaultAsync(call => call.Id == callId, ct)
        ?? throw new ApiErrorException(StatusCodes.Status404NotFound, "Call not found");

    private async Task<CallDto> GetCallDtoAsync(Guid callId, CancellationToken ct) =>
        MapCall(await GetCallAsync(callId, ct));

    private static CallDto MapCall(Call call) => new()
    {
        Id = call.Id,
        RoomSlug = call.Room.Slug,
        Type = call.Type,
        Status = call.Status,
        StartedBy = call.StartedBy,
        StartedAt = call.StartedAt,
        AnsweredAt = call.AnsweredAt,
        EndedAt = call.EndedAt,
        EndReason = call.EndReason,
        ParticipantCount = call.Participants.Count(participant =>
            participant.Status == CallParticipantStatuses.Joined),
    };

    private void EnsureHost(Call call, long userId)
    {
        if (call.StartedBy != userId && call.Room.CreatedBy != userId)
            throw new ApiErrorException(StatusCodes.Status403Forbidden, "Only the call host may moderate");
    }

    private void EnsureRoomCallsEnabled(Call call)
    {
        if (call.Room.RoomType == RoomTypes.Public && !_options.EnablePublicRooms)
            throw new ApiErrorException(StatusCodes.Status403Forbidden, "Calls are disabled in public rooms");
    }

    private void EnsureProviderConfigured()
    {
        if (!_provider.IsConfigured)
            throw new ApiErrorException(StatusCodes.Status503ServiceUnavailable, "Calls are temporarily unavailable");
    }

    private bool TakeInviteAction(long userId)
        => _inviteRateLimiter.TryAcquire(userId, _options.InviteActionsPerMinute, DateTime.UtcNow);

    private static string CallKindName(string callType) => callType == "audio" ? "Voice" : "Video";
}




