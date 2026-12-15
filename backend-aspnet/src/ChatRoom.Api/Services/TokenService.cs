using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Dtos;
using ChatRoom.Api.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace ChatRoom.Api.Services;

public interface ITokenService
{
    string CreateAccessToken(User user, string? familyId = null);
    Task<TokenResponse> IssueRefreshAsync(User user, string? clientIp, string? userAgent, CancellationToken ct);
    Task<TokenResponse> RotateAsync(string refreshToken, string? clientIp, string? userAgent, CancellationToken ct);
    Task RevokeAsync(string refreshToken, CancellationToken ct);
    // Phase 4: session (refresh-family) enumeration + revocation.
    Task<List<SessionDto>> ListSessionsAsync(long userId, Guid? currentFamilyId, CancellationToken ct);
    Task RevokeSessionAsync(long userId, Guid familyId, CancellationToken ct);
    Task IncrementTokenVersionAsync(long userId, CancellationToken ct);
    Task CloseOtherSessionsAsync(long userId, string? exceptClientId, CancellationToken ct);
}

// Issues JWT access tokens and manages refresh tokens (store/rotate/revoke).
// Django's SimpleJWT was stateless; here refresh tokens are persisted (hashed)
// so they can be revoked and rotation can be detected (see MIGRATION_PLAN §4.1).
public class TokenService : ITokenService
{
    private readonly AppDbContext _db;
    private readonly JwtOptions _jwt;
    private readonly IUserConnectionManager _userConnections;
    private readonly IRoomConnectionManager _roomConnections;
    private readonly ITokenVersionCache _tokenVersionCache;

    public TokenService(
        AppDbContext db,
        IOptions<JwtOptions> jwt,
        IUserConnectionManager userConnections,
        IRoomConnectionManager roomConnections,
        ITokenVersionCache tokenVersionCache)
    {
        _db = db;
        _jwt = jwt.Value;
        _userConnections = userConnections;
        _roomConnections = roomConnections;
        _tokenVersionCache = tokenVersionCache;
    }

    public string CreateAccessToken(User user, string? familyId = null)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwt.SigningKey));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        // Claims mirror what SimpleJWT put in the token (user_id + username + jti).
        // Added token_version (tv) claim for access token revocation (Fix 4) and,
        // Phase 4, fam (refresh-token family) so sessions can be enumerated and a
        // socket can be bound to the session that opened it.
        var claims = new List<Claim>
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.UniqueName, user.Username),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new Claim("tv", user.TokenVersion.ToString()),
        };
        if (!string.IsNullOrEmpty(familyId))
            claims.Add(new Claim("fam", familyId));

        var token = new JwtSecurityToken(
            issuer: _jwt.Issuer,
            audience: _jwt.Audience,
            claims: claims,
            notBefore: DateTime.UtcNow,
            expires: DateTime.UtcNow.AddMinutes(_jwt.AccessMinutes),
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public async Task<TokenResponse> IssueRefreshAsync(User user, string? clientIp, string? userAgent, CancellationToken ct)
    {
        var familyId = Guid.NewGuid();
        var (rawToken, entity) = CreateRefreshEntity(user, familyId, clientIp, userAgent);
        _db.RefreshTokens.Add(entity);
        await _db.SaveChangesAsync(ct);
        return new TokenResponse { Access = CreateAccessToken(user, familyId.ToString()), Refresh = rawToken };
    }

    public async Task<TokenResponse> RotateAsync(string refreshToken, string? clientIp, string? userAgent, CancellationToken ct)
    {
        var hash = HashToken(refreshToken);
        var stored = await _db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);

        if (stored is null)
            throw new UnauthorizedException("Token is invalid or expired");

        // Reuse of a token that was already rotated/revoked => token theft.
        // Revoke the whole family (all tokens from the same login).
        if (stored.RevokedAt != null)
        {
            await RevokeFamilyAsync(stored.FamilyId, ct);
            throw new UnauthorizedException("Token is invalid or expired");
        }

        if (stored.ExpiresAt <= DateTime.UtcNow)
            throw new UnauthorizedException("Token is invalid or expired");

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == stored.UserId, ct)
            ?? throw new UnauthorizedException("Token is invalid or expired");

        // Rotate: revoke the presented token, link it to its successor, issue a new
        // refresh token in the SAME family.
        var (rawNew, newEntity) = CreateRefreshEntity(user, stored.FamilyId, clientIp, userAgent);
        newEntity.ReplacedByHash = null;
        stored.RevokedAt = DateTime.UtcNow;
        stored.ReplacedByHash = newEntity.TokenHash;

        _db.RefreshTokens.Add(newEntity);
        await _db.SaveChangesAsync(ct);

        return new TokenResponse { Access = CreateAccessToken(user, stored.FamilyId.ToString()), Refresh = rawNew };
    }

    public async Task RevokeAsync(string refreshToken, CancellationToken ct)
    {
        var hash = HashToken(refreshToken);
        var stored = await _db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (stored is not null && stored.RevokedAt is null)
        {
            stored.RevokedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }
    }

    // Phase 4: list active sessions (families with at least one live token),
    // newest-used first. The caller's own family (from the access token's fam
    // claim) is flagged current.
    public async Task<List<SessionDto>> ListSessionsAsync(long userId, Guid? currentFamilyId, CancellationToken ct)
    {
        var rows = await _db.RefreshTokens.AsNoTracking()
            .Where(t => t.UserId == userId).ToListAsync(ct);
        var now = DateTime.UtcNow;
        return rows
            .GroupBy(t => t.FamilyId)
            .Where(g => g.Any(t => t.RevokedAt == null && t.ExpiresAt > now))
            .Select(g =>
            {
                var latest = g.OrderByDescending(t => t.CreatedAt).First();
                return new SessionDto
                {
                    Id = g.Key,
                    CreatedAt = g.Min(t => t.CreatedAt),
                    LastUsedAt = latest.CreatedAt,
                    UserAgent = latest.UserAgent,
                    Ip = MaskIp(latest.Ip),
                    Current = currentFamilyId == g.Key,
                };
            })
            .OrderByDescending(s => s.LastUsedAt)
            .ToList();
    }

    // Phase 4: revoke one session family and close its sockets (both managers).
    // Unknown/not-owned family -> 404 session_not_found.
    public async Task RevokeSessionAsync(long userId, Guid familyId, CancellationToken ct)
    {
        var family = await _db.RefreshTokens
            .Where(t => t.UserId == userId && t.FamilyId == familyId).ToListAsync(ct);
        if (family.Count == 0)
            throw new ApiErrorException(404, "session_not_found");

        var now = DateTime.UtcNow;
        foreach (var t in family)
            t.RevokedAt ??= now;
        await _db.SaveChangesAsync(ct);

        await _userConnections.CloseAllForUserFamilyAsync(userId, familyId.ToString(), ct);
        await _roomConnections.CloseAllForUserFamilyAsync(userId, familyId.ToString(), ct);
    }

    // Mask an IP for display: IPv4 -> a.b.c.0, IPv6 -> first 4 hextets + "::".
    // Unparsable values are dropped (null) rather than echoed.
    internal static string? MaskIp(string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip) || !IPAddress.TryParse(ip.Trim(), out var addr))
            return null;
        if (addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
        var bytes = addr.GetAddressBytes();
        if (addr.AddressFamily == AddressFamily.InterNetwork && bytes.Length == 4)
            return $"{bytes[0]}.{bytes[1]}.{bytes[2]}.0";
        if (addr.AddressFamily == AddressFamily.InterNetworkV6 && bytes.Length == 16)
        {
            var hextets = Enumerable.Range(0, 4)
                .Select(i => ((bytes[2 * i] << 8) | bytes[2 * i + 1]).ToString("x"));
            return string.Join(":", hextets) + "::";
        }
        return null;
    }

    public async Task IncrementTokenVersionAsync(long userId, CancellationToken ct)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is not null)
        {
            user.TokenVersion++;
            await _db.SaveChangesAsync(ct);
        }

        // Update cache so middleware sees new version immediately
        await _tokenVersionCache.SetTokenVersionAsync(userId, user?.TokenVersion ?? 1, ct);

        // Close all WebSocket connections for this user (Fix 4)
        await _userConnections.CloseAllForUserAsync(userId, ct);
        await _roomConnections.CloseAllForUserAsync(userId, ct);
    }

    public async Task CloseOtherSessionsAsync(long userId, string? exceptClientId, CancellationToken ct)
    {
        // Close WebSocket connections for all sessions except the current one
        // Used by change-password to keep current session alive while logging out others
        await _userConnections.CloseAllForUserExceptAsync(userId, exceptClientId, ct);
        await _roomConnections.CloseAllForUserExceptAsync(userId, exceptClientId, ct);
    }

    private (string raw, RefreshToken entity) CreateRefreshEntity(User user, Guid familyId, string? clientIp, string? userAgent)
    {
        // 32 random bytes, URL-safe base64. Only the SHA-256 hash is stored.
        var raw = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var entity = new RefreshToken
        {
            UserId = user.Id,
            TokenHash = HashToken(raw),
            FamilyId = familyId,
            ExpiresAt = DateTime.UtcNow.AddDays(_jwt.RefreshDays),
            CreatedAt = DateTime.UtcNow,
            Ip = clientIp,
            UserAgent = userAgent,
        };
        return (raw, entity);
    }

    private async Task RevokeFamilyAsync(Guid familyId, CancellationToken ct)
    {
        var family = await _db.RefreshTokens.Where(t => t.FamilyId == familyId && t.RevokedAt == null).ToListAsync(ct);
        foreach (var t in family)
            t.RevokedAt = DateTime.UtcNow;
        if (family.Count > 0)
            await _db.SaveChangesAsync(ct);
    }

    private static string HashToken(string token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes); // 64 hex chars
    }
}