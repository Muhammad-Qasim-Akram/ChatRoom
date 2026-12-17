using System.Security.Claims;
using ChatRoom.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ChatRoom.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/chat/messages")]
public class MessagesController : ControllerBase
{
    private readonly IMessagesService _messages;
    public MessagesController(IMessagesService messages) => _messages = messages;

    static long UserId(ClaimsPrincipal u) => long.Parse(u.FindFirstValue(ClaimTypes.NameIdentifier)!);

    // ?forEveryone=false (default): hide this message from my timeline only;
    // the message stays intact for everyone else.
    // ?forEveryone=true: sender-only hard delete for everyone + broadcast.
    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id, [FromQuery] bool forEveryone = false, CancellationToken ct = default)
    {
        var (status, body) = await _messages.DeleteAsync(UserId(User), id, forEveryone, ct);
        return StatusCode(status, body);
    }
}