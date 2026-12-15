namespace ChatRoom.Api.Services;

// Strongly-typed binding of the "Jwt" section of configuration.
// The signing key is a secret and is supplied via user-secrets / environment,
// never hardcoded (see README).
public class JwtOptions
{
    public string Issuer { get; set; } = "";
    public string Audience { get; set; } = "";
    public string SigningKey { get; set; } = "";
    public int AccessMinutes { get; set; } = 15;   // Security: 15 minutes max
    public int RefreshDays { get; set; } = 7;       // Django: 7 days
}