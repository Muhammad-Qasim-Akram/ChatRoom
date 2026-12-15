using System.Security.Claims;
using ChatRoom.Api.Dtos;
using ChatRoom.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ChatRoom.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/chat/notifications")]
public class NotificationsController : ControllerBase
{
    private readonly INotificationsService _notifications;
    public NotificationsController(INotificationsService notifications) => _notifications = notifications;

    static long UserId(ClaimsPrincipal u) => long.Parse(u.FindFirstValue(ClaimTypes.NameIdentifier)!);

    // Phase 3C: legacy bare-array unread list when no pagination params are given;
    // paged {items, next_cursor} when cursor/limit/unread_only is supplied.
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? cursor,
        [FromQuery] int? limit,
        [FromQuery] bool? unread_only,
        CancellationToken ct)
    {
        if (cursor is null && limit is null && unread_only is null)
            return Ok(await _notifications.ListUnreadAsync(UserId(User), ct));

        return Ok(await _notifications.ListPagedAsync(
            UserId(User), cursor, limit ?? 20, unread_only ?? false, ct));
    }

    [HttpPost("{id:long}/read")]
    public async Task<ActionResult<NotificationDto>> MarkReadOne(long id, CancellationToken ct)
        => Ok(await _notifications.MarkReadAsync(UserId(User), id, ct));

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> DeleteOne(long id, CancellationToken ct)
    {
        await _notifications.DeleteAsync(UserId(User), id, ct);
        return NoContent();
    }

    [HttpPost("clear")]
    public async Task<IActionResult> Clear(CancellationToken ct)
        => Ok(new { cleared = await _notifications.ClearAsync(UserId(User), ct) });

    [HttpPost("read")]
    public async Task<IActionResult> MarkRead(CancellationToken ct)
    {
        await _notifications.MarkAllReadAsync(UserId(User), ct);
        return Ok(new { message = "all marked as read" });
    }

    [HttpGet("unread-count")]
    public async Task<ActionResult<object>> UnreadCount(CancellationToken ct)
        => Ok(new { count = await _notifications.UnreadCountAsync(UserId(User), ct) });
}
