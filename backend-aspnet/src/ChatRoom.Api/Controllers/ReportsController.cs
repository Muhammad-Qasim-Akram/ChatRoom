using System.Security.Claims;
using ChatRoom.Api.Dtos;
using ChatRoom.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ChatRoom.Api.Controllers;

// Phase 3B: reports (POST -> 202 Accepted).
[ApiController]
[Authorize]
[Route("api/chat/reports")]
[EnableRateLimiting("chat_blocks")]
public sealed class ReportsController : ControllerBase
{
    private readonly IBlocksService _blocks;
    public ReportsController(IBlocksService blocks) => _blocks = blocks;

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateReportRequest request, CancellationToken ct)
    {
        var reporterId = long.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var dto = await _blocks.CreateReportAsync(reporterId, request, ct);
        return StatusCode(StatusCodes.Status202Accepted, dto);
    }
}
