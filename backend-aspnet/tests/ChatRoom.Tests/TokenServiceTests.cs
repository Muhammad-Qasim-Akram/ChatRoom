using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Realtime;
using ChatRoom.Api.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Xunit;

namespace ChatRoom.Tests;

public class TokenServiceTests
{
    private static JwtOptions Jwt => new()
    {
        Issuer = "TestIssuer",
        Audience = "TestAudience",
        SigningKey = "test_signing_key_1234567890_abcdefghijklmnop",
        AccessMinutes = 15,
        RefreshDays = 7,
    };

    private static async Task<(TokenService svc, User user)> SeedAsync()
    {
        var (db, conn) = await TestDb.NewAsync();
        var user = new User { Username = "u", Password = "x", DateJoined = DateTime.UtcNow };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        
        var userConnections = new WebSocketUserConnectionManager();
        var roomConnections = new WebSocketRoomConnectionManager();
        var cache = new MemoryCache(new MemoryCacheOptions());
        var tokenVersionCache = new TokenVersionCache(cache, db);
        var svc = new TokenService(db, Options.Create(Jwt), userConnections, roomConnections, tokenVersionCache);
        return (svc, user);
    }

    [Fact]
    public async Task Issue_Then_Rotate_Works_And_Rotates_Token()
    {
        var (svc, user) = await SeedAsync();

        var first = await svc.IssueRefreshAsync(user, null, null, CancellationToken.None);
        Assert.False(string.IsNullOrEmpty(first.Access));
        Assert.False(string.IsNullOrEmpty(first.Refresh));

        var rotated = await svc.RotateAsync(first.Refresh, null, null, CancellationToken.None);
        Assert.NotEqual(first.Refresh, rotated.Refresh); // rotated to a new refresh token
        Assert.False(string.IsNullOrEmpty(rotated.Access));
    }

    [Fact]
    public async Task Reusing_Old_Refresh_Revokes_The_Whole_Family()
    {
        var (svc, user) = await SeedAsync();

        var first = await svc.IssueRefreshAsync(user, null, null, CancellationToken.None);
        var rotated = await svc.RotateAsync(first.Refresh, null, null, CancellationToken.None); // old now revoked

        // Presenting the already-rotated token again => reuse => family revoked.
        await Assert.ThrowsAsync<UnauthorizedException>(() => svc.RotateAsync(first.Refresh, null, null, CancellationToken.None));

        // The newest token from the same family is now revoked too.
        await Assert.ThrowsAsync<UnauthorizedException>(() => svc.RotateAsync(rotated.Refresh, null, null, CancellationToken.None));
    }

    [Fact]
    public async Task Logout_Revokes_The_Token()
    {
        var (svc, user) = await SeedAsync();
        var tokens = await svc.IssueRefreshAsync(user, null, null, CancellationToken.None);

        await svc.RevokeAsync(tokens.Refresh, CancellationToken.None);

        await Assert.ThrowsAsync<UnauthorizedException>(() => svc.RotateAsync(tokens.Refresh, null, null, CancellationToken.None));
    }
}