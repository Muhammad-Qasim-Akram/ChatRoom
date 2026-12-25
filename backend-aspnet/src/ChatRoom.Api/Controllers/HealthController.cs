using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ChatRoom.Api.Controllers;

[ApiController]
[Route("health")]
[AllowAnonymous]
public class HealthController : ControllerBase
{
    private readonly HealthCheckService _healthChecks;

    public HealthController(HealthCheckService healthChecks)
    {
        _healthChecks = healthChecks;
    }

    [HttpGet("live")]
    [DisableRateLimiting]
    public IActionResult Live() => Ok(new { status = "Healthy" });

    [HttpGet("ready")]
    [DisableRateLimiting]
    public async Task<IActionResult> Ready(CancellationToken cancellationToken)
    {
        var result = await _healthChecks.CheckHealthAsync(
            registration => registration.Tags.Contains("ready"),
            cancellationToken);

        if (result.Status == HealthStatus.Healthy)
        {
            return Ok(new { status = "Healthy" });
        }

        return StatusCode(StatusCodes.Status503ServiceUnavailable, new { status = "Unhealthy" });
    }
}
