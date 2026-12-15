using Microsoft.Extensions.Caching.Memory;
using ChatRoom.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace ChatRoom.Api.Services;

public interface ITokenVersionCache
{
    Task<int> GetTokenVersionAsync(long userId, CancellationToken ct);
    Task SetTokenVersionAsync(long userId, int version, CancellationToken ct);
    Task IncrementTokenVersionAsync(long userId, CancellationToken ct);
}

public class TokenVersionCache : ITokenVersionCache
{
    private readonly IMemoryCache _cache;
    private readonly AppDbContext _db;
    private static readonly TimeSpan CacheExpiration = TimeSpan.FromMinutes(5);

    public TokenVersionCache(IMemoryCache cache, AppDbContext db)
    {
        _cache = cache;
        _db = db;
    }

    public async Task<int> GetTokenVersionAsync(long userId, CancellationToken ct)
    {
        var cacheKey = $"token_version:{userId}";
        if (_cache.TryGetValue(cacheKey, out int cachedVersion))
        {
            return cachedVersion;
        }

        // Fallback to database
        var user = await _db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.TokenVersion)
            .FirstOrDefaultAsync(ct);

        var version = user > 0 ? user : 1;
        _cache.Set(cacheKey, version, CacheExpiration);
        return version;
    }

    public async Task SetTokenVersionAsync(long userId, int version, CancellationToken ct)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is not null)
        {
            user.TokenVersion = version;
            await _db.SaveChangesAsync(ct);
        }

        var cacheKey = $"token_version:{userId}";
        _cache.Set(cacheKey, version, CacheExpiration);
    }

    public async Task IncrementTokenVersionAsync(long userId, CancellationToken ct)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is not null)
        {
            user.TokenVersion++;
            await _db.SaveChangesAsync(ct);
        }

        var cacheKey = $"token_version:{userId}";
        var newVersion = user?.TokenVersion ?? 1;
        _cache.Set(cacheKey, newVersion, CacheExpiration);
    }
}