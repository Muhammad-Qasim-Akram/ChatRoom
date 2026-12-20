using System.Security.Claims;
using ChatRoom.Api.Dtos;
using ChatRoom.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ChatRoom.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/chat/rooms")]
public class RoomsController : ControllerBase
{
    private readonly IRoomsService _rooms;
    private readonly IMessagesService _messages;
    public RoomsController(IRoomsService rooms, IMessagesService messages)
    {
        _rooms = rooms;
        _messages = messages;
    }

    static long UserId(ClaimsPrincipal u) => long.Parse(u.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    public async Task<ActionResult<List<RoomDto>>> List(CancellationToken ct)
        => Ok(await _rooms.ListAsync(UserId(User), ct));

    // Step 3 Part C: sidebar list with previews/unread (literal route wins over {slug}).
    [HttpGet("preview")]
    public async Task<ActionResult<RoomListResponseDto>> ListWithPreview([FromQuery] string? cursor, [FromQuery] int limit = 20, CancellationToken ct = default)
        => Ok(await _rooms.ListWithPreviewAsync(UserId(User), cursor, limit, ct));

    // Step 3 Part D: discover public rooms the caller has not joined.
    [HttpGet("discover")]
    [EnableRateLimiting("rooms_discover")]
    public async Task<ActionResult<DiscoverResponseDto>> Discover([FromQuery] string? q, [FromQuery] string? cursor, [FromQuery] int limit = 20, CancellationToken ct = default)
        => Ok(await _rooms.DiscoverAsync(UserId(User), q, cursor, limit, ct));

    [HttpPost]
    public async Task<ActionResult<RoomDto>> Create([FromBody] CreateRoomRequest req, CancellationToken ct)
    {
        var room = await _rooms.CreateAsync(UserId(User), req, ct);
        return StatusCode(StatusCodes.Status201Created, room);
    }

    [HttpPost("{slug}/members")]
    public async Task<ActionResult<AddMembersResponseDto>> AddMembers(string slug, [FromBody] AddMembersRequest req, CancellationToken ct)
        => Ok(await _rooms.AddMembersAsync(UserId(User), slug, req.Members ?? new(), ct));

    [HttpDelete("{slug}/members/{username}")]
    public async Task<IActionResult> RemoveMember(string slug, string username, CancellationToken ct)
    {
        var result = await _rooms.RemoveMemberAsync(UserId(User), slug, username, ct);
        if (result is null) return NotFound(new { detail = "Not found." });
        return NoContent();
    }

    [HttpPost("{slug}/leave")]
    public async Task<IActionResult> Leave(string slug, CancellationToken ct)
    {
        var result = await _rooms.LeaveAsync(UserId(User), slug, ct);
        if (!result) return NotFound(new { detail = "Not found." });
        return NoContent();
    }

    [HttpDelete("{slug}")]
    public async Task<IActionResult> Delete(string slug, CancellationToken ct)
    {
        var result = await _rooms.DeleteAsync(UserId(User), slug, ct);
        if (!result) return NotFound(new { detail = "Not found." });
        return NoContent();
    }

    [HttpGet("{slug}")]
    public async Task<ActionResult<RoomDetailDto>> Detail(string slug, CancellationToken ct)
    {
        var room = await _rooms.GetBySlugAsync(UserId(User), slug, ct);
        return room is null ? NotFound(new { detail = "Not found." }) : Ok(room);
    }

    // Step 3 Part A: owner-only update (name/description/tags). Slug is stable.
    [HttpPatch("{slug}")]
    public async Task<ActionResult<RoomDto>> Update(string slug, [FromBody] UpdateRoomRequest req, CancellationToken ct)
    {
        var room = await _rooms.UpdateAsync(UserId(User), slug, req, ct);
        return room is null ? NotFound(new { detail = "Not found." }) : Ok(room);
    }

    // Step 3 Part B: advance caller's read pointer up to a message in this room.
    [HttpPost("{slug}/read")]
    [HttpPost("{slug}/mark-read")]
    [EnableRateLimiting("rooms_mark_read")]
    public async Task<ActionResult<MarkReadResponseDto>> MarkRead(string slug, [FromBody] MarkReadRequest req, CancellationToken ct)
    {
        var result = await _rooms.MarkReadAsync(UserId(User), slug, req.UpToMessageId, ct);
        return result is null ? NotFound(new { detail = "Not found." }) : Ok(result);
    }

    // Step 3 Part E: paged member list (owner first).
    [HttpGet("{slug}/members")]
    public async Task<ActionResult<RoomMembersResponseDto>> Members(string slug, [FromQuery] string? cursor, [FromQuery] int limit = 20, CancellationToken ct = default)
    {
        var result = await _rooms.GetMembersAsync(UserId(User), slug, cursor, limit, ct);
        return result is null ? NotFound(new { detail = "Not found." }) : Ok(result);
    }

    [HttpPost("{slug}/join")]
    [EnableRateLimiting("rooms_join")]
    public async Task<IActionResult> Join(string slug, CancellationToken ct)
    {
        // Step 3 Part D: public rooms join idempotently and return the room item.
        var room = await _rooms.JoinAndGetRoomAsync(UserId(User), slug, ct);
        if (room is not null)
            return Ok(new { message = $"joined {room.Name}", room });

        // Legacy path: already-member private/direct rooms.
        var message = await _rooms.JoinAsync(UserId(User), slug, ct);
        return message is null
            ? NotFound(new { error = "room not found" })
            : Ok(new { message });
    }

    [HttpGet("{slug}/messages")]
    public async Task<IActionResult> Messages(string slug, [FromQuery] long? before, [FromQuery] long? after_id, [FromQuery] int? limit, CancellationToken ct)
    {
        // Phase 2: ?after_id= switches to forward (ascending) pagination with
        // has_more; without it the legacy array response is preserved.
        if (after_id is not null)
        {
            var (items, hasMore) = await _messages.ListAfterAsync(UserId(User), slug, after_id.Value, limit ?? 50, ct);
            return Ok(new
            {
                messages = items,
                has_more = hasMore,
                next_after_id = items.Count > 0 ? items[^1].Id : after_id.Value,
            });
        }
        return Ok(await _messages.ListAsync(UserId(User), slug, before, ct));
    }

    [HttpGet("search-users")]
    [EnableRateLimiting("chat_search")]
    public async Task<ActionResult<List<UserSearchResultDto>>> SearchUsers([FromQuery] string q, CancellationToken ct)
        => Ok(await _rooms.SearchUsersAsync(UserId(User), q, ct));

    // Phase 3C: per-room mute. POST {until} sets it; DELETE clears it.
    [HttpPost("{slug}/mute")]
    public async Task<IActionResult> Mute(string slug, [FromBody] MuteRoomRequest req, CancellationToken ct)
    {
        if (!DateTimeOffset.TryParse(req.Until, out var untilOffset))
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["until"] = new[] { "a valid ISO-8601 datetime is required" },
            });
        var until = untilOffset.UtcDateTime;
        if (until <= DateTime.UtcNow)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["until"] = new[] { "until must be in the future" },
            });
        var mutedUntil = await _rooms.SetMuteAsync(UserId(User), slug, until, ct);
        return Ok(new { room_slug = slug, muted = true, muted_until = mutedUntil });
    }

    [HttpDelete("{slug}/mute")]
    public async Task<IActionResult> Unmute(string slug, CancellationToken ct)
    {
        await _rooms.SetMuteAsync(UserId(User), slug, null, ct);
        return Ok(new { room_slug = slug, muted = false, muted_until = (DateTime?)null });
    }

    public sealed class MuteRoomRequest
    {
        public string? Until { get; set; }
    }
}