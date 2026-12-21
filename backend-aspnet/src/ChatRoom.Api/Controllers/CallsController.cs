using System.Security.Claims;
using System.Text.Json;
using ChatRoom.Api.Dtos;
using ChatRoom.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ChatRoom.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/calls")]
public sealed class CallsController : ControllerBase
{
    private readonly ICallsService _calls;

    public CallsController(ICallsService calls) => _calls = calls;

    [HttpPost]
    public async Task<ActionResult<CallDto>> Start([FromBody] StartCallRequest request, CancellationToken ct)
        => Ok(await _calls.StartAsync(UserId, request, ct));

    [HttpPost("{callId:guid}/invite")]
    public async Task<ActionResult<CallDto>> Invite(
        Guid callId,
        [FromBody] InviteCallRequest request,
        CancellationToken ct)
        => Ok(await _calls.InviteAsync(UserId, callId, request.UserIds, ct));

    [HttpPost("{callId:guid}/answer")]
    public async Task<ActionResult<CallDto>> Answer(
        Guid callId,
        [FromBody] AnswerCallRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.ClientId))
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "client_id is required");
        return Ok(await _calls.AnswerAsync(UserId, callId, request.ClientId, ct));
    }

    [HttpPost("{callId:guid}/decline")]
    public async Task<IActionResult> Decline(Guid callId, CancellationToken ct)
    {
        await _calls.DeclineAsync(UserId, callId, ct);
        return NoContent();
    }

    [HttpPost("{callId:guid}/token")]
    public async Task<ActionResult<CallTokenDto>> Token(Guid callId, CancellationToken ct)
        => Ok(await _calls.GetTokenAsync(UserId, callId, ct));

    [HttpPost("{callId:guid}/end")]
    public async Task<IActionResult> End(
        Guid callId,
        [FromBody] EndCallRequest request,
        CancellationToken ct)
    {
        await _calls.EndAsync(UserId, callId, request.ForAll, ct);
        return NoContent();
    }

    [HttpPost("{callId:guid}/participants/{participantUserId:long}/mute")]
    public async Task<IActionResult> Mute(
        Guid callId,
        long participantUserId,
        CancellationToken ct)
    {
        await _calls.MuteAsync(UserId, callId, participantUserId, ct);
        return NoContent();
    }

    [HttpPost("{callId:guid}/participants/{participantUserId:long}/remove")]
    public async Task<IActionResult> Remove(
        Guid callId,
        long participantUserId,
        CancellationToken ct)
    {
        await _calls.RemoveAsync(UserId, callId, participantUserId, ct);
        return NoContent();
    }

    private long UserId => long.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
}

public sealed class AnswerCallRequest
{
    public string ClientId { get; set; } = "";
}

public sealed class EndCallRequest
{
    public bool ForAll { get; set; }
}

[ApiController]
[AllowAnonymous]
[Route("api/calls/webhook")]
public sealed class CallWebhookController : ControllerBase
{
    private const int MaxRequestBodyBytes = 256 * 1024;
    private readonly ICallProvider _provider;
    private readonly ICallsService _calls;
    private readonly ILogger<CallWebhookController> _logger;

    public CallWebhookController(
        ICallProvider provider,
        ICallsService calls,
        ILogger<CallWebhookController> logger)
    {
        _provider = provider;
        _calls = calls;
        _logger = logger;
    }

    [HttpPost]
    [Consumes("application/webhook+json", "application/json")]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        if (Request.ContentLength > MaxRequestBodyBytes)
            return StatusCode(StatusCodes.Status413PayloadTooLarge);

        using var bodyBuffer = new MemoryStream(Math.Min((int)(Request.ContentLength ?? 0), MaxRequestBodyBytes));
        var buffer = new byte[8192];
        while (true)
        {
            var read = await Request.Body.ReadAsync(buffer.AsMemory(), ct);
            if (read == 0) break;
            if (bodyBuffer.Length + read > MaxRequestBodyBytes)
                return StatusCode(StatusCodes.Status413PayloadTooLarge);
            await bodyBuffer.WriteAsync(buffer.AsMemory(0, read), ct);
        }

        var body = bodyBuffer.ToArray();
        try
        {
            using var _ = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return BadRequest(new { error = "invalid_json" });
        }

        var authorization = Request.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(authorization)) return Unauthorized();

        CallWebhookEvent webhookEvent;
        try
        {
            webhookEvent = _provider.VerifyWebhook(body, authorization);
        }
        catch (CallWebhookVerificationException exception)
        {
            _logger.LogWarning(exception, "Rejected an invalid LiveKit webhook request");
            return Unauthorized();
        }

        await _calls.ReceiveWebhookAsync(webhookEvent, ct);
        return Ok();
    }
}
