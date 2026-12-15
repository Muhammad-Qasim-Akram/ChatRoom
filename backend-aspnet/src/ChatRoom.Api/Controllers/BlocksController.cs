using System.Security.Claims;
using ChatRoom.Api.Dtos;
using ChatRoom.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ChatRoom.Api.Controllers;

// Phase 3B: blocks.
[ApiController]
[Authorize]
[Route("api/chat/blocks")]
[EnableRateLimiting("chat_blocks")]
public sealed class BlocksController : ControllerBase
{
    private readonly IBlocksService _blocks;
    public BlocksController(IBlocksService blocks) => _blocks = blocks;

    private long UserId() => long.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpPost("{username}")]
    public async Task<IActionResult> Block(string username, CancellationToken ct)
    {
        var dto = await _blocks.BlockAsync(UserId(), username, ct);
        return StatusCode(StatusCodes.Status201Created, dto);
    }

    [HttpDelete("{username}")]
    public async Task<IActionResult> Unblock(string username, CancellationToken ct)
    {
        await _blocks.UnblockAsync(UserId(), username, ct);
        return NoContent();
    }

    [HttpGet]
    public async Task<ActionResult<List<BlockDto>>> List(CancellationToken ct)
        => await _blocks.ListAsync(UserId(), ct);
}
