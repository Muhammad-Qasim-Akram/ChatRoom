using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace ChatRoom.Api.Middleware;

// Populates HttpContext.Items["RateLimit:Account"] with the username/email from
// login/signup request bodies so auth rate-limit policies can partition by account.
// Runs before UseRateLimiter. Does not modify the request body beyond enabling
// buffering and resetting the stream position.
public sealed class AuthRateLimitContextMiddleware
{
    private readonly RequestDelegate _next;

    public AuthRateLimitContextMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;

        if (context.Request.Method == HttpMethods.Post &&
            (path.StartsWithSegments("/api/auth/login", StringComparison.OrdinalIgnoreCase) ||
             path.StartsWithSegments("/api/auth/signup/complete", StringComparison.OrdinalIgnoreCase) ||
             path.StartsWithSegments("/api/auth/register/", StringComparison.OrdinalIgnoreCase)))
        {
            context.Request.EnableBuffering();
            using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
            var body = await reader.ReadToEndAsync();
            context.Request.Body.Position = 0;

            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;

                string? account = null;
                if (root.TryGetProperty("username", out var username))
                    account = username.GetString();
                else if (root.TryGetProperty("email", out var email))
                    account = email.GetString();

                if (!string.IsNullOrWhiteSpace(account))
                    context.Items["RateLimit:Account"] = account.Trim().ToLowerInvariant();
            }
            catch
            {
                // Invalid JSON or missing field: no account partition for this request.
            }
        }

        await _next(context);
    }
}
