using System.Security.Claims;
using ChatRoom.Api.Dtos;
using ChatRoom.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ChatRoom.Api.Controllers;

// User search for the member picker. Login required; the service enforces
// min 2 chars, max 10 results, and excludes the caller.
[ApiController]
[Authorize]
[Route("api/chat/users")]
public class UsersController : ControllerBase
{
    private readonly IRoomsService _rooms;
    public UsersController(IRoomsService rooms) => _rooms = rooms;

    [HttpGet("search")]
    [EnableRateLimiting("chat_search")]
    public async Task<ActionResult<List<UserSearchResultDto>>> Search([FromQuery] string q, CancellationToken ct)
    {
        var userId = long.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        return Ok(await _rooms.SearchUsersAsync(userId, q, ct));
    }
}