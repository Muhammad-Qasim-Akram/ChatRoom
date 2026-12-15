using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ChatRoom.Api.Services;

// THE single source of truth for room visibility/membership.
// Rule: a PUBLIC room is visible to any logged-in user; a PRIVATE or DIRECT room
// is visible only to its members. Everything else (list, detail, history, WS,
// reactions, notifications) calls these methods so the check lives in one place.
public interface IRoomAccessService
{
    // Returns the room only if the user may see it; otherwise null (=> 404, never 403,
    // so a private/direct room's existence is not leaked).
    Task<Room?> GetAccessibleRoomBySlugAsync(long userId, string slug, CancellationToken ct);

    // Same rule by room id (used by reactions / realtime / notifications).
    Task<bool> CanAccessAsync(long userId, long roomId, CancellationToken ct);
}

public class RoomAccessService : IRoomAccessService
{
    private readonly AppDbContext _db;
    public RoomAccessService(AppDbContext db) => _db = db;

    public async Task<Room?> GetAccessibleRoomBySlugAsync(long userId, string slug, CancellationToken ct)
    {
        var room = await _db.Rooms.AsNoTracking().FirstOrDefaultAsync(r => r.Slug == slug, ct);
        if (room is null) return null;
        if (room.RoomType == RoomTypes.Public) return room; // public => visible to all

        // private/direct => must be a member
        var isMember = await _db.Rooms.AsNoTracking()
            .AnyAsync(r => r.Id == room.Id && r.RoomMembers.Any(u => u.UserId == userId), ct);
        return isMember ? room : null;
    }

    public async Task<bool> CanAccessAsync(long userId, long roomId, CancellationToken ct)
    {
        var room = await _db.Rooms.AsNoTracking().FirstOrDefaultAsync(r => r.Id == roomId, ct);
        if (room is null) return false;
        if (room.RoomType == RoomTypes.Public) return true;

        return await _db.Rooms.AsNoTracking()
            .AnyAsync(r => r.Id == roomId && r.RoomMembers.Any(u => u.UserId == userId), ct);
    }
}
