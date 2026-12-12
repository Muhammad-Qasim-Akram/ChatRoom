using System.Security.Claims;
using ChatRoom.Api.Dtos;
using ChatRoom.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ChatRoom.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/chat/profile")]
public class ProfileController : ControllerBase
{
    private readonly IProfileService _profile;
    public ProfileController(IProfileService profile) => _profile = profile;

    static long UserId(ClaimsPrincipal u) => long.Parse(u.FindFirstValue(ClaimTypes.NameIdentifier)!);

    // New endpoint: get current user's profile
    [HttpGet("me")]
    public async Task<ActionResult<UserProfileDto>> GetMe(CancellationToken ct)
    {
        var dto = await _profile.GetMeAsync(UserId(User), ct);
        return dto is null ? NotFound(new { detail = "Not found." }) : Ok(dto);
    }

    // New endpoint: update current user's profile
    [HttpPatch("me")]
    public async Task<ActionResult<UserProfileDto>> UpdateMe([FromBody] UpdateProfileRequest req, CancellationToken ct)
    {
        var dto = await _profile.UpdateMeAsync(UserId(User), req, ct);
        return dto is null ? NotFound(new { detail = "Not found." }) : Ok(dto);
    }

    // New endpoint: delete avatar
    [HttpDelete("me/avatar")]
    public async Task<IActionResult> DeleteAvatar(CancellationToken ct)
    {
        var deleted = await _profile.DeleteAvatarAsync(UserId(User), ct);
        return deleted ? NoContent() : NotFound(new { detail = "No avatar to delete." });
    }

    // Legacy endpoints (kept for backward compatibility)
    [HttpGet("{username}")]
    [EnableRateLimiting("chat_profile")]
    public async Task<ActionResult<UserProfileDto>> Get(string username, CancellationToken ct)
    {
        var dto = await _profile.GetAsync(username, UserId(User), ct);
        return dto is null ? NotFound(new { detail = "Not found." }) : Ok(dto);
    }

    [HttpPut("{username}")]
    public async Task<ActionResult<UserProfileDto>> UpdatePut(string username, [FromBody] UpdateProfileRequest req, CancellationToken ct)
        => await Update(username, req, ct);

    [HttpPatch("{username}")]
    public async Task<ActionResult<UserProfileDto>> UpdatePatch(string username, [FromBody] UpdateProfileRequest req, CancellationToken ct)
        => await Update(username, req, ct);

    private async Task<ActionResult<UserProfileDto>> Update(string username, UpdateProfileRequest req, CancellationToken ct)
    {
        // Only allow updating own profile
        var me = UserId(User);
        var myProfile = await _profile.GetMeAsync(me, ct);
        if (myProfile is null || !string.Equals(myProfile.Username, username, StringComparison.OrdinalIgnoreCase))
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "not your profile" });
        
        var dto = await _profile.UpdateMeAsync(me, req, ct);
        return dto is null ? NotFound(new { detail = "Not found." }) : Ok(dto);
    }
}