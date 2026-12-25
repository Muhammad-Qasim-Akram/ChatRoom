using System.Security.Claims;
using ChatRoom.Api.Dtos;
using ChatRoom.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace ChatRoom.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly IAuthService _auth;
    private readonly ITokenService _tokens;
    private readonly AuthOptions _authOptions;
    public AuthController(IAuthService auth, ITokenService tokens, IOptions<AuthOptions> authOptions)
    {
        _auth = auth;
        _tokens = tokens;
        _authOptions = authOptions.Value;
    }

    private string? GetClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString();
    private string? GetUserAgent() => Request.Headers.UserAgent.FirstOrDefault();

    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting("auth_register_per_ip")]
    public async Task<IActionResult> Register([FromBody] RegisterRequest request, CancellationToken ct)
    {
        if (!_authOptions.LegacyRegistrationEnabled)
            return StatusCode(StatusCodes.Status410Gone, new { error = "legacy_signup_disabled" });
        
        var user = await _auth.RegisterAsync(request, GetClientIp(), GetUserAgent(), ct);
        return StatusCode(StatusCodes.Status201Created, user);
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth_login_per_ip")]
    public async Task<ActionResult<TokenResponse>> Login([FromBody] LoginRequest request, CancellationToken ct)
        => Ok(await _auth.LoginAsync(request, GetClientIp(), GetUserAgent(), ct));

    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting("auth_refresh_per_ip")]
    public async Task<ActionResult<TokenResponse>> Refresh([FromBody] RefreshRequest request, CancellationToken ct)
        => Ok(await _auth.RefreshAsync(request, GetClientIp(), GetUserAgent(), ct));

    [HttpPost("logout")]
    [AllowAnonymous]
    public async Task<IActionResult> Logout([FromBody] LogoutRequest request, CancellationToken ct)
    {
        await _auth.LogoutAsync(request, ct);
        return Ok(new { message = "logged out" });
    }

    [HttpPost("logout-all")]
    [Authorize]
    public async Task<IActionResult> LogoutAll(CancellationToken ct)
    {
        var userId = long.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        await _auth.LogoutAllAsync(userId, ct);
        return Ok(new { message = "all sessions logged out" });
    }

    // Phase 4: active sessions (refresh-token families) for the caller.
    // The session matching the access token's fam claim is flagged current.
    [HttpGet("sessions")]
    [Authorize]
    [EnableRateLimiting("auth_sessions")]
    public async Task<ActionResult<List<SessionDto>>> Sessions(CancellationToken ct)
    {
        var userId = long.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        Guid? currentFamily = Guid.TryParse(User.FindFirstValue("fam"), out var fam) ? fam : null;
        return Ok(await _tokens.ListSessionsAsync(userId, currentFamily, ct));
    }

    // Phase 4: revoke one session family + close its sockets. 204 on success,
    // 404 session_not_found for unknown/not-owned ids.
    [HttpDelete("sessions/{id:guid}")]
    [Authorize]
    [EnableRateLimiting("auth_sessions")]
    public async Task<IActionResult> RevokeSession(Guid id, CancellationToken ct)
    {
        var userId = long.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        await _tokens.RevokeSessionAsync(userId, id, ct);
        return NoContent();
    }

    [HttpGet("profile")]
    [Authorize]
    public async Task<ActionResult<UserResponse>> Profile(CancellationToken ct)
    {
        var userId = long.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        return Ok(await _auth.GetProfileAsync(userId, ct));
    }

    [HttpPost("verify-email")]
    [AllowAnonymous]
    [EnableRateLimiting("auth_verify_email_per_ip")]
    public async Task<IActionResult> VerifyEmail([FromBody] VerifyEmailRequest request, CancellationToken ct)
    {
        if (!_authOptions.LegacyRegistrationEnabled)
            return StatusCode(StatusCodes.Status410Gone, new { error = "legacy_signup_disabled" });
        
        await _auth.VerifyEmailAsync(request, ct);
        return Ok(new { message = "email verified" });
    }

    [HttpPost("resend-verification")]
    [AllowAnonymous]
    [EnableRateLimiting("auth_resend_verification_per_ip")]
    public async Task<IActionResult> ResendVerification([FromBody] ResendVerificationRequest request, CancellationToken ct)
    {
        if (!_authOptions.LegacyRegistrationEnabled)
            return StatusCode(StatusCodes.Status410Gone, new { error = "legacy_signup_disabled" });
        
        await _auth.ResendVerificationAsync(request, ct);
        return Ok(new { message = "if an account with that email exists and is unverified, a new code has been sent" });
    }

    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth_forgot_password_per_ip")]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest request, CancellationToken ct)
    {
        await _auth.ForgotPasswordAsync(request, GetClientIp(), ct);
        // Always return identical response to prevent enumeration
        return Ok(new { message = "if an account with that email exists, a reset link has been sent" });
    }

    [HttpPost("reset-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth_reset_password_per_ip")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request, CancellationToken ct)
    {
        await _auth.ResetPasswordAsync(request, ct);
        return Ok(new { message = "password has been reset" });
    }

    [HttpPost("change-password")]
    [Authorize]
    [EnableRateLimiting("auth_change_password_per_ip")]
    public async Task<ActionResult<TokenResponse>> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken ct)
    {
        var userId = long.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var tokens = await _auth.ChangePasswordAsync(userId, request, GetClientIp(), GetUserAgent(), ct);
        return Ok(tokens);
    }

    [HttpGet("username-available")]
    [AllowAnonymous]
    [EnableRateLimiting("auth_username_available_per_ip")]
    public async Task<ActionResult<UsernameAvailableResponse>> UsernameAvailable([FromQuery] string u, CancellationToken ct)
    {
        var result = await _auth.CheckUsernameAvailableAsync(u, ct);
        return Ok(result);
    }

    // ===== NEW SIGNUP FLOW =====

    [HttpPost("signup/start")]
    [AllowAnonymous]
    [EnableRateLimiting("signup_start")]
    public async Task<ActionResult<SignupStartResponse>> SignupStart([FromBody] SignupStartRequest request, CancellationToken ct)
    {
        var result = await _auth.StartSignupAsync(request, GetClientIp(), ct);
        return Ok(result);
    }

    [HttpPost("signup/validate")]
    [AllowAnonymous]
    [EnableRateLimiting("signup_validate")]
    public async Task<ActionResult<SignupValidateResponse>> SignupValidate([FromBody] SignupValidateRequest request, CancellationToken ct)
    {
        var result = await _auth.ValidateSignupAsync(request, ct);
        return Ok(result);
    }

    [HttpPost("signup/complete")]
    [AllowAnonymous]
    [EnableRateLimiting("signup_complete")]
    public async Task<ActionResult<TokenResponse>> SignupComplete([FromBody] SignupCompleteRequest request, CancellationToken ct)
    {
        var result = await _auth.CompleteSignupAsync(request, GetClientIp(), GetUserAgent(), ct);
        return Ok(result);
    }

    [HttpPost("reset-password/validate")]
    [AllowAnonymous]
    [EnableRateLimiting("signup_validate")]
    public async Task<ActionResult<ResetPasswordValidateResponse>> ResetPasswordValidate([FromBody] ResetPasswordValidateRequest request, CancellationToken ct)
    {
        var result = await _auth.ValidateResetPasswordAsync(request, ct);
        return Ok(result);
    }
}
