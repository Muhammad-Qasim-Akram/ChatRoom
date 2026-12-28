using System.Text;

namespace ChatRoom.Api.Security;

// Validates deployment-time configuration that must fail fast when missing or
// insecure. These methods never log secret values.
public static class ProductionConfigValidator
{
    public const int MinSigningKeyBytes = 32;

    public static void ValidateJwtSigningKey(string? signingKey)
    {
        if (string.IsNullOrEmpty(signingKey))
        {
            throw new InvalidOperationException(
                "Jwt:SigningKey is not configured. Set Jwt__SigningKey to a secret of at least " +
                $"{MinSigningKeyBytes} UTF-8 bytes (user-secrets or environment).");
        }

        var bytes = Encoding.UTF8.GetByteCount(signingKey);
        if (bytes < MinSigningKeyBytes)
        {
            throw new InvalidOperationException(
                $"Jwt:SigningKey is too short: {bytes} UTF-8 byte(s). Use at least {MinSigningKeyBytes} bytes. " +
                "The signing key value is never logged.");
        }
    }

    public static void ValidateProductionAllowedHosts(IEnumerable<string> allowedHosts)
    {
        var hosts = allowedHosts.Where(host => !string.IsNullOrWhiteSpace(host)).ToArray();

        if (hosts.Length == 0)
        {
            throw new InvalidOperationException(
                "In production, AllowedHosts must be configured with explicit API hostname(s) " +
                "(e.g. AllowedHosts__0=api.example.com and AllowedHosts__1=localhost for container " +
                "health checks). An empty AllowedHosts is not allowed.");
        }

        if (hosts.Any(host => string.Equals(host, "*", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                "In production, AllowedHosts must not contain '*'. Set explicit API hostname(s) " +
                "via AllowedHosts__0=..., AllowedHosts__1=... .");
        }
    }
}