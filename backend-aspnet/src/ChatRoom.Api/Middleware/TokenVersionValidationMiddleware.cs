using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using ChatRoom.Api.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;

namespace ChatRoom.Api.Middleware;

public class TokenVersionValidationMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<TokenVersionValidationMiddleware> _logger;

    public TokenVersionValidationMiddleware(RequestDelegate next, ILogger<TokenVersionValidationMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, ITokenVersionCache tokenVersionCache)
    {
        // Only validate for authenticated requests with JWT
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var tokenVersionClaim = context.User.FindFirst("tv");
            if (tokenVersionClaim is not null && int.TryParse(tokenVersionClaim.Value, out var tokenVersion))
            {
                var userIdClaim = context.User.FindFirst(ClaimTypes.NameIdentifier);
                if (userIdClaim is not null && long.TryParse(userIdClaim.Value, out var userId))
                {
                    var currentVersion = await tokenVersionCache.GetTokenVersionAsync(userId, context.RequestAborted);
                    if (tokenVersion < currentVersion)
                    {
                        _logger.LogWarning("Token version mismatch for user {UserId}: token={TokenVersion}, current={CurrentVersion}", userId, tokenVersion, currentVersion);
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        await context.Response.WriteAsJsonAsync(new { detail = "Token has been revoked" }, context.RequestAborted);
                        return;
                    }
                }
            }
        }

        await _next(context);
    }
}