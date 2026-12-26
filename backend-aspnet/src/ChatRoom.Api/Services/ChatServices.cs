using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Dtos;
using ChatRoom.Api.Files;
using ChatRoom.Api.Realtime;
using ChatRoom.Api.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;

namespace ChatRoom.Api.Services;

// Single source of truth for avatar URLs in DTO projections: when the user has
// an avatar file, the API path is derived from AvatarFileId (the profile mapper
// does the same); the raw Profile.AvatarUrl column is only a legacy fallback.
internal static class AvatarUrls
{
    public static string Of(User user) =>
        user.AvatarFileId is not null
            ? $"/api/files/avatars/{user.AvatarFileId.Value}"
            : user.Profile?.AvatarUrl ?? "";

    public static string Of(Room room) =>
        room.AvatarFileId is not null ? $"/api/files/avatars/{room.AvatarFileId.Value}" : "";
}

// ============================ PRIVACY POLICY ============================

public interface IPrivacyPolicy
{
    // Returns true if viewer can see target in search results
    Task<bool> CanFindInSearchAsync(long viewerId, long targetId, string query, CancellationToken ct);
    // Returns true if viewer can add target to a group
    Task<bool> CanAddToGroupAsync(long viewerId, long targetId, CancellationToken ct);
    // Returns true if direct room creation is allowed (message approval)
    Task<bool> CanCreateDirectRoomAsync(long viewerId, long targetId, CancellationToken ct);
    // Returns true if viewer can see target's online status
    Task<bool> CanSeeOnlineAsync(long viewerId, long targetId, CancellationToken ct);
    // Returns true if viewer is a contact of target (share a direct room)
    Task<bool> AreContactsAsync(long userId1, long userId2, CancellationToken ct);
}

public class PrivacyPolicy : IPrivacyPolicy
{
    private readonly AppDbContext _db;
    public PrivacyPolicy(AppDbContext db) => _db = db;

    public async Task<bool> AreContactsAsync(long userId1, long userId2, CancellationToken ct)
    {
        // Two users are contacts if they share a direct room
        return await _db.Rooms.AsNoTracking()
            .Where(r => r.RoomType == RoomTypes.Direct &&
                        r.RoomMembers.Any(m => m.UserId == userId1) &&
                        r.RoomMembers.Any(m => m.UserId == userId2))
            .AnyAsync(ct);
    }

    public async Task<bool> CanFindInSearchAsync(long viewerId, long targetId, string query, CancellationToken ct)
    {
        if (viewerId == targetId) return false; // exclude self

        var target = await _db.Users.AsNoTracking()
            .Include(u => u.Settings)
            .FirstOrDefaultAsync(u => u.Id == targetId, ct);
        if (target is null) return false;

        var settings = target.Settings;
        var discoverable = settings?.Discoverable ?? true;

        // Exact username match always works (case-insensitive)
        if (string.Equals(target.Username, query, StringComparison.OrdinalIgnoreCase))
            return true;

        // If not discoverable, only exact username match works (handled above)
        if (!discoverable) return false;

        // Email: only exact match, case-insensitive, for discoverable users
        if (string.Equals(target.Email, query, StringComparison.OrdinalIgnoreCase))
            return true;

        // Prefix search on username only
        return target.Username.StartsWith(query, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<bool> CanAddToGroupAsync(long viewerId, long targetId, CancellationToken ct)
    {
        if (viewerId == targetId) return false;

        var target = await _db.Users.AsNoTracking()
            .Include(u => u.Settings)
            .FirstOrDefaultAsync(u => u.Id == targetId, ct);
        if (target is null) return false;

        var settings = target.Settings;
        var addToGroups = settings?.AddToGroups ?? "contacts";

        return addToGroups switch
        {
            "everyone" => true,
            "contacts" => await AreContactsAsync(viewerId, targetId, ct),
            "nobody" => false,
            _ => false
        };
    }

    public async Task<bool> CanCreateDirectRoomAsync(long viewerId, long targetId, CancellationToken ct)
    {
        if (viewerId == targetId) return false;

        var target = await _db.Users.AsNoTracking()
            .Include(u => u.Settings)
            .FirstOrDefaultAsync(u => u.Id == targetId, ct);
        if (target is null) return false;

        var settings = target.Settings;
        var requireApproval = settings?.RequireMessageApproval ?? false;

        if (!requireApproval) return true;

        // If approval required, only contacts can create direct room
        return await AreContactsAsync(viewerId, targetId, ct);
    }

    public async Task<bool> CanSeeOnlineAsync(long viewerId, long targetId, CancellationToken ct)
    {
        if (viewerId == targetId) return true;

        var target = await _db.Users.AsNoTracking()
            .Include(u => u.Settings)
            .FirstOrDefaultAsync(u => u.Id == targetId, ct);
        if (target is null) return false;

        return target.Settings?.ShowOnline ?? true;
    }
}

// ============================ ROOMS ============================

public interface IRoomsService
{
    Task<List<RoomDto>> ListAsync(long userId, CancellationToken ct);
    Task<RoomListResponseDto> ListWithPreviewAsync(long userId, string? cursor, int limit, CancellationToken ct);
    Task<RoomDto> CreateAsync(long userId, CreateRoomRequest req, CancellationToken ct);
    Task<RoomDetailDto?> GetBySlugAsync(long userId, string slug, CancellationToken ct);
    Task<RoomDto?> UpdateAsync(long userId, string slug, UpdateRoomRequest req, CancellationToken ct);
    Task<string?> JoinAsync(long userId, string slug, CancellationToken ct); // null => room not found / not accessible
    Task<RoomListItemDto?> JoinAndGetRoomAsync(long userId, string slug, CancellationToken ct);
    Task<AddMembersResponseDto> AddMembersAsync(long userId, string slug, List<string> usernames, CancellationToken ct);
    Task<RoomDto?> RemoveMemberAsync(long userId, string slug, string username, CancellationToken ct);
    Task<bool> LeaveAsync(long userId, string slug, CancellationToken ct);
    Task<bool> DeleteAsync(long userId, string slug, CancellationToken ct);
    Task<List<UserSearchResultDto>> SearchUsersAsync(long userId, string query, CancellationToken ct);
    Task<MarkReadResponseDto?> MarkReadAsync(long userId, string slug, long upToMessageId, CancellationToken ct);
    Task<DiscoverResponseDto> DiscoverAsync(long userId, string? q, string? cursor, int limit, CancellationToken ct);
    Task<RoomMembersResponseDto?> GetMembersAsync(long userId, string slug, string? cursor, int limit, CancellationToken ct);
    // Phase 3A: create (or fetch) the direct room for a pair without the
    // approval/block gates — used when a message request is accepted.
    Task<RoomDto> CreateDirectBetweenAsync(long userId, long otherUserId, CancellationToken ct);
    // Phase 3C: per-room mute (until = null clears via SetMuteAsync with null).
    Task<DateTime?> SetMuteAsync(long userId, string slug, DateTime? until, CancellationToken ct);
    // Robot room: ensure the per-user Robot direct room exists (only when
    // RobotEnabled is on); returns null when the toggle is off or the room
    // should be hidden.
    Task<RoomDto?> EnsureRobotRoomAsync(long userId, CancellationToken ct);
    // True when a room is the caller's Robot direct room (peer is the bot user).
    Task<bool> IsRobotRoomAsync(long userId, long roomId, CancellationToken ct);
}

public class RoomsService : IRoomsService
{
    private readonly AppDbContext _db;
    private readonly IRoomAccessService _access;
    private readonly IUserConnectionManager _userConnections;
    private readonly IPrivacyPolicy _privacy;
    private readonly IRoomConnectionManager _roomConnections;
    private readonly RoomsOptions _roomsOptions;
    private readonly IThumbnailService _thumbnails;
    public RoomsService(AppDbContext db, IRoomAccessService access, IUserConnectionManager userConnections, IPrivacyPolicy privacy, IRoomConnectionManager roomConnections, IOptions<RoomsOptions> roomsOptions, IThumbnailService thumbnails)
    {
        _db = db;
        _access = access;
        _userConnections = userConnections;
        _privacy = privacy;
        _roomConnections = roomConnections;
        _roomsOptions = roomsOptions.Value;
        _thumbnails = thumbnails;
    }

    // Step 3 review: hard cap on members per room (Rooms:MaxMembersPerRoom).
    private void ThrowIfRoomFull(int resultingMemberCount)
    {
        if (resultingMemberCount > _roomsOptions.MaxMembersPerRoom)
            throw new ApiErrorException(StatusCodes.Status409Conflict, "room_full");
    }

    // Addendum B: a non-discoverable user who is not a direct-room contact of
    // the viewer is hidden from member listings (member_previews + members
    // endpoint + room detail), including on public rooms and including when
    // the viewer is a co-member. The viewer always sees themselves.
    // member_count totals are unaffected.
    private async Task<List<RoomMember>> FilterVisibleMembersAsync(List<RoomMember> members, long viewerId, CancellationToken ct)
    {
        var visible = new List<RoomMember>();
        foreach (var m in members)
        {
            if (m.UserId == viewerId) { visible.Add(m); continue; }
            var discoverable = m.User.Settings?.Discoverable ?? true;
            if (discoverable || await _privacy.AreContactsAsync(viewerId, m.UserId, ct))
                visible.Add(m);
        }
        return visible;
    }

    // Step 3 helpers -----------------------------------------------------

    // A user is the room owner if their RoomMember role is "owner". Legacy rows
    // backfilled by the migration carry the role; the CreatedBy fallback covers
    // any room whose owner row is missing (older rows created before explicit roles).
    private static bool IsOwner(Room room, long userId)
    {
        var member = room.RoomMembers.FirstOrDefault(m => m.UserId == userId);
        if (member is not null) return member.Role == RoomRoles.Owner;
        return room.CreatedBy == userId && !room.RoomMembers.Any(m => m.Role == RoomRoles.Owner);
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void ThrowValidation(string field, string message) =>
        throw new ValidationException(new Dictionary<string, string[]> { [field] = new[] { message } });

    // Normalizes tags: trim, lowercase, drop empties, dedupe. Validates max 5
    // tags, each 2-20 chars of [a-z0-9_-]. Returns the stored comma-separated form.
    private static string? NormalizeTags(List<string>? tags)
    {
        if (tags is null) return null;
        var normalized = tags
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim().ToLowerInvariant())
            .Distinct()
            .ToList();
        if (normalized.Count > 5)
            ThrowValidation("tags", "At most 5 tags are allowed.");
        foreach (var tag in normalized)
        {
            if (tag.Length < 2 || tag.Length > 20 || !tag.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'))
                ThrowValidation("tags", "Each tag must be 2-20 characters (letters, digits, '-' or '_').");
        }
        return normalized.Count == 0 ? null : string.Join(",", normalized);
    }

    private static string? ValidateDescription(string? description)
    {
        if (description is null) return null;
        var trimmed = description.Trim();
        if (trimmed.Length > 200)
            ThrowValidation("description", "Description must be at most 200 characters.");
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static List<string> ParseTags(string? tags) =>
        string.IsNullOrWhiteSpace(tags)
            ? new List<string>()
            : tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static string TruncatePreview(string s, int max) => s.Length <= max ? s : s[..max];

    private static string EncodeCursor(DateTime effectiveAt, long id) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{effectiveAt.Ticks}:{id}"));

    private static (DateTime EffectiveAt, long Id)? DecodeCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor)) return null;
        try
        {
            var parts = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(cursor)).Split(':');
            long ticks = 0, id = 0;
            if (parts.Length != 2 || !long.TryParse(parts[0], out ticks) || !long.TryParse(parts[1], out id))
                ThrowValidation("cursor", "Invalid cursor.");
            return (new DateTime(ticks, DateTimeKind.Utc), id);
        }
        catch (ValidationException) { throw; }
        catch { ThrowValidation("cursor", "Invalid cursor."); return null; }
    }

    private static int ClampLimit(int limit) => limit <= 0 ? 20 : Math.Min(limit, 50);

    private async Task BroadcastToRoomAsync(string slug, object frame, CancellationToken ct)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(frame, new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower,
            Converters = { new UtcDateTimeJsonConverter() },
        });
        await _roomConnections.BroadcastAsync($"chat_{slug}", json, ct);
    }

    public async Task<List<RoomDto>> ListAsync(long userId, CancellationToken ct)
    {
        // Only rooms the user may see: public OR the user is a member.
        // For direct rooms the title is the OTHER user's name (computed per viewer).
        var settings = await _db.UserSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.UserId == userId, ct);
        var robotEnabled = settings?.RobotEnabled ?? true;

        var query = _db.Rooms.AsNoTracking()
            .Where(r => r.RoomType == RoomTypes.Public || r.RoomMembers.Any(rm => rm.UserId == userId));
        if (!robotEnabled)
        {
            query = query.Where(r => !r.RoomMembers
                .Any(m => m.User.NormalizedUsername == RobotUsername.ToUpperInvariant()));
        }

        if (robotEnabled)
        {
            // Ensure the robot room exists so it appears in the list.
            await EnsureRobotRoomAsync(userId, ct);
        }

        return await query
            .OrderBy(r => r.Name)
            .Select(r => new RoomDto
            {
                Id = r.Id,
                Name = r.RoomType == RoomTypes.Direct
                    ? (r.RoomMembers.Where(m => m.UserId != userId).Select(m => m.User.Username).FirstOrDefault() ?? r.Name)
                    : r.Name,
                Slug = r.Slug,
                CreatedAt = r.CreatedAt,
                Type = r.RoomType,
                MessageCount = r.Messages.Count,
                MembersCount = r.RoomMembers.Count,
                Description = r.Description,
                Tags = r.Tags != null ? r.Tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() : new List<string>(),
                AvatarUrl = AvatarUrls.Of(r),
            })
            .ToListAsync(ct);
    }

    public async Task<RoomDto> CreateAsync(long userId, CreateRoomRequest req, CancellationToken ct)
    {
        var creator = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct)
            ?? throw new UnauthorizedException("User not found");

        // Resolve the requested member usernames to users (excluding the creator).
        var requested = (req.Members ?? new List<string>())
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        requested.RemoveAll(n => string.Equals(n, creator.Username, StringComparison.OrdinalIgnoreCase));

        var others = requested.Count == 0
            ? new List<User>()
            : await _db.Users.Where(u => requested.Contains(u.Username)).ToListAsync(ct);

        // Step 3: validate optional description/tags up front (applies to any room type).
        var description = ValidateDescription(req.Description);
        var tags = NormalizeTags(req.Tags);

        // Exactly ONE other user => direct room (always private, exactly 2 members, one per pair).
        if (others.Count == 1)
        {
            // Phase 3B: a blocked pair gets a silent fake success; no room is created.
            if (await BlocksService.IsBlockedEitherWayAsync(_db, userId, others[0].Id, ct))
            {
                return new RoomDto
                {
                    Id = 0,
                    Name = others[0].Username,
                    Slug = "",
                    CreatedAt = DateTime.UtcNow,
                    Type = RoomTypes.Direct,
                    MessageCount = 0,
                    MembersCount = 0,
                    Tags = new List<string>(),
                };
            }

            // Enforce message approval for direct rooms
            var canCreate = await _privacy.CanCreateDirectRoomAsync(userId, others[0].Id, ct);
            if (!canCreate)
                throw new ApiErrorException(StatusCodes.Status403Forbidden, "request_required");
            return await CreateDirectAsync(userId, creator, others[0], ct);
        }

        // Otherwise a normal room; enforce "add to groups" for each member.
        // Phase 3B: blocked users are silently skipped too.
        var blockedWithCreator = await BlocksService.BlockedWithAsync(_db, userId, ct);
        var added = new List<User>();
        var skipped = 0;
        foreach (var u in others)
        {
            if (!blockedWithCreator.Contains(u.Id) && await _privacy.CanAddToGroupAsync(userId, u.Id, ct))
                added.Add(u);
            else
                skipped++;
        }

        // Step 3 review: capacity cap (creator + accepted members).
        ThrowIfRoomFull(1 + added.Count);

        // If no members could be added and no name provided, fail
        if (added.Count == 0 && string.IsNullOrWhiteSpace(req.Name))
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["name"] = new[] { "This field is required." }
            });

        // Otherwise a normal room; the user picks public or private (missing => public).
        var type = string.Equals(req.Type, RoomTypes.Private, StringComparison.OrdinalIgnoreCase)
            ? RoomTypes.Private
            : RoomTypes.Public;

        var name = req.Name?.Trim() ?? "";
        if (name.Length == 0 && added.Count > 0)
        {
            // Generate a name from added members if not provided
            name = "Group " + string.Join(", ", added.Take(3).Select(u => u.Username));
        }

        if (name.Length == 0)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["name"] = new[] { "This field is required." }
            });

        if (name.Length > 100)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["name"] = new[] { "Name must be at most 100 characters." }
            });

        if (await _db.Rooms.AnyAsync(r => r.Name == name, ct))
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["name"] = new[] { "room with this name already exists." }
            });

        var slug = Slugify.SlugifyString(name);
        if (slug.Length == 0)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["name"] = new[] { "Name must contain at least one letter or digit." }
            });
        if (await _db.Rooms.AnyAsync(r => r.Slug == slug, ct))
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["name"] = new[] { "room with this name already exists." }
            });

        var now = DateTime.UtcNow;
        var room = new Room
        {
            Name = name,
            Slug = slug,
            CreatedAt = now,
            RoomType = type,
            CreatedBy = userId,
            Description = description,
            Tags = tags,
        };
        room.RoomMembers.Add(new RoomMember { UserId = creator.Id, Role = RoomRoles.Owner, JoinedAt = now });
        foreach (var u in added)
            room.RoomMembers.Add(new RoomMember { UserId = u.Id, Role = RoomRoles.Member, JoinedAt = now });

        _db.Rooms.Add(room);
        await _db.SaveChangesAsync(ct);
        
        // Return neutral response - could add metadata about skipped users if needed
        return await GetDtoByIdAsync(userId, room.Id, ct);
    }

    private async Task<RoomDto> CreateDirectAsync(long userId, User creator, User other, CancellationToken ct)
    {
        var min = Math.Min(userId, other.Id);
        var max = Math.Max(userId, other.Id);
        var pairKey = $"{min}:{max}";

        // Already exists? Return it (do not create a second direct room for the pair).
        var existing = await _db.Rooms.AsNoTracking().FirstOrDefaultAsync(r => r.PairKey == pairKey, ct);
        if (existing is not null)
            return await GetDtoByIdAsync(userId, existing.Id, ct);

        ThrowIfRoomFull(2);

        var slug = $"direct-{min}-{max}";
        var now = DateTime.UtcNow;
        var room = new Room
        {
            Name = slug,          // stored name is the stable slug; the DTO shows the other user's name
            Slug = slug,
            CreatedAt = now,
            RoomType = RoomTypes.Direct,
            PairKey = pairKey,
            CreatedBy = userId,
        };
        room.RoomMembers.Add(new RoomMember { UserId = creator.Id, Role = RoomRoles.Owner, JoinedAt = now });
        room.RoomMembers.Add(new RoomMember { UserId = other.Id, Role = RoomRoles.Member, JoinedAt = now });

        _db.Rooms.Add(room);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The DB unique index (pair_key, direct only) rejected a concurrent create.
            // The other request won the race -> return the existing room.
            _db.ChangeTracker.Clear();
            var again = await _db.Rooms.AsNoTracking().FirstOrDefaultAsync(r => r.PairKey == pairKey, ct);
            if (again is not null)
                return await GetDtoByIdAsync(userId, again.Id, ct);
            throw;
        }

        return await GetDtoByIdAsync(userId, room.Id, ct);
    }

    public async Task<RoomDto> CreateDirectBetweenAsync(long userId, long otherUserId, CancellationToken ct)
    {
        var creator = await _db.Users.FirstAsync(u => u.Id == userId, ct);
        var other = await _db.Users.FirstAsync(u => u.Id == otherUserId, ct);
        return await CreateDirectAsync(userId, creator, other, ct);
    }

    public async Task<RoomDetailDto?> GetBySlugAsync(long userId, string slug, CancellationToken ct)
    {
        var room = await _access.GetAccessibleRoomBySlugAsync(userId, slug, ct);
        if (room is null) return null;

        // Hide the Robot room when the toggle is off (treat as not found).
        if (await IsRobotRoomAsync(userId, room.Id, ct))
        {
            var settings = await _db.UserSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.UserId == userId, ct);
            if (settings?.RobotEnabled != true) return null;
        }

        var recent = await MessageQueries.ProjectAsync(
            _db,
            _db.Messages.AsNoTracking().Where(m => m.RoomId == room.Id),
            take: 50, beforeId: null, ct, viewerId: userId);

        var dto = await GetDtoByIdAsync(userId, room.Id, ct);
        
        // Get members for the room (explicit join rows). Same visibility rule as
        // the members endpoint: non-discoverable non-contacts of the caller are hidden.
        var memberRows = await _db.RoomMembers.AsNoTracking()
            .Include(m => m.User).ThenInclude(u => u.Profile)
            .Include(m => m.User).ThenInclude(u => u.Settings)
            .Where(m => m.RoomId == room.Id)
            .OrderBy(m => m.JoinedAt)
            .ThenBy(m => m.User.Username)
            .ToListAsync(ct);
        memberRows = await FilterVisibleMembersAsync(memberRows, userId, ct);
        var members = memberRows.Select(m => new UserSearchResultDto
        {
            Id = m.User.Id,
            Username = m.User.Username,
            DisplayName = string.IsNullOrEmpty(m.User.DisplayName) ? m.User.Username : m.User.DisplayName,
            AvatarUrl = AvatarUrls.Of(m.User),
        }).ToList();

        return new RoomDetailDto
        {
            Id = dto.Id,
            Name = dto.Name,
            Slug = dto.Slug,
            CreatedAt = dto.CreatedAt,
            Type = dto.Type,
            MessageCount = dto.MessageCount,
            MembersCount = dto.MembersCount,
            Description = dto.Description,
            Tags = dto.Tags,
            AvatarUrl = dto.AvatarUrl,
            RecentMessages = recent,
            Members = members,
            CreatedBy = room.CreatedBy,
        };
    }

    public async Task<string?> JoinAsync(long userId, string slug, CancellationToken ct)
    {
        // Non-members of a private/direct room get null (=> 404) instead of joining.
        var accessible = await _access.GetAccessibleRoomBySlugAsync(userId, slug, ct);
        if (accessible is null) return null;

        var room = await _db.Rooms.FirstOrDefaultAsync(r => r.Id == accessible.Id, ct)
            ?? throw new ApiErrorException(StatusCodes.Status404NotFound, "room not found");

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct)
            ?? throw new UnauthorizedException("User not found");

        if (user.NormalizedUsername == "ROBOT")
            return null; // Robot is a personal assistant and cannot join rooms as a member.

        var alreadyMember = await _db.Rooms.AsNoTracking()
            .AnyAsync(r => r.Id == room.Id && r.RoomMembers.Any(u => u.UserId == userId), ct);
        if (!alreadyMember)
        {
            var currentCount = await _db.RoomMembers.AsNoTracking().CountAsync(m => m.RoomId == room.Id, ct);
            ThrowIfRoomFull(currentCount + 1);

            _db.RoomMembers.Add(new RoomMember
            {
                RoomId = room.Id,
                UserId = user.Id,
                Role = RoomRoles.Member,
                JoinedAt = DateTime.UtcNow,
                // History that predates the join is not unread for the new member.
                LastReadMessageId = room.LastMessageId,
            });
            await _db.SaveChangesAsync(ct);
            await BroadcastToRoomAsync(room.Slug, new { type = "member_joined", room_slug = room.Slug, username = user.Username }, ct);
        }

        return $"joined {room.Name}";
    }

        public async Task<AddMembersResponseDto> AddMembersAsync(long userId, string slug, List<string> usernames, CancellationToken ct)
        {
            var room = await _db.Rooms.Include(r => r.RoomMembers).FirstOrDefaultAsync(r => r.Slug == slug, ct)
                ?? throw new ApiErrorException(StatusCodes.Status404NotFound, "room not found");

            // Direct rooms are fixed at exactly 2 members.
            if (room.RoomType == RoomTypes.Direct)
                throw new ApiErrorException(StatusCodes.Status400BadRequest, "cannot add members to a direct room");

            // Only the owner may add members (role "owner"; CreatedBy fallback for legacy rows).
            if (!IsOwner(room, userId))
                throw new ApiErrorException(StatusCodes.Status403Forbidden, "only the creator can add members");

            var entered = new List<string>();
            var nameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in usernames ?? new List<string>())
            {
                var name = raw?.Trim();
                if (string.IsNullOrWhiteSpace(name)) continue;
                entered.Add(name);
                nameCounts[name] = nameCounts.GetValueOrDefault(name) + 1;
            }
            var uniqueNames = entered.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var candidates = await _db.Users.Where(u => uniqueNames.Contains(u.Username)).ToListAsync(ct);
            var candidateByUsername = new Dictionary<string, User>(StringComparer.OrdinalIgnoreCase);
            foreach (var u in candidates) candidateByUsername[u.Username] = u;

            var now = DateTime.UtcNow;
            var pending = new List<User>();
            var skipped = new List<AddMemberSkipDto>();
            var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var blockedWithCreator = await BlocksService.BlockedWithAsync(_db, userId, ct);

            foreach (var name in entered)
            {
                if (!handled.Add(name))
                {
                    skipped.Add(new AddMemberSkipDto { Username = name, Reason = "duplicate" });
                    continue;
                }
                if (!candidateByUsername.TryGetValue(name, out var user))
                {
                    skipped.Add(new AddMemberSkipDto { Username = name, Reason = "not_found" });
                    continue;
                }
                if (room.RoomMembers.Any(m => m.UserId == user.Id))
                {
                    skipped.Add(new AddMemberSkipDto { Username = name, Reason = "already_member" });
                    continue;
                }
                if (user.Id == userId)
                {
                    skipped.Add(new AddMemberSkipDto { Username = name, Reason = "self" });
                    continue;
                }
                if (blockedWithCreator.Contains(user.Id))
                {
                    skipped.Add(new AddMemberSkipDto { Username = name, Reason = "blocked" });
                    continue;
                }
                if (user.NormalizedUsername == "ROBOT")
                {
                    skipped.Add(new AddMemberSkipDto { Username = name, Reason = "robot" });
                    continue;
                }
                if (!await _privacy.CanAddToGroupAsync(userId, user.Id, ct))
                {
                    skipped.Add(new AddMemberSkipDto { Username = name, Reason = "privacy" });
                    continue;
                }
                pending.Add(user);
            }

            // Step 3 review: reject the whole add if it would exceed the room cap.
            ThrowIfRoomFull(room.RoomMembers.Count + pending.Count);

            var added = new List<User>();
            foreach (var u in pending)
            {
                var member = new RoomMember
                {
                    User = u,
                    Role = RoomRoles.Member,
                    JoinedAt = now,
                    LastReadMessageId = room.LastMessageId,
                };
                room.RoomMembers.Add(member);
                added.Add(u);
            }
            await _db.SaveChangesAsync(ct);

            // Create notification for each added user AND broadcast in real-time
            var creator = await _db.Users.Include(u => u.Profile).FirstOrDefaultAsync(u => u.Id == userId, ct);
            var creatorName = creator?.Username ?? "Someone";
            
            foreach (var u in added)
            {
                // Phase 3C: canonical added_to_room type (+ legacy column in sync).
                var notification = NotificationFactory.Create(
                    u.Id, userId, Notification.TypeAddedToRoom,
                    $"You were added to {room.Name}", room.Id,
                    new { room_slug = room.Slug });
                _db.Notifications.Add(notification);
            }
            await _db.SaveChangesAsync(ct);

            // Broadcast notifications in real-time to added users
            foreach (var u in added)
            {
                var notification = await _db.Notifications
                    .Where(n => n.RecipientId == u.Id && n.SenderId == userId && n.RoomId == room.Id)
                    .OrderByDescending(n => n.CreatedAt)
                    .FirstAsync(ct);

                var frame = new
                {
                    type = "notification",
                    notification = new
                    {
                        id = notification.Id,
                        sender_username = creatorName,
                        sender_avatar_url = creator is null ? "" : AvatarUrls.Of(creator),
                        notif_type = notification.NotifType,
                        preview = notification.Preview,
                        room_slug = room.Slug,
                        is_read = notification.IsRead,
                        created_at = notification.CreatedAt,
                    }
                };

                var json = System.Text.Json.JsonSerializer.Serialize(frame, new System.Text.Json.JsonSerializerOptions
                {
                    PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower,
                    Converters = { new UtcDateTimeJsonConverter() },
                });
                await _userConnections.SendToUserAsync(u.Id, json, ct);
            }

            foreach (var u in added)
            {
                await BroadcastToRoomAsync(room.Slug, new { type = "member_added", room_slug = room.Slug, username = u.Username, added_by = creatorName }, ct);
            }

            return new AddMembersResponseDto
            {
                Room = await GetDtoByIdAsync(userId, room.Id, ct),
                Added = added.Select(u => u.Username).ToList(),
                Skipped = skipped,
            };
        }

        public async Task<RoomDto?> RemoveMemberAsync(long userId, string slug, string username, CancellationToken ct)
        {
            var room = await _db.Rooms.Include(r => r.RoomMembers).FirstOrDefaultAsync(r => r.Slug == slug, ct);
            if (room is null) return null;

            // Only the owner may remove members (role "owner"; CreatedBy fallback for legacy rows).
            if (!IsOwner(room, userId))
                throw new ApiErrorException(StatusCodes.Status403Forbidden, "only the creator can remove members");

            // Cannot remove self (use leave instead)
            var currentUser = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
            if (currentUser is not null && string.Equals(currentUser.Username, username, StringComparison.OrdinalIgnoreCase))
                throw new ApiErrorException(StatusCodes.Status400BadRequest, "use leave room to remove yourself");

            // Direct rooms: cannot remove the other person
            if (room.RoomType == RoomTypes.Direct)
                throw new ApiErrorException(StatusCodes.Status400BadRequest, "cannot remove members from a direct room");

            var userToRemove = await _db.Users.FirstOrDefaultAsync(u => u.Username == username, ct);
            if (userToRemove is null)
                throw new ApiErrorException(StatusCodes.Status404NotFound, "user not found");

            var memberToRemove = room.RoomMembers.FirstOrDefault(m => m.UserId == userToRemove.Id);
            if (memberToRemove is null)
                throw new ApiErrorException(StatusCodes.Status404NotFound, "user is not a member of this room");

            _db.RoomMembers.Remove(memberToRemove);
            await _db.SaveChangesAsync(ct);

            await BroadcastToRoomAsync(room.Slug, new { type = "member_removed", room_slug = room.Slug, username = userToRemove.Username }, ct);

            return await GetDtoByIdAsync(userId, room.Id, ct);
        }

        public async Task<bool> LeaveAsync(long userId, string slug, CancellationToken ct)
        {
            var room = await _db.Rooms.Include(r => r.RoomMembers).ThenInclude(m => m.User).FirstOrDefaultAsync(r => r.Slug == slug, ct);
            if (room is null) return false;

            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
            if (user is null) return false;

            // Direct rooms: leaving deletes the room
            if (room.RoomType == RoomTypes.Direct)
            {
                await DeleteRoomWithRefCountsAsync(room, ct);
                return true;
            }

            var member = room.RoomMembers.FirstOrDefault(m => m.UserId == userId);
            if (member is null)
                return false;

            var wasOwner = IsOwner(room, userId);
            _db.RoomMembers.Remove(member);
            room.RoomMembers.Remove(member);

            string? newOwnerUsername = null;
            if (wasOwner)
            {
                // Ownership transfers to the earliest-joined remaining member;
                // an owner leaving an empty room deletes the room.
                var successor = room.RoomMembers
                    .OrderBy(m => m.JoinedAt)
                    .ThenBy(m => m.User.Username)
                    .FirstOrDefault();
                if (successor is null)
                {
                    // Remove the leaver's row first (still tracked on the room graph),
                    // then delete the empty room with refcount cleanup.
                    await DeleteRoomWithRefCountsAsync(room, ct);
                    return true;
                }
                successor.Role = RoomRoles.Owner;
                room.CreatedBy = successor.UserId;
                newOwnerUsername = successor.User.Username;
            }

            await _db.SaveChangesAsync(ct);

            await BroadcastToRoomAsync(room.Slug, new { type = "member_left", room_slug = room.Slug, username = user.Username, new_owner_username = newOwnerUsername }, ct);

            return true;
        }

        // Phase 1 item 5: deleting a room (incl. direct-on-leave) cascades its messages/
    // attachments, so decrement stored_files.ref_count for every attachment in the
    // room in the same transaction (orphans then fall to the 24h cleanup via
    // zero_since). Thumbnail rows already carry zero_since and are protected by the
    // cleanup while referenced; once attachments cascade away they are swept too.
    private async Task DecrementRoomAttachmentRefCountsAsync(long roomId, CancellationToken ct)
    {
        var fileIds = await _db.MessageAttachments.AsNoTracking()
            .Where(a => a.Message.RoomId == roomId)
            .Select(a => a.FileId)
            .ToListAsync(ct);
        foreach (var fid in fileIds)
        {
            var floor = _db.Database.IsNpgsql() ? "GREATEST" : "MAX";
            await _db.Database.ExecuteSqlRawAsync(
                $"UPDATE stored_files SET ref_count = {floor}(ref_count - 1, 0), " +
                $"zero_since = CASE WHEN {floor}(ref_count - 1, 0) = 0 THEN {{1}} ELSE NULL END WHERE id = {{0}}",
                new object[] { fid, DateTime.UtcNow }, ct);
        }
    }

    private async Task DeleteRoomWithRefCountsAsync(Room room, CancellationToken ct)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        await DecrementRoomAttachmentRefCountsAsync(room.Id, ct);
        _db.Rooms.Remove(room);
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<bool> DeleteAsync(long userId, string slug, CancellationToken ct)
        {
            var room = await _db.Rooms.Include(r => r.RoomMembers).FirstOrDefaultAsync(r => r.Slug == slug, ct);
            if (room is null) return false;

            // Only the owner may delete the room (role "owner"; CreatedBy fallback for legacy rows).
            if (!IsOwner(room, userId))
                throw new ApiErrorException(StatusCodes.Status403Forbidden, "only the creator can delete the room");

            await DeleteRoomWithRefCountsAsync(room, ct);
            return true;
        }

        public async Task<List<UserSearchResultDto>> SearchUsersAsync(long userId, string query, CancellationToken ct)
        {
            var q = query?.Trim() ?? "";
            if (q.Length < 1) return new List<UserSearchResultDto>(); // minimum 1 char

            // Get candidates (username prefix match, exclude self, max 20 to filter)
            var candidates = await _db.Users.AsNoTracking()
                .Include(u => u.Settings)
                .Include(u => u.Profile)
                .Where(u => u.Id != userId && u.Username.StartsWith(q))
                .OrderBy(u => u.Username)
                .Take(20)
                .ToListAsync(ct);

            // Phase 3B: users blocked with the viewer are hidden from search entirely.
            var blockedWithViewer = await BlocksService.BlockedWithAsync(_db, userId, ct);

            // Filter by privacy policy
            var results = new List<UserSearchResultDto>();
            foreach (var u in candidates)
            {
                if (blockedWithViewer.Contains(u.Id)) continue;
                if (await _privacy.CanFindInSearchAsync(userId, u.Id, q, ct))
                {
                    results.Add(new UserSearchResultDto
                    {
                        Id = u.Id,
                        Username = u.Username,
                        DisplayName = string.IsNullOrEmpty(u.DisplayName) ? u.Username : u.DisplayName,
                        AvatarUrl = AvatarUrls.Of(u),
                    });
                    if (results.Count >= 10) break;
                }
            }

            // Also check for exact email match (only for discoverable users)
            if (results.Count < 10 && q.Contains("@"))
            {
                var exactEmailUser = await _db.Users.AsNoTracking()
                    .Include(u => u.Settings)
                    .Include(u => u.Profile)
                    .FirstOrDefaultAsync(u => u.Id != userId && u.Email.ToLower() == q.ToLower(), ct);

                if (exactEmailUser is not null && !blockedWithViewer.Contains(exactEmailUser.Id)
                    && await _privacy.CanFindInSearchAsync(userId, exactEmailUser.Id, q, ct))
                {
                    results.Add(new UserSearchResultDto
                    {
                        Id = exactEmailUser.Id,
                        Username = exactEmailUser.Username,
                        DisplayName = string.IsNullOrEmpty(exactEmailUser.DisplayName) ? exactEmailUser.Username : exactEmailUser.DisplayName,
                        AvatarUrl = AvatarUrls.Of(exactEmailUser),
                    });
                }
            }

            return results;
        }

    // Single-room projection (per-viewer name for direct + counts).
    private async Task<RoomDto> GetDtoByIdAsync(long userId, long roomId, CancellationToken ct)
        => await _db.Rooms.AsNoTracking().Where(r => r.Id == roomId)
            .Select(r => new RoomDto
            {
                Id = r.Id,
                Name = r.RoomType == RoomTypes.Direct
                    ? (r.RoomMembers.Where(m => m.UserId != userId).Select(m => m.User.Username).FirstOrDefault() ?? r.Name)
                    : r.Name,
                Slug = r.Slug,
                CreatedAt = r.CreatedAt,
                Type = r.RoomType,
                MessageCount = r.Messages.Count,
                MembersCount = r.RoomMembers.Count,
                Description = r.Description,
                Tags = r.Tags != null ? r.Tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() : new List<string>(),
                AvatarUrl = AvatarUrls.Of(r),
            })
            .FirstAsync(ct);

    // Step 3 Part C: paged room list with last-message preview + unread counts.
    // Only rooms the caller is a MEMBER of (the sidebar list); public rooms the
    // caller has not joined are discoverable via DiscoverAsync instead.
    // Order: most recent activity first ((LastMessageAt ?? CreatedAt) desc, Id desc).
    // Cursor is an opaque Base64 "<ticks>:<id>" keyset cursor.
    public async Task<RoomListResponseDto> ListWithPreviewAsync(long userId, string? cursor, int limit, CancellationToken ct)
    {
        limit = ClampLimit(limit);
        var after = DecodeCursor(cursor);

        // Robot room visibility: when the toggle is off, exclude robot rooms
        // from the list; when on, ensure the per-user robot room exists.
        var settings = await _db.UserSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.UserId == userId, ct);
        var robotEnabled = settings?.RobotEnabled ?? true;

        var query = _db.Rooms.AsNoTracking()
            .Where(r => r.RoomMembers.Any(m => m.UserId == userId));
        if (!robotEnabled)
        {
            query = query.Where(r => !r.RoomMembers
                .Any(m => m.User.NormalizedUsername == RobotUsername.ToUpperInvariant()));
        }

        if (robotEnabled)
        {
            // Ensure the robot room exists (creates + seeds greeting on first use).
            await EnsureRobotRoomAsync(userId, ct);
        }
        if (after is not null)
        {
            var (at, id) = after.Value;
            query = query.Where(r => (r.LastMessageAt ?? r.CreatedAt) < at
                || ((r.LastMessageAt ?? r.CreatedAt) == at && r.Id < id));
        }

        var rooms = await query
            .OrderByDescending(r => r.LastMessageAt ?? r.CreatedAt)
            .ThenByDescending(r => r.Id)
            .Take(limit + 1)
            .ToListAsync(ct);

        var hasMore = rooms.Count > limit;
        var page = hasMore ? rooms.Take(limit).ToList() : rooms;

        // Batched loads: a CONSTANT number of queries regardless of page size
        // (rooms above + members + last messages + their attachments + unread rows).
        var items = new List<RoomListItemDto>();
        if (page.Count > 0)
        {
            var roomIds = page.Select(r => r.Id).ToList();

            var allMembers = await _db.RoomMembers.AsNoTracking()
                .Include(m => m.User).ThenInclude(u => u.Profile)
                .Include(m => m.User).ThenInclude(u => u.Settings)
                .Where(m => roomIds.Contains(m.RoomId))
                .OrderBy(m => m.JoinedAt)
                .ThenBy(m => m.User.Username)
                .ToListAsync(ct);
            var membersByRoom = allMembers
                .GroupBy(m => m.RoomId)
                .ToDictionary(g => g.Key, g => g.ToList());

            // Addendum B (preview path): member_previews hides non-discoverable
            // non-contacts of the caller. One batched contacts query, and only
            // when hidden candidates exist (keeps the constant-query property).
            var hiddenCandidateIds = allMembers
                .Where(m => m.UserId != userId && !(m.User.Settings?.Discoverable ?? true))
                .Select(m => m.UserId).Distinct().ToList();
            var contactIds = new HashSet<long>();
            if (hiddenCandidateIds.Count > 0)
            {
                var ids = await _db.RoomMembers.AsNoTracking()
                    .Where(m => m.Room.RoomType == RoomTypes.Direct
                        && m.Room.RoomMembers.Any(x => x.UserId == userId)
                        && hiddenCandidateIds.Contains(m.UserId))
                    .Select(m => m.UserId)
                    .ToListAsync(ct);
                contactIds = ids.ToHashSet();
            }
            bool IsVisiblePreview(RoomMember m) =>
                m.UserId == userId
                || (m.User.Settings?.Discoverable ?? true)
                || contactIds.Contains(m.UserId);

            var lastIds = page.Where(r => r.LastMessageId is not null)
                .Select(r => r.LastMessageId!.Value).ToList();
            var lastMessages = await _db.Messages.AsNoTracking()
                .Include(m => m.Sender)
                .Where(m => lastIds.Contains(m.Id))
                .ToListAsync(ct);
            var lastById = lastMessages.ToDictionary(m => m.Id);

            var attachments = await _db.MessageAttachments.AsNoTracking()
                .Include(a => a.File)
                .Where(a => lastIds.Contains(a.MessageId))
                .ToListAsync(ct);
            var attachmentsByMessage = attachments
                .GroupBy(a => a.MessageId)
                .ToDictionary(g => g.Key, g => g.ToList());

            // One unread scan across the page: only messages after the smallest
            // read pointer can be unread for anyone; exact counts are finished in memory.
            var thresholds = page.Select(r =>
                (membersByRoom.TryGetValue(r.Id, out var ms)
                    ? ms.FirstOrDefault(m => m.UserId == userId)?.LastReadMessageId ?? 0
                    : 0)).ToList();
            var minThreshold = thresholds.Count > 0 ? thresholds.Min() : 0;
            var unreadRows = await _db.Messages.AsNoTracking()
                .Where(m => roomIds.Contains(m.RoomId) && m.Id > minThreshold && m.SenderId != userId)
                .Select(m => new { m.RoomId, m.Id, m.SenderId })
                .ToListAsync(ct);

            foreach (var room in page)
            {
                var members = membersByRoom.TryGetValue(room.Id, out var ms)
                    ? ms : new List<RoomMember>();
                var viewerMember = members.FirstOrDefault(m => m.UserId == userId);
                var isDirect = room.RoomType == RoomTypes.Direct;

                PeerDto? peer = null;
                var name = room.Name;
                if (isDirect)
                {
                    var peerMember = members.FirstOrDefault(m => m.UserId != userId);
                    if (peerMember is not null)
                    {
                        var showOnline = peerMember.User.Settings?.ShowOnline ?? true;
                        peer = new PeerDto
                        {
                            Username = peerMember.User.Username,
                            DisplayName = string.IsNullOrEmpty(peerMember.User.DisplayName) ? peerMember.User.Username : peerMember.User.DisplayName,
                            AvatarUrl = AvatarUrls.Of(peerMember.User),
                            IsOnline = showOnline ? (string.Equals(peerMember.User.Username, "robot", StringComparison.OrdinalIgnoreCase) ? false : peerMember.User.Profile?.IsOnline ?? false) : null,
                        };
                        name = peer.Username;
                    }
                }

                LastMessagePreviewDto? lastMessage = null;
                if (room.LastMessageId is not null
                    && lastById.TryGetValue(room.LastMessageId.Value, out var lastMsg))
                {
                    var atts = attachmentsByMessage.TryGetValue(lastMsg.Id, out var list)
                        ? list : new List<MessageAttachment>();
                    lastMessage = BuildPreviewFrom(lastMsg, atts);
                }

                var threshold = viewerMember?.LastReadMessageId ?? 0;
                var previews = new List<MemberPreviewDto>();
                if (!isDirect)
                {
                    // Addendum B: hide non-discoverable non-contacts from the
                    // caller's previews (see FilterVisibleMembersAsync);
                    // member_count still reflects the full member list.
                    var visibleMembers = members.Where(IsVisiblePreview).ToList();
                    var selected = visibleMembers.Where(m => m.UserId != userId).Take(3).ToList();
                    if (selected.Count == 0) selected = visibleMembers.Take(3).ToList();
                    previews = selected.Select(m => new MemberPreviewDto
                    {
                        Username = m.User.Username,
                        DisplayName = string.IsNullOrEmpty(m.User.DisplayName) ? m.User.Username : m.User.DisplayName,
                        AvatarUrl = AvatarUrls.Of(m.User),
                    }).ToList();
                }

                items.Add(new RoomListItemDto
                {
                    Id = room.Id,
                    Name = name,
                    Slug = room.Slug,
                    Type = room.RoomType,
                    Description = room.Description,
                    AvatarUrl = AvatarUrls.Of(room),
                    Tags = ParseTags(room.Tags),
                    CreatedAt = room.CreatedAt,
                    MemberCount = members.Count,
                    Role = viewerMember?.Role ?? RoomRoles.Member,
                    LastMessage = lastMessage,
                    LastMessageAt = room.LastMessageAt,
                    UnreadCount = viewerMember is null
                        ? 0
                        : unreadRows.Count(r => r.RoomId == room.Id && r.Id > threshold),
                    Muted = viewerMember?.MutedUntil is { } mutedUntil && mutedUntil > DateTime.UtcNow,
                    Peer = peer,
                    MemberPreviews = previews,
                });
            }
        }

        return new RoomListResponseDto
        {
            Items = items,
            NextCursor = hasMore && page.Count > 0
                ? EncodeCursor(page[^1].LastMessageAt ?? page[^1].CreatedAt, page[^1].Id)
                : null,
        };
    }

    // Step 3 Part A: owner-only room update (name / description / tags).
    // The slug intentionally does NOT change on rename (stable URLs + WS groups).
    public async Task<RoomDto?> UpdateAsync(long userId, string slug, UpdateRoomRequest req, CancellationToken ct)
    {
        var room = await _db.Rooms.Include(r => r.RoomMembers).FirstOrDefaultAsync(r => r.Slug == slug, ct);
        if (room is null) return null;

        if (room.RoomType == RoomTypes.Direct)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "cannot update a direct room");

        if (!IsOwner(room, userId))
            throw new ApiErrorException(StatusCodes.Status403Forbidden, "only the owner can update this room");

        if (req.Name is not null)
        {
            var name = req.Name.Trim();
            if (name.Length == 0)
                ThrowValidation("name", "This field is required.");
            if (name.Length > 100)
                ThrowValidation("name", "Name must be at most 100 characters.");
            if (!string.Equals(name, room.Name, StringComparison.Ordinal) &&
                await _db.Rooms.AnyAsync(r => r.Name == name && r.Id != room.Id, ct))
                ThrowValidation("name", "room with this name already exists.");
            room.Name = name;
        }

        if (req.Description is not null)
            room.Description = ValidateDescription(req.Description);

        if (req.Tags is not null)
            room.Tags = NormalizeTags(req.Tags);

        if (req.AvatarFileId is not null)
        {
            var fileId = req.AvatarFileId.Value;
            var file = await _db.StoredFiles.FirstOrDefaultAsync(f => f.Id == fileId, ct);
            if (file is null)
                throw new ValidationException(new Dictionary<string, string[]>
                {
                    ["avatar_file_id"] = new[] { "file not found" }
                });

            // Verify ownership via the upload that produced the file.
            var upload = await _db.FileUploads.FirstOrDefaultAsync(u => u.FileId == fileId && u.UserId == userId, ct);
            if (upload is null)
                throw new ValidationException(new Dictionary<string, string[]>
                {
                    ["avatar_file_id"] = new[] { "file does not belong to you" }
                });

            if (!file.DetectedMime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                throw new ValidationException(new Dictionary<string, string[]>
                {
                    ["avatar_file_id"] = new[] { "file must be an image" }
                });

            if (file.Size > 5 * 1024 * 1024)
                throw new ValidationException(new Dictionary<string, string[]>
                {
                    ["avatar_file_id"] = new[] { "file must be under 5 MB" }
                });

            // Decrement ref count of the previous room avatar.
            if (room.AvatarFileId is not null)
            {
                var oldFile = await _db.StoredFiles.FirstOrDefaultAsync(f => f.Id == room.AvatarFileId, ct);
                if (oldFile is not null)
                {
                    oldFile.RefCount = Math.Max(0, oldFile.RefCount - 1);
                    if (oldFile.RefCount == 0 && oldFile.ZeroSince is null)
                        oldFile.ZeroSince = DateTime.UtcNow;
                }
            }

            // Serve from a metadata-stripped copy (EXIF drop), falling back to the
            // original upload when it cannot be decoded as a static raster. Reuse an
            // existing verified row with identical bytes to respect the
            // (sha256, size, status) unique index instead of inserting a duplicate.
            var stripped = await _thumbnails.StripAsync(file.StorageKey, file.DetectedMime, ct);
            StoredFile avatarFile;
            if (stripped is null)
            {
                avatarFile = file;
            }
            else
            {
                var sha = Convert.ToHexString(SHA256.HashData(stripped.Bytes)).ToLowerInvariant();
                var existing = await _db.StoredFiles.FirstOrDefaultAsync(
                    f => f.Sha256 == sha && f.Size == stripped.Bytes.Length && f.Status == StoredFileStatus.Verified,
                    ct);
                if (existing is not null)
                {
                    existing.RefCount += 1;
                    if (existing.ZeroSince is not null) existing.ZeroSince = null;
                    avatarFile = existing;
                }
                else
                {
                    avatarFile = new StoredFile
                    {
                        Sha256 = sha,
                        Size = stripped.Bytes.Length,
                        DetectedMime = "image/webp",
                        StorageKey = stripped.StorageKey,
                        Status = StoredFileStatus.Verified,
                        RefCount = 1,
                        ZeroSince = null,
                        CreatedAt = DateTime.UtcNow,
                    };
                    _db.StoredFiles.Add(avatarFile);
                }
            }

            // Assign the navigation (not the raw scalar) so EF orders the
            // stored_files INSERT before the chat_room UPDATE and the FK is satisfied.
            room.AvatarFile = avatarFile;
        }

        await _db.SaveChangesAsync(ct);

        await BroadcastToRoomAsync(room.Slug, new
        {
            type = "room_updated",
            room_slug = room.Slug,
room = new
                {
                    id = room.Id,
                    name = room.Name,
                    slug = room.Slug,
                    type = room.RoomType,
                    description = room.Description,
                    tags = ParseTags(room.Tags),
                    avatar_url = AvatarUrls.Of(room),
                },
        }, ct);

        return await GetDtoByIdAsync(userId, room.Id, ct);
    }

    // Step 3 Part D: join a PUBLIC room (idempotent) and return its list item.
    // Private/direct rooms return null (-> 404, never leaked).
    public async Task<RoomListItemDto?> JoinAndGetRoomAsync(long userId, string slug, CancellationToken ct)
    {
        var room = await _db.Rooms.AsNoTracking().FirstOrDefaultAsync(r => r.Slug == slug, ct);
        if (room is null || room.RoomType != RoomTypes.Public) return null;

        var isMember = await _db.RoomMembers.AsNoTracking()
            .AnyAsync(m => m.RoomId == room.Id && m.UserId == userId, ct);
        if (!isMember)
        {
            var currentCount = await _db.RoomMembers.AsNoTracking().CountAsync(m => m.RoomId == room.Id, ct);
            ThrowIfRoomFull(currentCount + 1);

            _db.RoomMembers.Add(new RoomMember
            {
                RoomId = room.Id,
                UserId = userId,
                Role = RoomRoles.Member,
                JoinedAt = DateTime.UtcNow,
                LastReadMessageId = room.LastMessageId,
            });
            await _db.SaveChangesAsync(ct);

            var username = await _db.Users.AsNoTracking()
                .Where(u => u.Id == userId).Select(u => u.Username).FirstOrDefaultAsync(ct);
            await BroadcastToRoomAsync(room.Slug, new { type = "member_joined", room_slug = room.Slug, username }, ct);
        }

        var fresh = await _db.Rooms.AsNoTracking().FirstAsync(r => r.Id == room.Id, ct);
        return await BuildListItemAsync(userId, fresh, ct);
    }

    // Step 3 Part B: advance the caller's read pointer (monotonic; never regresses).
    public async Task<MarkReadResponseDto?> MarkReadAsync(long userId, string slug, long upToMessageId, CancellationToken ct)
    {
        if (upToMessageId <= 0)
            ThrowValidation("up_to_message_id", "Must be a positive message id.");

        var room = await _db.Rooms.AsNoTracking().FirstOrDefaultAsync(r => r.Slug == slug, ct);
        if (room is null) return null;

        var member = await _db.RoomMembers.FirstOrDefaultAsync(m => m.RoomId == room.Id && m.UserId == userId, ct);
        if (member is null) return null; // non-member: hide the room (404)

        var inRoom = await _db.Messages.AsNoTracking()
            .AnyAsync(m => m.Id == upToMessageId && m.RoomId == room.Id, ct);
        if (!inRoom)
            ThrowValidation("up_to_message_id", "Message not found in this room.");

        if (upToMessageId > (member.LastReadMessageId ?? 0))
        {
            member.LastReadMessageId = upToMessageId;
            await _db.SaveChangesAsync(ct);
        }

        var unread = await CountUnreadAsync(room.Id, userId, member.LastReadMessageId, ct);

        // Phase 1 item 2: read-receipts are filtered per recipient on the receive
        // side, in addition to the reader's send-side gate (Step 3 review item 1).
        // The read pointer/unread result above are unaffected either way.
        var sendReceipts = (await _db.UserSettings.AsNoTracking()
            .Where(s => s.UserId == userId)
            .Select(s => (bool?)s.ReadReceipts)
            .FirstOrDefaultAsync(ct)) ?? true;

        if (sendReceipts)
        {
            var username = await _db.Users.AsNoTracking()
                .Where(u => u.Id == userId).Select(u => u.Username).FirstOrDefaultAsync(ct);

            var memberIds = await _db.RoomMembers.AsNoTracking()
                .Where(m => m.RoomId == room.Id).Select(m => m.UserId).ToListAsync(ct);
            var optedOut = await _db.UserSettings.AsNoTracking()
                .Where(s => memberIds.Contains(s.UserId) && !s.ReadReceipts)
                .Select(s => s.UserId).ToListAsync(ct);
            var recipients = memberIds.Except(optedOut).ToList();

            if (recipients.Count > 0)
            {
                var frame = new
                {
                    type = "messages_read",
                    room_slug = room.Slug,
                    username,
                    up_to_message_id = member.LastReadMessageId ?? 0,
                    unread_count = unread,
                };
                var json = System.Text.Json.JsonSerializer.Serialize(frame, new System.Text.Json.JsonSerializerOptions
                {
                    PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower,
                    Converters = { new UtcDateTimeJsonConverter() },
                });
                await _roomConnections.SendToUsersInGroupAsync($"chat_{room.Slug}", recipients, json, ct);
            }
        }

        return new MarkReadResponseDto { UnreadCount = unread };
    }

    // Step 3 Part D: discover public rooms the caller has not joined yet.
    // Optional q matches name/description/tags (case-insensitive substring).
    // Order: newest first (CreatedAt desc, Id desc); keyset cursor like Part C.
    public async Task<DiscoverResponseDto> DiscoverAsync(long userId, string? q, string? cursor, int limit, CancellationToken ct)
    {
        limit = ClampLimit(limit);
        var after = DecodeCursor(cursor);
        var term = q?.Trim().ToLowerInvariant() ?? "";

        var query = _db.Rooms.AsNoTracking()
            .Where(r => r.RoomType == RoomTypes.Public && !r.RoomMembers.Any(m => m.UserId == userId));
        if (term.Length > 0)
        {
            query = query.Where(r => r.Name.ToLower().Contains(term)
                || (r.Description != null && r.Description.ToLower().Contains(term))
                || (r.Tags != null && r.Tags.ToLower().Contains(term)));
        }
        if (after is not null)
        {
            var (at, id) = after.Value;
            query = query.Where(r => r.CreatedAt < at || (r.CreatedAt == at && r.Id < id));
        }

        var pageRooms = await query
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.Id)
            .Take(limit + 1)
            .ToListAsync(ct);

        var hasMore = pageRooms.Count > limit;
        var page = hasMore ? pageRooms.Take(limit).ToList() : pageRooms;

        var items = new List<DiscoverRoomDto>();
        foreach (var room in page)
        {
            items.Add(new DiscoverRoomDto
            {
                Name = room.Name,
                Slug = room.Slug,
                Description = room.Description,
                Tags = ParseTags(room.Tags),
                MemberCount = await _db.RoomMembers.AsNoTracking().CountAsync(m => m.RoomId == room.Id, ct),
                MemberPreviews = await GetMemberPreviewsAsync(room.Id, userId, ct),
                CreatedAt = room.CreatedAt,
            });
        }

        return new DiscoverResponseDto
        {
            Items = items,
            NextCursor = hasMore && page.Count > 0 ? EncodeCursor(page[^1].CreatedAt, page[^1].Id) : null,
        };
    }

    // Step 3 Part E: paged member list (owner first, then joined-at, then username).
    // Cursor is the last returned username (usernames are unique).
    public async Task<DateTime?> SetMuteAsync(long userId, string slug, DateTime? until, CancellationToken ct)
    {
        // Phase 3C: melded into the caller's RoomMember row. Non-members (and
        // unknown slugs) get the same 404 as other room-scoped endpoints.
        var member = await _db.RoomMembers
            .FirstOrDefaultAsync(m => m.UserId == userId && m.Room.Slug == slug, ct)
            ?? throw new ApiErrorException(StatusCodes.Status404NotFound, "room not found");
        member.MutedUntil = until;
        await _db.SaveChangesAsync(ct);
        return until;
    }

    public async Task<RoomMembersResponseDto?> GetMembersAsync(long userId, string slug, string? cursor, int limit, CancellationToken ct)
    {
        limit = ClampLimit(limit);

        var room = await _access.GetAccessibleRoomBySlugAsync(userId, slug, ct);
        if (room is null) return null;

        var members = await _db.RoomMembers.AsNoTracking()
            .Include(m => m.User).ThenInclude(u => u.Profile)
            .Include(m => m.User).ThenInclude(u => u.Settings)
            .Where(m => m.RoomId == room.Id)
            .ToListAsync(ct);

        // Addendum B: hide non-discoverable non-contacts of the caller
        // (public rooms are viewable by non-members; rule applies to all callers).
        members = await FilterVisibleMembersAsync(members, userId, ct);

        var ordered = members
            .OrderBy(m => m.Role == RoomRoles.Owner ? 0 : 1)
            .ThenBy(m => m.JoinedAt)
            .ThenBy(m => m.User.Username)
            .ToList();

        var start = 0;
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            var idx = ordered.FindIndex(m => string.Equals(m.User.Username, cursor, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
                ThrowValidation("cursor", "Invalid cursor.");
            start = idx + 1;
        }

        var page = ordered.Skip(start).Take(limit + 1).ToList();
        var hasMore = page.Count > limit;
        if (hasMore) page = page.Take(limit).ToList();

        var items = page.Select(m => new RoomMemberDto
        {
            Username = m.User.Username,
            DisplayName = string.IsNullOrEmpty(m.User.DisplayName) ? m.User.Username : m.User.DisplayName,
            AvatarUrl = AvatarUrls.Of(m.User),
            Role = m.Role,
            JoinedAt = m.JoinedAt,
            IsOnline = string.Equals(m.User.Username, "robot", StringComparison.OrdinalIgnoreCase)
                ? false
                : m.UserId == userId
                ? (m.User.Profile?.IsOnline ?? false)
                : ((m.User.Settings?.ShowOnline ?? true) ? (bool?)(m.User.Profile?.IsOnline ?? false) : null),
        }).ToList();

        return new RoomMembersResponseDto
        {
            Items = items,
            NextCursor = hasMore && items.Count > 0 ? items[^1].Username : null,
        };
    }

    private async Task<int> CountUnreadAsync(long roomId, long userId, long? lastReadMessageId, CancellationToken ct)
        => await _db.Messages.AsNoTracking().CountAsync(
            m => m.RoomId == roomId && m.Id > (lastReadMessageId ?? 0) && m.SenderId != userId, ct);

    private async Task<LastMessagePreviewDto?> BuildLastMessagePreviewAsync(Room room, CancellationToken ct)
    {
        if (room.LastMessageId is null) return null;

        var message = await _db.Messages.AsNoTracking()
            .Include(m => m.Sender)
            .FirstOrDefaultAsync(m => m.Id == room.LastMessageId.Value && m.RoomId == room.Id, ct);
        if (message is null) return null;

        var attachments = await _db.MessageAttachments.AsNoTracking()
            .Include(a => a.File)
            .Where(a => a.MessageId == message.Id)
            .ToListAsync(ct);

        return BuildPreviewFrom(message, attachments);
    }

    private static LastMessagePreviewDto BuildPreviewFrom(Message message, List<MessageAttachment> attachments)
    {
        string kind;
        string preview;
        if (message.MessageType == "call_log")
        {
            kind = "call_log";
            preview = TruncatePreview(message.Content, 120);
        }
        else if (string.IsNullOrWhiteSpace(message.Content) && attachments.Any(a => a.Kind == AttachmentKind.Voice || (a.File != null && a.File.DetectedMime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))))
        {
            kind = "voice";
            preview = TruncatePreview(attachments[0].OriginalName, 120);
        }
        else if (string.IsNullOrWhiteSpace(message.Content) && attachments.Count > 0)
        {
            kind = "file";
            preview = TruncatePreview(attachments[0].OriginalName, 120);
        }
        else
        {
            kind = "text";
            preview = TruncatePreview(message.Content, 120);
        }

        return new LastMessagePreviewDto
        {
            Id = message.Id,
            Kind = kind,
            Preview = preview,
            SenderUsername = message.Sender?.Username ?? "",
            SenderDisplayName = message.Sender is not null && !string.IsNullOrEmpty(message.Sender.DisplayName)
                ? message.Sender.DisplayName
                : message.Sender?.Username ?? "",
            CreatedAt = message.Timestamp,
        };
    }

    private async Task<List<MemberPreviewDto>> GetMemberPreviewsAsync(long roomId, long userId, CancellationToken ct)
    {
        var members = await _db.RoomMembers.AsNoTracking()
            .Include(m => m.User).ThenInclude(u => u.Profile)
            .Include(m => m.User).ThenInclude(u => u.Settings)
            .Where(m => m.RoomId == roomId)
            .OrderBy(m => m.JoinedAt)
            .ThenBy(m => m.User.Username)
            .ToListAsync(ct);

        // Step 3 review: non-members (e.g. discover) don't see non-discoverable
        // non-contact members.
        members = await FilterVisibleMembersAsync(members, userId, ct);

        var selected = members.Where(m => m.UserId != userId).Take(3).ToList();
        if (selected.Count == 0)
            selected = members.Take(3).ToList();

        return selected.Select(m => new MemberPreviewDto
        {
            Username = m.User.Username,
            DisplayName = string.IsNullOrEmpty(m.User.DisplayName) ? m.User.Username : m.User.DisplayName,
            AvatarUrl = AvatarUrls.Of(m.User),
        }).ToList();
    }

    private async Task<PeerDto?> GetPeerAsync(long roomId, long userId, CancellationToken ct)
    {
        var member = await _db.RoomMembers.AsNoTracking()
            .Include(m => m.User).ThenInclude(u => u.Profile)
            .Include(m => m.User).ThenInclude(u => u.Settings)
            .FirstOrDefaultAsync(m => m.RoomId == roomId && m.UserId != userId, ct);
        if (member is null) return null;

        var showOnline = member.User.Settings?.ShowOnline ?? true;
        return new PeerDto
        {
            Username = member.User.Username,
            DisplayName = string.IsNullOrEmpty(member.User.DisplayName) ? member.User.Username : member.User.DisplayName,
            AvatarUrl = AvatarUrls.Of(member.User),
            IsOnline = showOnline ? (string.Equals(member.User.Username, "robot", StringComparison.OrdinalIgnoreCase) ? false : member.User.Profile?.IsOnline ?? false) : null,
        };
    }

    // Builds a RoomListItemDto for a (no-tracking) room entity from the caller's POV.
    private async Task<RoomListItemDto> BuildListItemAsync(long userId, Room room, CancellationToken ct)
    {
        var member = await _db.RoomMembers.AsNoTracking()
            .FirstOrDefaultAsync(m => m.RoomId == room.Id && m.UserId == userId, ct);

        var isDirect = room.RoomType == RoomTypes.Direct;
        PeerDto? peer = null;
        var name = room.Name;
        if (isDirect)
        {
            peer = await GetPeerAsync(room.Id, userId, ct);
            name = peer?.Username ?? room.Name;
        }

        return new RoomListItemDto
        {
            Id = room.Id,
            Name = name,
            Slug = room.Slug,
            Type = room.RoomType,
            Description = room.Description,
            AvatarUrl = AvatarUrls.Of(room),
            Tags = ParseTags(room.Tags),
            CreatedAt = room.CreatedAt,
            MemberCount = await _db.RoomMembers.AsNoTracking().CountAsync(m => m.RoomId == room.Id, ct),
            Role = member?.Role ?? RoomRoles.Member,
            LastMessage = await BuildLastMessagePreviewAsync(room, ct),
            LastMessageAt = room.LastMessageAt,
            UnreadCount = member is null ? 0 : await CountUnreadAsync(room.Id, userId, member.LastReadMessageId, ct),
            Muted = member?.MutedUntil is { } mutedUntil && mutedUntil > DateTime.UtcNow,
            Peer = peer,
            MemberPreviews = isDirect ? new List<MemberPreviewDto>() : await GetMemberPreviewsAsync(room.Id, userId, ct),
        };
    }

    // ---------------------------- Robot room ----------------------------

    private static readonly string RobotUsername = "robot";

    private async Task<User> GetOrCreateBotUserAsync(CancellationToken ct)
    {
        var bot = await _db.Users.FirstOrDefaultAsync(u => u.NormalizedUsername == RobotUsername.ToUpperInvariant(), ct);
        if (bot is not null) return bot;

        bot = new User
        {
            Username = RobotUsername,
            NormalizedUsername = RobotUsername.ToUpperInvariant(),
            Email = "robot@chatroom.local",
            NormalizedEmail = "ROBOT@CHATROOM.LOCAL",
            Password = "",
            IsActive = true,
            IsSuperuser = false,
            IsStaff = false,
            DateJoined = DateTime.UtcNow,
            DisplayName = "Robot",
        };
        _db.Users.Add(bot);
        await _db.SaveChangesAsync(ct);
        return bot;
    }

    public async Task<RoomDto?> EnsureRobotRoomAsync(long userId, CancellationToken ct)
    {
        // Only create/show the robot room when the toggle is on.
        var settings = await _db.UserSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.UserId == userId, ct);
        var robotEnabled = settings?.RobotEnabled ?? true;
        if (!robotEnabled) return null;

        var bot = await GetOrCreateBotUserAsync(ct);

        var min = Math.Min(userId, bot.Id);
        var max = Math.Max(userId, bot.Id);
        var pairKey = $"{min}:{max}";
        var slug = $"direct-{min}-{max}";

        // Idempotent: return existing robot room if it already exists.
        var existing = await _db.Rooms.AsNoTracking()
            .FirstOrDefaultAsync(r => r.PairKey == pairKey && r.RoomType == RoomTypes.Direct, ct);
        if (existing is not null)
            return await GetDtoByIdAsync(userId, existing.Id, ct);

        ThrowIfRoomFull(2);

        var now = DateTime.UtcNow;
        var room = new Room
        {
            Name = slug,
            Slug = slug,
            CreatedAt = now,
            RoomType = RoomTypes.Direct,
            PairKey = pairKey,
            CreatedBy = userId,
        };
        room.RoomMembers.Add(new RoomMember { UserId = userId, Role = RoomRoles.Member, JoinedAt = now });
        room.RoomMembers.Add(new RoomMember { UserId = bot.Id, Role = RoomRoles.Owner, JoinedAt = now });

        _db.Rooms.Add(room);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            _db.ChangeTracker.Clear();
            var again = await _db.Rooms.AsNoTracking()
                .FirstOrDefaultAsync(r => r.PairKey == pairKey && r.RoomType == RoomTypes.Direct, ct);
            if (again is not null)
                return await GetDtoByIdAsync(userId, again.Id, ct);
            throw;
        }

        // Seed a greeting from the Robot (silent until AI is wired).
        var greeting = new Message
        {
            RoomId = room.Id,
            SenderId = bot.Id,
            Content = "Hello! I'm your Robot assistant. I can tell you about ChatRoom's features — rooms, direct messages, calls, files, voice notes, and more. Ask me anything!",
            Timestamp = now,
            MessageType = "text",
        };
        _db.Messages.Add(greeting);
        room.LastMessageId = greeting.Id;
        room.LastMessageAt = greeting.Timestamp;
        await _db.SaveChangesAsync(ct);

        return await GetDtoByIdAsync(userId, room.Id, ct);
    }

    public async Task<bool> IsRobotRoomAsync(long userId, long roomId, CancellationToken ct)
    {
        var room = await _db.Rooms.AsNoTracking()
            .Include(r => r.RoomMembers).ThenInclude(m => m.User)
            .FirstOrDefaultAsync(r => r.Id == roomId, ct);
        if (room is null || room.RoomType != RoomTypes.Direct) return false;
        return room.RoomMembers.Any(m => m.User.NormalizedUsername == RobotUsername.ToUpperInvariant());
    }
}

// ============================ MESSAGES ============================

public interface IMessagesService
{
    Task<List<MessageDto>> ListAsync(long userId, string slug, long? beforeId, CancellationToken ct);
    // Phase 2: forward history pagination (?after_id=&limit=), ascending.
    Task<(List<MessageDto> Items, bool HasMore)> ListAfterAsync(long userId, string slug, long afterId, int limit, CancellationToken ct);
    Task<(int Status, object Body)> DeleteAsync(long userId, long messageId, bool forEveryone = false, CancellationToken ct = default);
    Task<(int Status, object Body)> SpeakAsync(long userId, long messageId, CancellationToken ct);
    Task<(int Status, object Body)> TranslateAsync(long userId, long messageId, string language, CancellationToken ct);
}

public class MessagesService : IMessagesService
{
    private readonly AppDbContext _db;
    private readonly IRoomAccessService _access;
    private readonly IRoomConnectionManager _manager;
    private readonly IRobotService _robot;
    private readonly IFileStorage _storage;
    public MessagesService(AppDbContext db, IRoomAccessService access, IRoomConnectionManager manager, IRobotService robot, IFileStorage storage)
    {
        _db = db;
        _access = access;
        _manager = manager;
        _robot = robot;
        _storage = storage;
    }

    public async Task<List<MessageDto>> ListAsync(long userId, string slug, long? beforeId, CancellationToken ct)
    {
        var room = await _access.GetAccessibleRoomBySlugAsync(userId, slug, ct);
        if (room is null)
        {
            // Keep Django's behavior for an unknown slug (empty list), but hide existing
            // private/direct rooms behind a 404.
            var exists = await _db.Rooms.AsNoTracking().AnyAsync(r => r.Slug == slug, ct);
            if (exists) throw new ApiErrorException(StatusCodes.Status404NotFound, "Not found.");
            return new List<MessageDto>();
        }

        var query = _db.Messages.AsNoTracking().Where(m => m.RoomId == room.Id);
        if (userId > 0)
            query = query.Where(m => !_db.UserHiddenMessages.Any(h => h.UserId == userId && h.MessageId == m.Id));
        return await MessageQueries.ProjectAsync(_db, query, take: 30, beforeId, ct, viewerId: userId);
    }

    public async Task<(List<MessageDto> Items, bool HasMore)> ListAfterAsync(long userId, string slug, long afterId, int limit, CancellationToken ct)
    {
        var room = await _access.GetAccessibleRoomBySlugAsync(userId, slug, ct);
        if (room is null)
        {
            var exists = await _db.Rooms.AsNoTracking().AnyAsync(r => r.Slug == slug, ct);
            if (exists) throw new ApiErrorException(StatusCodes.Status404NotFound, "Not found.");
            return (new List<MessageDto>(), false);
        }

        var take = Math.Clamp(limit, 1, 100);
        var ids = await _db.Messages.AsNoTracking()
            .Where(m => m.RoomId == room.Id && m.Id > afterId)
            .Where(m => userId <= 0 || !_db.UserHiddenMessages.Any(h => h.UserId == userId && h.MessageId == m.Id))
            .OrderBy(m => m.Id)
            .Select(m => m.Id)
            .Take(take + 1)
            .ToListAsync(ct);
        var hasMore = ids.Count > take;
        var pageIds = hasMore ? ids.Take(take).ToList() : ids;
        if (pageIds.Count == 0) return (new List<MessageDto>(), false);

        var query = _db.Messages.AsNoTracking().Where(m => pageIds.Contains(m.Id));
        var items = await MessageQueries.ProjectAsync(_db, query, take: take, beforeId: null, ct, viewerId: userId);
        return (items, hasMore);
    }

    public async Task<(int Status, object Body)> DeleteAsync(long userId, long messageId, bool forEveryone = false, CancellationToken ct = default)
    {
        var message = await _db.Messages.FirstOrDefaultAsync(m => m.Id == messageId, ct);
        // Idempotent: touching an already-gone message changes nothing (condition 3).
        if (message is null)
            return (StatusCodes.Status200OK, new { message = "deleted" });

        // Any room participant may hide a message from their own timeline;
        // the message stays intact for everyone else.
        var isMember = await _db.RoomMembers.AsNoTracking()
            .AnyAsync(rm => rm.RoomId == message.RoomId && rm.UserId == userId, ct);
        if (!isMember)
            throw new ApiErrorException(StatusCodes.Status403Forbidden, "not in this room");

        if (!forEveryone)
        {
            var already = await _db.UserHiddenMessages.AsNoTracking()
                .AnyAsync(h => h.UserId == userId && h.MessageId == messageId, ct);
            if (!already)
            {
                _db.UserHiddenMessages.Add(new UserHiddenMessage { UserId = userId, MessageId = messageId });
                await _db.SaveChangesAsync(ct);
            }
            return (StatusCodes.Status200OK, new { message = "hidden" });
        }

        // Delete for everyone: sender only, hard delete + broadcast.
        if (message.SenderId != userId)
            throw new ApiErrorException(StatusCodes.Status403Forbidden, "not your message");

        var room = await _db.Rooms.FirstOrDefaultAsync(r => r.Id == message.RoomId, ct) ?? message.Room;
        var attachments = await _db.MessageAttachments.Where(a => a.MessageId == messageId).ToListAsync(ct);

        await using var tx = await _db.Database.BeginTransactionAsync(ct);

        foreach (var att in attachments)
        {
            // Single atomic conditional UPDATE. The statement itself takes the row lock,
            // so it serializes with a concurrent dedup hit that clears zero_since (no
            // separate SELECT ... FOR UPDATE needed, which Npgsql EF can't compose).
            // GREATEST on PostgreSQL, MAX on SQLite; both floor ref_count at 0 and
            // maintain zero_since (set when it reaches 0, cleared while above 0).
            var floor = _db.Database.IsNpgsql() ? "GREATEST" : "MAX";
            await _db.Database.ExecuteSqlRawAsync(
                $"UPDATE stored_files SET ref_count = {floor}(ref_count - 1, 0), " +
                $"zero_since = CASE WHEN {floor}(ref_count - 1, 0) = 0 THEN {{1}} ELSE NULL END WHERE id = {{0}}",
                new object[] { att.FileId, DateTime.UtcNow }, ct);
        }

        try
        {
            _db.MessageAttachments.RemoveRange(attachments);
            _db.Messages.Remove(message);
            await _db.SaveChangesAsync(ct);

            // Step 3: keep the room's last-message pointer on the latest remaining
            // message (same transaction; null when the room is now empty).
            if (room is not null)
            {
                var latest = await _db.Messages.AsNoTracking()
                    .Where(m => m.RoomId == room.Id)
                    .OrderByDescending(m => m.Timestamp)
                    .ThenByDescending(m => m.Id)
                    .Select(m => new { m.Id, m.Timestamp })
                    .FirstOrDefaultAsync(ct);
                room.LastMessageId = latest?.Id;
                room.LastMessageAt = latest?.Timestamp;
                await _db.SaveChangesAsync(ct);
            }

            await tx.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A concurrent request already deleted this message/its attachments.
            // Delete is idempotent (condition 3): treat the race as success.
            await tx.RollbackAsync(ct);
            return (StatusCodes.Status200OK, new { message = "deleted" });
        }

        await _manager.BroadcastAsync($"chat_{room.Slug}",
            System.Text.Json.JsonSerializer.Serialize(new { type = "message_deleted", message_id = messageId }), ct);

        return (StatusCodes.Status200OK, new { message = "deleted" });
    }

    /// <summary>
    /// Generates a voice note (TTS) for an existing robot message and attaches it.
    /// Only works if the message is from the robot user and the caller is in the room.
    /// </summary>
    public async Task<(int Status, object Body)> SpeakAsync(long userId, long messageId, CancellationToken ct)
    {
        var message = await _db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == messageId, ct);
        if (message is null)
            throw new ApiErrorException(StatusCodes.Status404NotFound, "message not found");

        var isMember = await _db.RoomMembers.AsNoTracking()
            .AnyAsync(rm => rm.RoomId == message.RoomId && rm.UserId == userId, ct);
        if (!isMember)
            throw new ApiErrorException(StatusCodes.Status403Forbidden, "not in this room");

        // Only robot messages can be spoken
        var robotUser = await _db.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.NormalizedUsername == "ROBOT", ct);
        if (robotUser is null || message.SenderId != robotUser.Id)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "only robot messages can be spoken");

        var roomSlug = await _db.Rooms.AsNoTracking()
            .Where(r => r.Id == message.RoomId)
            .Select(r => r.Slug)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrEmpty(roomSlug))
            throw new ApiErrorException(StatusCodes.Status404NotFound, "room not found");

        // Check if already has a voice attachment
        var existingVoice = await _db.MessageAttachments
            .Where(a => a.MessageId == messageId && a.Kind == AttachmentKind.Voice)
            .Select(a => a.FileId)
            .FirstOrDefaultAsync(ct);
        if (existingVoice > 0)
        {
            var attDto = await _db.MessageAttachments
                .Where(a => a.MessageId == messageId && a.Kind == AttachmentKind.Voice)
                .Join(_db.StoredFiles, a => a.FileId, f => f.Id, (a, f) => new { a, f })
                .Select(x => new Dtos.AttachmentDto
                {
                    Id = x.a.Id,
                    Name = x.a.OriginalName,
                    Size = x.f.Size,
                    Mime = x.f.DetectedMime,
                    Kind = x.a.Kind,
                    Meta = null,
                })
                .FirstAsync(ct);
            return (StatusCodes.Status200OK, new { attachment = attDto });
        }

        // Generate TTS
        var audioBytes = await _robot.GetSpeechAsync(message.Content, ct);
        if (audioBytes is null || audioBytes.Length == 0)
            return (StatusCodes.Status502BadGateway, new { message = "tts unavailable" });

        string sha256;
        using (var sha = System.Security.Cryptography.SHA256.Create())
        {
            sha256 = Convert.ToHexString(sha.ComputeHash(audioBytes));
        }

        // Reuse an identical verified StoredFile if one already exists (dedupe).
        var existingFile = await _db.StoredFiles.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Sha256 == sha256 && s.Size == audioBytes.Length && s.Status == StoredFileStatus.Verified, ct);

        StoredFile stored;
        if (existingFile is not null)
        {
            stored = existingFile;
        }
        else
        {
            var key = $"robot-tts/{messageId}.wav";
            await _storage.PutObjectAsync(key, audioBytes, "audio/wav", ct);

            stored = new StoredFile
            {
                Sha256 = sha256,
                Size = audioBytes.Length,
                DetectedMime = "audio/wav",
                StorageKey = key,
                Status = StoredFileStatus.Verified,
                RefCount = 1,
                ZeroSince = null,
                CreatedAt = DateTime.UtcNow,
            };
            _db.StoredFiles.Add(stored);
            await _db.SaveChangesAsync(ct);
        }

        var att = new MessageAttachment
        {
            MessageId = messageId,
            FileId = stored.Id,
            OriginalName = "robot_reply.wav",
            Kind = AttachmentKind.Voice,
            Meta = null,
        };
        _db.MessageAttachments.Add(att);
        await _db.SaveChangesAsync(ct);

        var attachmentDto = new Dtos.AttachmentDto
        {
            Id = att.Id,
            Name = att.OriginalName,
            Size = stored.Size,
            Mime = stored.DetectedMime,
            Kind = att.Kind,
            Meta = null,
        };

        // Broadcast voice_ready so all clients can add the attachment
        await _manager.BroadcastAsync($"chat_{roomSlug}",
            System.Text.Json.JsonSerializer.Serialize(new { type = "voice_ready", message_id = messageId, attachment = attachmentDto },
                new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower }), ct);

        return (StatusCodes.Status200OK, new { attachment = attachmentDto });
    }

    // POST /api/chat/messages/{id}/translate
    // Translates a robot message's text on demand. Body: { "language": "ur" | "hi" | "pa" }
    public async Task<(int Status, object Body)> TranslateAsync(long userId, long messageId, string language, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(language))
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "language is required");

        var message = await _db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == messageId, ct);
        if (message is null)
            throw new ApiErrorException(StatusCodes.Status404NotFound, "message not found");

        var isMember = await _db.RoomMembers.AsNoTracking()
            .AnyAsync(rm => rm.RoomId == message.RoomId && rm.UserId == userId, ct);
        if (!isMember)
            throw new ApiErrorException(StatusCodes.Status403Forbidden, "not in this room");

        var robotUser = await _db.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.NormalizedUsername == "ROBOT", ct);
        if (robotUser is null || message.SenderId != robotUser.Id)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "only robot messages can be translated");

        if (string.IsNullOrWhiteSpace(message.Content))
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "message has no text to translate");

        var translated = await _robot.TranslateAsync(message.Content, language, ct);
        if (translated is null)
            return (StatusCodes.Status502BadGateway, new { message = "translation unavailable" });

        return (StatusCodes.Status200OK, new { text = translated });
    }
}

// ============================ REACTIONS ============================

public interface IReactionsService
{
    Task<(int Status, object Body)> ToggleAsync(long messageId, long userId, string? emoji, CancellationToken ct);
}

public class ReactionsService : IReactionsService
{
    private readonly AppDbContext _db;
    private readonly IRoomAccessService _access;
    private readonly ReactionsOptions _reactionsOptions;
    public ReactionsService(AppDbContext db, IRoomAccessService access, IOptions<ReactionsOptions>? reactionsOptions = null)
    {
        _db = db;
        _access = access;
        _reactionsOptions = reactionsOptions?.Value ?? new ReactionsOptions();
    }

    public async Task<(int Status, object Body)> ToggleAsync(long messageId, long userId, string? emoji, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(emoji))
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "emoji is required");

        // Phase 1 item 7: emoji allowlist.
        if (!_reactionsOptions.Allowed.Contains(emoji))
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "emoji_not_allowed");

        var message = await _db.Messages.FirstOrDefaultAsync(m => m.Id == messageId, ct);
        if (message is null)
            throw new ApiErrorException(StatusCodes.Status404NotFound, "message not found");

        // Must be able to access the message's room (private/direct => member only).
        if (!await _access.CanAccessAsync(userId, message.RoomId, ct))
            throw new ApiErrorException(StatusCodes.Status404NotFound, "message not found");

        var existing = await _db.MessageReactions
            .FirstOrDefaultAsync(r => r.MessageId == messageId && r.UserId == userId && r.Emoji == emoji, ct);

        if (existing is not null)
        {
            _db.MessageReactions.Remove(existing);
            await _db.SaveChangesAsync(ct);
            return (StatusCodes.Status200OK, new { message = "reaction removed" });
        }

        var reaction = new MessageReaction
        {
            MessageId = messageId,
            UserId = userId,
            Emoji = emoji,
            CreatedAt = DateTime.UtcNow,
        };
        _db.MessageReactions.Add(reaction);
        await _db.SaveChangesAsync(ct);

        // Phase 3C: notify the message sender (suppressed for self/blocked/muted/
        // mentions-only recipients, mirroring the WebSocket path).
        if (message.SenderId != userId
            && !await BlocksService.IsBlockedEitherWayAsync(_db, userId, message.SenderId, ct))
        {
            var recipientMember = await _db.RoomMembers.AsNoTracking()
                .Where(m => m.RoomId == message.RoomId && m.UserId == message.SenderId)
                .Select(m => new { m.MutedUntil })
                .FirstOrDefaultAsync(ct);
            var muted = recipientMember?.MutedUntil is { } mu && mu > DateTime.UtcNow;
            var mentionsOnly = (await _db.UserSettings.AsNoTracking()
                .Where(s => s.UserId == message.SenderId).Select(s => (bool?)s.NotifyMentionsOnly)
                .FirstOrDefaultAsync(ct)) ?? false;
            if (!muted && !mentionsOnly)
            {
                var reactorName = await _db.Users.AsNoTracking()
                    .Where(u => u.Id == userId).Select(u => u.Username).FirstOrDefaultAsync(ct) ?? "";
                var slug = await _db.Rooms.AsNoTracking()
                    .Where(r => r.Id == message.RoomId).Select(r => r.Slug).FirstOrDefaultAsync(ct) ?? "";
                _db.Notifications.Add(NotificationFactory.Create(
                    message.SenderId, userId, Notification.TypeReaction,
                    $"{reactorName} reacted {emoji} to your message", message.RoomId,
                    new { room_slug = slug, message_id = messageId, emoji }));
                await _db.SaveChangesAsync(ct);
            }
        }

        var dto = new MessageReactionDto
        {
            Id = reaction.Id,
            Message = reaction.MessageId,
            User = reaction.UserId,
            Username = (await _db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, ct)).Username,
            Emoji = reaction.Emoji,
            CreatedAt = reaction.CreatedAt,
        };
        return (StatusCodes.Status201Created, dto);
    }
}

// ============================ NOTIFICATIONS ============================

// Phase 3C factory: every new notification sets Type + legacy NotifType in sync,
// the actor, and a serialized jsonb payload.
public static class NotificationFactory
{
    public static readonly System.Text.Json.JsonSerializerOptions PayloadOptions = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower,
    };

    public static string PayloadJson(object payload) =>
        System.Text.Json.JsonSerializer.Serialize(payload, PayloadOptions);

    public static Notification Create(long recipientId, long actorId, string type, string preview, long? roomId, object? payload)
    {
        var truncated = preview.Length > 200 ? preview[..200] : preview;
        return new Notification
        {
            RecipientId = recipientId,
            SenderId = actorId,
            ActorId = actorId,
            Type = type,
            NotifType = type,
            Preview = truncated,
            RoomId = roomId,
            Payload = payload is null ? null : PayloadJson(payload),
            IsRead = false,
            ReadAt = null,
            CreatedAt = DateTime.UtcNow,
        };
    }
}

public interface INotificationsService
{
    Task<List<NotificationDto>> ListUnreadAsync(long userId, CancellationToken ct);
    Task<NotificationListResponseDto> ListPagedAsync(long userId, string? cursor, int limit, bool unreadOnly, CancellationToken ct);
    Task<NotificationDto> MarkReadAsync(long userId, long notificationId, CancellationToken ct);
    Task DeleteAsync(long userId, long notificationId, CancellationToken ct);
    Task<int> ClearAsync(long userId, CancellationToken ct);
    Task MarkAllReadAsync(long userId, CancellationToken ct);
    Task<int> UnreadCountAsync(long userId, CancellationToken ct);
}

public class NotificationsService : INotificationsService
{
    private readonly AppDbContext _db;
    public NotificationsService(AppDbContext db) => _db = db;

    // A notification is only visible if its room is accessible to the user
    // (null room => legacy notification, always visible to its recipient).
    // This predicate is translatable to SQL so it runs in the database.
    private static IQueryable<Notification> Accessible(IQueryable<Notification> q, long userId) =>
        q.Where(n => n.Room == null
                  || n.Room.RoomType == RoomTypes.Public
                  || n.Room.RoomMembers.Any(u => u.UserId == userId));

    private static NotificationDto Map(Notification n)
    {
        System.Text.Json.JsonElement? payload = null;
        if (!string.IsNullOrWhiteSpace(n.Payload))
        {
            try { payload = System.Text.Json.JsonDocument.Parse(n.Payload).RootElement.Clone(); }
            catch (System.Text.Json.JsonException) { payload = null; }
        }
        if (payload is null && n.Type == Notification.TypeMessage)
        {
            // Legacy rows (and pre-migration test data) coalesce to count=1.
            payload = System.Text.Json.JsonDocument.Parse("{\"count\":1}").RootElement.Clone();
        }
        return new NotificationDto
        {
            Id = n.Id,
            SenderUsername = n.Sender?.Username ?? "",
            SenderAvatarUrl = n.Sender is null ? "" : AvatarUrls.Of(n.Sender),
            NotifType = n.NotifType,
            Preview = n.Preview,
            RoomSlug = n.Room?.Slug,
            IsRead = n.IsRead,
            CreatedAt = n.CreatedAt,
            Type = string.IsNullOrEmpty(n.Type) ? n.NotifType : n.Type,
            Payload = payload,
            ActorId = n.ActorId ?? n.SenderId,
            ActorUsername = n.Actor?.Username ?? n.Sender?.Username,
            ReadAt = n.ReadAt,
        };
    }

    private IQueryable<Notification> WithRelations() => _db.Notifications.AsNoTracking()
        .Include(n => n.Sender).ThenInclude(u => u!.Profile).Include(n => n.Actor).Include(n => n.Room);

    public async Task<List<NotificationDto>> ListUnreadAsync(long userId, CancellationToken ct)
    {
        var rows = await Accessible(WithRelations()
            .Where(n => n.RecipientId == userId && !n.IsRead), userId)
            .OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id)
            .ToListAsync(ct);
        return rows.Select(Map).ToList();
    }

    public async Task<NotificationListResponseDto> ListPagedAsync(long userId, string? cursor, int limit, bool unreadOnly, CancellationToken ct)
    {
        var take = Math.Clamp(limit, 1, 100);
        var query = Accessible(WithRelations().Where(n => n.RecipientId == userId), userId);
        if (unreadOnly)
            query = query.Where(n => !n.IsRead);

        if (!string.IsNullOrEmpty(cursor) && TryDecodeCursor(cursor, out var ticks, out var id))
        {
            // Compare DateTime values (like the rooms cursor), not .Ticks —
            // EF's SQLite Ticks translation loses precision.
            var at = new DateTime(ticks, DateTimeKind.Utc);
            query = query.Where(n => n.CreatedAt < at || (n.CreatedAt == at && n.Id < id));
        }

        var rows = await query
            .OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id)
            .Take(take + 1)
            .ToListAsync(ct);

        var hasMore = rows.Count > take;
        var page = hasMore ? rows.Take(take).ToList() : rows;
        return new NotificationListResponseDto
        {
            Items = page.Select(Map).ToList(),
            NextCursor = hasMore && page.Count > 0
                ? Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{page[^1].CreatedAt.Ticks}:{page[^1].Id}"))
                : null,
        };
    }

    private static bool TryDecodeCursor(string cursor, out long ticks, out long id)
    {
        ticks = 0; id = 0;
        try
        {
            var raw = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            var parts = raw.Split(':');
            return parts.Length == 2 && long.TryParse(parts[0], out ticks) && long.TryParse(parts[1], out id);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public async Task<NotificationDto> MarkReadAsync(long userId, long notificationId, CancellationToken ct)
    {
        var row = await _db.Notifications
            .Include(n => n.Sender).Include(n => n.Actor).Include(n => n.Room)
            .FirstOrDefaultAsync(n => n.Id == notificationId && n.RecipientId == userId, ct)
            ?? throw new ApiErrorException(StatusCodes.Status404NotFound, "notification_not_found");
        if (!row.IsRead)
        {
            row.IsRead = true;
            row.ReadAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }
        return Map(row);
    }

    public async Task DeleteAsync(long userId, long notificationId, CancellationToken ct)
    {
        var row = await _db.Notifications
            .FirstOrDefaultAsync(n => n.Id == notificationId && n.RecipientId == userId, ct)
            ?? throw new ApiErrorException(StatusCodes.Status404NotFound, "notification_not_found");
        _db.Notifications.Remove(row);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<int> ClearAsync(long userId, CancellationToken ct) =>
        await _db.Notifications.Where(n => n.RecipientId == userId).ExecuteDeleteAsync(ct);

    public async Task MarkAllReadAsync(long userId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        await _db.Notifications
            .Where(n => n.RecipientId == userId && !n.IsRead)
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.IsRead, true)
                .SetProperty(n => n.ReadAt, now), ct);
    }

    public Task<int> UnreadCountAsync(long userId, CancellationToken ct)
        => Accessible(_db.Notifications.Where(n => n.RecipientId == userId && !n.IsRead), userId)
            .CountAsync(ct);
}

// ============================ PROFILE ============================

public interface IProfileService
{
    Task<UserProfileDto?> GetAsync(string username, long? viewerId, CancellationToken ct);
    Task<UserProfileDto?> GetMeAsync(long userId, CancellationToken ct);
    Task<UserProfileDto?> UpdateMeAsync(long userId, UpdateProfileRequest req, CancellationToken ct);
    Task<bool> DeleteAvatarAsync(long userId, CancellationToken ct);
}

public class ProfileService : IProfileService
{
    private readonly AppDbContext _db;
    private readonly IFileService _files;
    private readonly IThumbnailService _thumbnails;
    private readonly IServiceScopeFactory _scopeFactory;
    public ProfileService(AppDbContext db, IFileService files, IThumbnailService thumbnails, IServiceScopeFactory scopeFactory)
    {
        _db = db;
        _files = files;
        _thumbnails = thumbnails;
        _scopeFactory = scopeFactory;
    }

    public async Task<UserProfileDto?> GetAsync(string username, long? viewerId, CancellationToken ct)
    {
        var p = await _db.UserProfiles.AsNoTracking()
            .Include(p => p.User)
                .ThenInclude(u => u.Settings)
            .FirstOrDefaultAsync(p => p.User.Username == username, ct);
        if (p is null) return null;

        // Phase 1 item 1: gate the full profile. Self always sees it; others need
        // discoverable=true, a shared direct room (contact), or any shared room.
        // Otherwise 404 (controller). Exact-username SEARCH is unaffected and still
        // returns the minimal {id, username, display_name, avatar} result.
        if (viewerId is null || viewerId.Value != p.UserId)
        {
            var discoverable = p.User.Settings?.Discoverable ?? true;
            if (!discoverable && viewerId is not null)
            {
                var targetId = p.UserId;
                var viewer = viewerId.Value;
                var sharesRoom = await _db.RoomMembers.AsNoTracking().AnyAsync(m =>
                    m.UserId == viewer &&
                    _db.RoomMembers.Any(other => other.RoomId == m.RoomId && other.UserId == targetId), ct);
                if (!sharesRoom) return null;
            }
            else if (!discoverable)
            {
                return null;
            }
        }

        return Map(p, viewerId);
    }

    public async Task<UserProfileDto?> GetMeAsync(long userId, CancellationToken ct)
    {
        var p = await _db.UserProfiles.AsNoTracking()
            .Include(p => p.User)
                .ThenInclude(u => u.Settings)
            .FirstOrDefaultAsync(p => p.UserId == userId, ct);
        return p is null ? null : Map(p, userId);
    }

    public async Task<UserProfileDto?> UpdateMeAsync(long userId, UpdateProfileRequest req, CancellationToken ct)
    {
        var p = await _db.UserProfiles
            .Include(p => p.User)
            .FirstOrDefaultAsync(p => p.UserId == userId, ct);
        if (p is null) return null;

        var user = p.User;

        // Validate and update display_name
        if (req.DisplayName is not null)
        {
            var displayName = req.DisplayName.Trim();
            if (displayName.Length == 0 || displayName.Length > 40)
                throw new ValidationException(new Dictionary<string, string[]>
                {
                    ["display_name"] = new[] { "display_name must be 1-40 characters" }
                });
            // Check for control characters
            if (displayName.Any(char.IsControl))
                throw new ValidationException(new Dictionary<string, string[]>
                {
                    ["display_name"] = new[] { "display_name cannot contain control characters" }
                });
            user.DisplayName = displayName;
        }

        // Validate and update username
        if (req.Username is not null)
        {
            var username = req.Username.Trim().ToLowerInvariant();
            if (username.Length < 3 || username.Length > 24)
                throw new ValidationException(new Dictionary<string, string[]>
                {
                    ["username"] = new[] { "username must be 3-24 characters" }
                });
            if (!username.All(c => char.IsLetterOrDigit(c) || c == '_'))
                throw new ValidationException(new Dictionary<string, string[]>
                {
                    ["username"] = new[] { "username can only contain letters, numbers, and underscore" }
                });

            // Unchanged username: no validation, no cooldown, no re-stamp.
            // (Clients routinely echo the current username on every save.)
            if (!string.Equals(username, user.Username, StringComparison.OrdinalIgnoreCase))
            {
                // Check uniqueness (case-insensitive)
                var normalized = username;
                if (await _db.Users.AnyAsync(u => u.NormalizedUsername == normalized && u.Id != userId, ct))
                    throw new ApiErrorException(StatusCodes.Status409Conflict, "username_taken");

                // Check 30-day limit
                if (user.UsernameChangedAt is not null)
                {
                    var daysSinceChange = (DateTime.UtcNow - user.UsernameChangedAt.Value).TotalDays;
                    if (daysSinceChange < 30)
                    {
                        var daysRemaining = (int)Math.Ceiling(30 - daysSinceChange);
                        throw new ValidationException(new Dictionary<string, string[]>
                        {
                            ["username"] = new[] { $"username can only be changed once every 30 days. Try again in {daysRemaining} day(s)." }
                        });
                    }
                }

                user.Username = username;
                user.NormalizedUsername = normalized;
                user.UsernameChangedAt = DateTime.UtcNow;
            }
        }

        if (req.Bio is not null)
        {
            var bio = req.Bio.Trim();
            if (bio.Length > 90)
                throw new ValidationException(new Dictionary<string, string[]>
                {
                    ["bio"] = new[] { "bio must be at most 90 characters" }
                });
            p.Bio = bio;
        }

        // Handle avatar file ID
        if (req.AvatarFileId is not null)
        {
            var fileId = req.AvatarFileId.Value;
            var file = await _db.StoredFiles.FirstOrDefaultAsync(f => f.Id == fileId, ct);
            if (file is null)
                throw new ValidationException(new Dictionary<string, string[]>
                {
                    ["avatar_file_id"] = new[] { "file not found" }
                });

            // Verify ownership
            var upload = await _db.FileUploads.FirstOrDefaultAsync(u => u.FileId == fileId && u.UserId == userId, ct);
            if (upload is null)
                throw new ValidationException(new Dictionary<string, string[]>
                {
                    ["avatar_file_id"] = new[] { "file does not belong to you" }
                });

            // Verify it's an image
            if (!file.DetectedMime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                throw new ValidationException(new Dictionary<string, string[]>
                {
                    ["avatar_file_id"] = new[] { "file must be an image" }
                });

            // Verify size < 5MB
            if (file.Size > 5 * 1024 * 1024)
                throw new ValidationException(new Dictionary<string, string[]>
                {
                    ["avatar_file_id"] = new[] { "file must be under 5 MB" }
                });

            // Decrement ref count of old avatar
            if (user.AvatarFileId is not null)
            {
                var oldFile = await _db.StoredFiles.FirstOrDefaultAsync(f => f.Id == user.AvatarFileId, ct);
                if (oldFile is not null)
                {
                    oldFile.RefCount = Math.Max(0, oldFile.RefCount - 1);
                    if (oldFile.RefCount == 0 && oldFile.ZeroSince is null)
                        oldFile.ZeroSince = DateTime.UtcNow;
                }
            }

            // Phase 1 item 4: avatars are served from a metadata-stripped copy
            // (SkiaSharp decode/re-encode drops EXIF). The original upload is only
            // referenced when it cannot be decoded as a static raster image.
            var stripped = await _thumbnails.StripAsync(file.StorageKey, file.DetectedMime, ct);
            if (stripped is not null)
            {
                var strippedFile = new StoredFile
                {
                    Sha256 = Convert.ToHexString(SHA256.HashData(stripped.Bytes)).ToLowerInvariant(),
                    Size = stripped.Bytes.Length,
                    DetectedMime = "image/webp",
                    StorageKey = stripped.StorageKey,
                    Status = StoredFileStatus.Verified,
                    RefCount = 1,
                    ZeroSince = null,
                    CreatedAt = DateTime.UtcNow,
                };
                _db.StoredFiles.Add(strippedFile);
                await _db.SaveChangesAsync(ct);
                user.AvatarFileId = strippedFile.Id;
                p.AvatarUrl = $"/api/files/avatars/{strippedFile.Id}";
            }
            else
            {
                // Increment ref count of new avatar
                file.RefCount++;
                file.ZeroSince = null;
                user.AvatarFileId = fileId;
                p.AvatarUrl = $"/api/files/avatars/{fileId}";
            }
        }

        // Handle legacy avatar_url (store in UserProfile)
        if (req.AvatarUrl is not null)
        {
            p.AvatarUrl = req.AvatarUrl;
        }

        p.LastSeen = DateTime.UtcNow;
        user.LastSeenAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        // Refresh with updated avatar URL
        var updated = await _db.UserProfiles.AsNoTracking()
            .Include(p => p.User)
            .FirstOrDefaultAsync(p => p.UserId == userId, ct);
        return updated is null ? null : Map(updated, userId);
    }

    public async Task<bool> DeleteAvatarAsync(long userId, CancellationToken ct)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null || user.AvatarFileId is null) return false;

        var fileId = user.AvatarFileId.Value;
        var file = await _db.StoredFiles.FirstOrDefaultAsync(f => f.Id == fileId, ct);
        if (file is not null)
        {
            file.RefCount = Math.Max(0, file.RefCount - 1);
            if (file.RefCount == 0 && file.ZeroSince is null)
                file.ZeroSince = DateTime.UtcNow;
        }

        user.AvatarFileId = null;
        var profile = await _db.UserProfiles.FirstOrDefaultAsync(p => p.UserId == userId, ct);
        if (profile is not null) profile.AvatarUrl = "";
        await _db.SaveChangesAsync(ct);
        return true;
    }

    private static UserProfileDto Map(UserProfile p, long? viewerId)
    {
        var user = p.User;
        var isSelf = viewerId == user.Id;
        var settings = user.Settings;
        var showOnline = isSelf || (settings?.ShowOnline ?? true);

        // Derived from AvatarFileId when set (see AvatarUrls); the avatar
        // endpoint returns a presigned download URL as JSON.
        string avatarUrl = AvatarUrls.Of(user);

        return new UserProfileDto
        {
            Username = user.Username,
            Email = isSelf ? user.Email : "",  // Never return email for other users
            DisplayName = string.IsNullOrEmpty(user.DisplayName) ? user.Username : user.DisplayName,
            Bio = p.Bio,
            AvatarUrl = avatarUrl,
            IsOnline = string.Equals(user.Username, "robot", StringComparison.OrdinalIgnoreCase)
                ? false
                : showOnline ? p.IsOnline : false,  // Omit if show_online is false (but always show for self)
            LastSeen = string.Equals(user.Username, "robot", StringComparison.OrdinalIgnoreCase)
                ? default
                : showOnline ? p.LastSeen : default, // Omit if show_online is false (but always show for self)
        };
    }
}

// ============================ SETTINGS ============================

public interface ISettingsService
{
    Task<UserSettingsDto> GetAsync(long userId, CancellationToken ct);
    Task<UserSettingsDto> UpdateAsync(long userId, UpdateSettingsRequest req, CancellationToken ct);
}

public class SettingsService : ISettingsService
{
    private readonly AppDbContext _db;
    public SettingsService(AppDbContext db) => _db = db;

    public async Task<UserSettingsDto> GetAsync(long userId, CancellationToken ct)
    {
        var settings = await _db.UserSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.UserId == userId, ct);

        if (settings is null)
        {
            // Return defaults
            return new UserSettingsDto
            {
                Discoverable = true,
                AddToGroups = "contacts",
                RequireMessageApproval = true,
                ShowOnline = true,
                ReadReceipts = true,
                NotifySounds = true,
                NotifyDesktop = false,
                NotifyMentionsOnly = false,
                AutoDownloadMedia = true,
                Theme = "system",
                RobotEnabled = true,
                UpdatedAt = DateTime.UtcNow,
            };
        }

        return new UserSettingsDto
        {
            Discoverable = settings.Discoverable,
            AddToGroups = settings.AddToGroups,
            RequireMessageApproval = settings.RequireMessageApproval,
            ShowOnline = settings.ShowOnline,
            ReadReceipts = settings.ReadReceipts,
            NotifySounds = settings.NotifySounds,
            NotifyDesktop = settings.NotifyDesktop,
            NotifyMentionsOnly = settings.NotifyMentionsOnly,
            AutoDownloadMedia = settings.AutoDownloadMedia,
            Theme = settings.Theme,
            RobotEnabled = settings.RobotEnabled,
            UpdatedAt = settings.UpdatedAt,
        };
    }

    public async Task<UserSettingsDto> UpdateAsync(long userId, UpdateSettingsRequest req, CancellationToken ct)
    {
        var settings = await _db.UserSettings.FirstOrDefaultAsync(s => s.UserId == userId, ct);
        if (settings is null)
        {
            settings = new UserSettings { UserId = userId };
            _db.UserSettings.Add(settings);
        }

        // Validate enum values
        if (req.AddToGroups is not null)
        {
            var valid = new[] { "everyone", "contacts", "nobody" };
            if (!valid.Contains(req.AddToGroups, StringComparer.OrdinalIgnoreCase))
                throw new ValidationException(new Dictionary<string, string[]>
                {
                    ["add_to_groups"] = new[] { "invalid value" }
                });
            settings.AddToGroups = req.AddToGroups;
        }

        if (req.Theme is not null)
        {
            var valid = new[] { "system", "light", "dark" };
            if (!valid.Contains(req.Theme, StringComparer.OrdinalIgnoreCase))
                throw new ValidationException(new Dictionary<string, string[]>
                {
                    ["theme"] = new[] { "invalid value" }
                });
            settings.Theme = req.Theme;
        }

        if (req.Discoverable is not null) settings.Discoverable = req.Discoverable.Value;
        if (req.RequireMessageApproval is not null) settings.RequireMessageApproval = req.RequireMessageApproval.Value;
        if (req.ShowOnline is not null) settings.ShowOnline = req.ShowOnline.Value;
        if (req.ReadReceipts is not null) settings.ReadReceipts = req.ReadReceipts.Value;
        if (req.NotifySounds is not null) settings.NotifySounds = req.NotifySounds.Value;
        if (req.NotifyDesktop is not null) settings.NotifyDesktop = req.NotifyDesktop.Value;
        if (req.NotifyMentionsOnly is not null) settings.NotifyMentionsOnly = req.NotifyMentionsOnly.Value;
        if (req.AutoDownloadMedia is not null) settings.AutoDownloadMedia = req.AutoDownloadMedia.Value;
        if (req.RobotEnabled is not null) settings.RobotEnabled = req.RobotEnabled.Value;

        settings.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        return await GetAsync(userId, ct);
    }
}

// Shared projection that reproduces Django's message-history logic:
//   order by -timestamp, filter id < before, take N, then reverse to ascending.
internal static class MessageQueries
{
    public static async Task<List<MessageDto>> ProjectAsync(
        AppDbContext db, IQueryable<Message> query, int take, long? beforeId, CancellationToken ct, long viewerId = 0)
    {
        var q = query.AsNoTracking();
        if (beforeId is not null)
            q = q.Where(m => m.Id < beforeId);

        var list = await q
            .OrderByDescending(m => m.Timestamp)
            .Take(take)
            .Select(m => new MessageDto
            {
                Id = m.Id,
                Room = m.RoomId,
                Sender = m.SenderId,
                SenderUsername = m.Sender.Username,
                Content = m.Content,
                Timestamp = m.Timestamp,
                MessageType = m.MessageType,
                CallId = m.CallId,
                ReplyToId = m.ReplyToId,
                Reactions = m.Reactions
                    .OrderBy(r => r.CreatedAt)
                    .Select(r => new MessageReactionDto
                    {
                        Id = r.Id,
                        Message = r.MessageId,
                        User = r.UserId,
                        Username = r.User.Username,
                        Emoji = r.Emoji,
                        CreatedAt = r.CreatedAt,
                    })
                    .ToList(),
            })
            .ToListAsync(ct);

        list.Reverse(); // ascending, oldest -> newest

        // Reply quote snapshots: parent sender + truncated content for each reply.
        var replyParentIds = list.Where(m => m.ReplyToId is { } rp && rp > 0)
            .Select(m => m.ReplyToId!.Value)
            .Distinct()
            .ToArray();
        if (replyParentIds.Length > 0)
        {
            var parentRows = await db.Messages.AsNoTracking()
                .Where(m => replyParentIds.Contains(m.Id))
                .Select(m => new
                {
                    Id = m.Id,
                    Sender = m.Sender.Username,
                    Content = m.MessageType == "text" ? m.Content : null,
                })
                .ToListAsync(ct);
            var ridSender = parentRows.ToDictionary(x => x.Id, x => x.Sender);
            var ridContent = parentRows
                .Where(x => x.Content is not null)
                .ToDictionary(x => x.Id, x => x.Content!.Length > 120 ? x.Content[..120] + "…" : x.Content);
            foreach (var message in list)
            {
                if (message.ReplyToId is not { } pid) continue;
                message.ReplyToSender = ridSender.GetValueOrDefault(pid);
                message.ReplyToContent = ridContent.GetValueOrDefault(pid);
            }
        }

        var messageIds = list.Select(m => m.Id).ToArray();
        if (messageIds.Length == 0) return list;

        var senderIds = list.Select(m => m.Sender).Distinct().ToArray();
        var senders = await db.Users.AsNoTracking()
            .Where(u => senderIds.Contains(u.Id))
            .Include(u => u.Profile)
            .ToListAsync(ct);
        var senderAvatars = senders.ToDictionary(u => u.Id, AvatarUrls.Of);
        foreach (var message in list)
            message.SenderAvatarUrl = senderAvatars.GetValueOrDefault(message.Sender, "");

        var attachmentRows = await db.MessageAttachments
            .Where(a => messageIds.Contains(a.MessageId))
            .Select(a => new
            {
                a.MessageId,
                a.Id,
                Name = a.OriginalName,
                Size = a.File.Size,
                Mime = a.File.DetectedMime,
                a.Kind,
                a.Meta,
            })
            .ToListAsync(ct);

        var attachmentsByMessage = attachmentRows
            .GroupBy(a => a.MessageId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(a => new AttachmentDto
                {
                    Id = a.Id,
                    Name = a.Name,
                    Size = a.Size,
                    Mime = a.Mime,
                    Kind = a.Kind,
                    Meta = ChatRoom.Api.Files.VoiceMeta.Parse(a.Meta),
                }).ToList());

        foreach (var message in list)
            if (attachmentsByMessage.TryGetValue(message.Id, out var attachments))
                message.Attachments = attachments;

        // Seen state for the viewer's own messages: at least one other member
        // with read receipts enabled has read up to this message. Mirrors the
        // live "messages_read" frame filtering in MarkReadAsync (a viewer who
        // opted out of receipts never sees seen state).
        if (viewerId > 0)
        {
            var viewerReceipts = await db.UserSettings.AsNoTracking()
                .Where(s => s.UserId == viewerId)
                .Select(s => (bool?)s.ReadReceipts)
                .FirstOrDefaultAsync(ct) ?? true;
            if (viewerReceipts)
            {
                var roomId = list[0].Room;
                var pointers = await db.RoomMembers.AsNoTracking()
                    .Where(m => m.RoomId == roomId && m.UserId != viewerId)
                    .Select(m => new { m.UserId, m.LastReadMessageId })
                    .ToListAsync(ct);
                var optedOut = await db.UserSettings.AsNoTracking()
                    .Where(s => pointers.Select(p => p.UserId).Contains(s.UserId) && !s.ReadReceipts)
                    .Select(s => s.UserId)
                    .ToListAsync(ct);
                var optedOutSet = optedOut.ToHashSet();
                var threshold = pointers
                    .Where(p => !optedOutSet.Contains(p.UserId))
                    .Select(p => p.LastReadMessageId ?? 0)
                    .DefaultIfEmpty(0)
                    .Max();
                foreach (var message in list)
                    message.Seen = message.Sender == viewerId && message.Id <= threshold;
            }
        }

        return list;
    }
}
