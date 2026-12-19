using System.Security.Claims;
using ChatRoom.Api.Dtos;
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

    // POST /api/chat/messages/{id}/speak
    // Generates a voice note (TTS) for a robot message and attaches it.
    // Returns { attachment } on success.
    [HttpPost("{id:long}/speak")]
    public async Task<IActionResult> Speak(long id, CancellationToken ct)
    {
        var (status, body) = await _messages.SpeakAsync(UserId(User), id, ct);
        return StatusCode(status, body);
    }

    // POST /api/chat/messages/{id}/translate
    // Body: { "language": "ur" | "hi" | "pa" }
    // Returns { text } with the translation of a robot message.
    [HttpPost("{id:long}/translate")]
    public async Task<IActionResult> Translate(long id, [FromBody] TranslateRequest req, CancellationToken ct)
    {
        if (req is null || string.IsNullOrWhiteSpace(req.Language))
            return BadRequest(new { message = "language is required" });

        var (status, body) = await _messages.TranslateAsync(UserId(User), id, req.Language.Trim(), ct);
        return StatusCode(status, body);
    }
}