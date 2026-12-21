using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using ChatRoom.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace ChatRoom.Api.Controllers;

// Phase 2: POST /api/ws/ticket exchanges a valid access token for a 30-second,
// single-use WebSocket ticket bound to user + token_version.
[ApiController]
[Authorize]
[Route("api/ws")]
[EnableRateLimiting("ws_ticket")]
public sealed class WsTicketController : ControllerBase
{
    private readonly IWsTicketService _tickets;
    private readonly WebSocketsOptions _options;

    public WsTicketController(IWsTicketService tickets, IOptions<WebSocketsOptions> options)
    {
        _tickets = tickets;
        _options = options.Value;
    }

    [HttpPost("ticket")]
    public IActionResult CreateTicket([FromBody] WsTicketRequest request)
    {
        if (request.Kind is not ("user" or "chat"))
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "invalid_kind");
        if (request.Kind == "chat" && string.IsNullOrWhiteSpace(request.RoomSlug))
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "room_slug_required");

        var userId = long.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var tokenVersion = int.TryParse(User.FindFirstValue("tv"), out var tv) ? tv : 0;
        var familyId = User.FindFirstValue("fam");

        var expiresAt = DateTime.UtcNow.AddMinutes(15);
        var authHeader = Request.Headers.Authorization.FirstOrDefault();
        if (!string.IsNullOrEmpty(authHeader) && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var jwt = new JwtSecurityTokenHandler().ReadJwtToken(authHeader["Bearer ".Length..]);
                expiresAt = jwt.ValidTo;
                familyId ??= jwt.Claims.FirstOrDefault(c => c.Type == "fam")?.Value;
            }
            catch
            {
                // Fall back to the default window; the bearer middleware already
                // validated this token, so a parse failure here should not happen.
            }
        }

        var ticket = _tickets.Create(new WsTicketInfo(
            userId, tokenVersion, expiresAt, familyId, request.Kind, request.RoomSlug, request.ClientId));

        return Ok(new { ticket, expires_in = _options.TicketTtlSeconds });
    }

    public sealed class WsTicketRequest
    {
        public string Kind { get; set; } = "";
        public string? RoomSlug { get; set; }
        public string? ClientId { get; set; }
    }
}
