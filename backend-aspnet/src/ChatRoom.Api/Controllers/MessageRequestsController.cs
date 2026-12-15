using System.Security.Claims;
using ChatRoom.Api.Dtos;
using ChatRoom.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ChatRoom.Api.Controllers;

// Phase 3A: message requests.
[ApiController]
[Authorize]
[Route("api/chat/requests")]
[EnableRateLimiting("chat_requests")]
public sealed class MessageRequestsController : ControllerBase
{
    private readonly IMessageRequestsService _requests;
    public MessageRequestsController(IMessageRequestsService requests) => _requests = requests;

    private long UserId() => long.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateMessageRequestRequest request, CancellationToken ct)
    {
        var dto = await _requests.CreateAsync(UserId(), request.ToUsername, request.FirstMessage, ct);
        return StatusCode(StatusCodes.Status201Created, dto);
    }

    [HttpGet]
    public async Task<ActionResult<List<MessageRequestDto>>> List([FromQuery] string? direction, CancellationToken ct)
        => await _requests.ListAsync(UserId(), direction, ct);

    [HttpPost("{id:long}/accept")]
    public async Task<ActionResult<RoomDto>> Accept(long id, CancellationToken ct)
        => await _requests.AcceptAsync(UserId(), id, ct);

    [HttpPost("{id:long}/decline")]
    public async Task<ActionResult<MessageRequestDto>> Decline(long id, CancellationToken ct)
        => await _requests.DeclineAsync(UserId(), id, ct);

    [HttpDelete("{id:long}")]
    public async Task<ActionResult<MessageRequestDto>> Cancel(long id, CancellationToken ct)
        => await _requests.CancelAsync(UserId(), id, ct);
}
