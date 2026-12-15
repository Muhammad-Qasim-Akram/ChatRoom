using System.Security.Claims;
using ChatRoom.Api.Dtos;
using ChatRoom.Api.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ChatRoom.Api.Controllers;

// Phase 2: GET /api/chat/presence/?usernames=a,b,c (max 50).
[ApiController]
[Authorize]
[Route("api/chat/presence")]
[EnableRateLimiting("chat_presence")]
public sealed class PresenceController : ControllerBase
{
    private readonly IRealtimeService _realtime;
    public PresenceController(IRealtimeService realtime) => _realtime = realtime;

    [HttpGet]
    public async Task<ActionResult<List<PresenceDto>>> Get([FromQuery] string? usernames, CancellationToken ct)
    {
        var viewerId = long.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var names = (usernames ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return await _realtime.GetPresenceAsync(viewerId, names, ct);
    }
}
