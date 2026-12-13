using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatRoom.Api.BackgroundServices;

public class AuthCleanupService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);
    private static readonly TimeSpan EmailTokenAgeLimit = TimeSpan.FromHours(24);
    private static readonly TimeSpan RefreshTokenAgeLimit = TimeSpan.FromDays(30);
    private static readonly TimeSpan SignupRequestAgeLimit = TimeSpan.FromHours(48);
    private static readonly TimeSpan PasswordResetRequestAgeLimit = TimeSpan.FromHours(48);
    // Phase 3C: read notifications are deleted 30 days after being read.
    private static readonly TimeSpan ReadNotificationAgeLimit = TimeSpan.FromDays(30);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AuthCleanupService> _logger;

    public AuthCleanupService(IServiceScopeFactory scopeFactory, ILogger<AuthCleanupService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try { await CleanupOnceAsync(stoppingToken); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { _logger.LogError(ex, "Auth cleanup pass failed"); }

            try { await Task.Delay(Interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task CleanupOnceAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var emailTokenCutoff = DateTime.UtcNow - EmailTokenAgeLimit;
        var refreshTokenCutoff = DateTime.UtcNow - RefreshTokenAgeLimit;
        var signupRequestCutoff = DateTime.UtcNow - SignupRequestAgeLimit;
        var passwordResetRequestCutoff = DateTime.UtcNow - PasswordResetRequestAgeLimit;

        // Delete expired or used email_tokens older than 24 hours
        var deletedEmailTokens = await db.EmailTokens
            .Where(t => (t.UsedAt != null || t.ExpiresAt < DateTime.UtcNow) && t.CreatedAt < emailTokenCutoff)
            .ExecuteDeleteAsync(ct);

        if (deletedEmailTokens > 0)
            _logger.LogInformation("Cleaned up {Count} expired/used email tokens", deletedEmailTokens);

        // Delete expired refresh tokens older than 30 days (already revoked)
        var deletedRefreshTokens = await db.RefreshTokens
            .Where(t => t.RevokedAt != null && t.RevokedAt < refreshTokenCutoff)
            .ExecuteDeleteAsync(ct);

        if (deletedRefreshTokens > 0)
            _logger.LogInformation("Cleaned up {Count} expired refresh tokens", deletedRefreshTokens);

        // Delete signup_requests older than 48 hours (the daily limit needs the last 24 hours,
        // so never delete anything younger than 48 hours to be safe)
        var deletedSignupRequests = await db.SignupRequests
            .Where(s => s.CreatedAt < signupRequestCutoff)
            .ExecuteDeleteAsync(ct);

        if (deletedSignupRequests > 0)
            _logger.LogInformation("Cleaned up {Count} old signup requests", deletedSignupRequests);

        // Delete password_reset_requests older than 48 hours (same logic as signup_requests)
        var deletedPasswordResetRequests = await db.PasswordResetRequests
            .Where(r => r.CreatedAt < passwordResetRequestCutoff)
            .ExecuteDeleteAsync(ct);

        if (deletedPasswordResetRequests > 0)
            _logger.LogInformation("Cleaned up {Count} old password reset requests", deletedPasswordResetRequests);

        // Phase 3A: expire pending message requests past their expiry (also applied
        // lazily on read/respond in MessageRequestsService).
        var staleRequests = await db.MessageRequests
            .Where(r => r.Status == MessageRequestStatuses.Pending && r.ExpiresAt <= DateTime.UtcNow)
            .ToListAsync(ct);
        foreach (var r in staleRequests)
        {
            r.Status = MessageRequestStatuses.Expired;
            r.RespondedAt = DateTime.UtcNow;
        }
        if (staleRequests.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("Expired {Count} stale message requests", staleRequests.Count);
        }

        // Phase 3C: delete read notifications older than 30 days (by read_at;
        // legacy rows backfilled read_at=created_at in the migration).
        var readNotificationCutoff = DateTime.UtcNow - ReadNotificationAgeLimit;
        var deletedReadNotifications = await db.Notifications
            .Where(n => n.ReadAt != null && n.ReadAt < readNotificationCutoff)
            .ExecuteDeleteAsync(ct);

        if (deletedReadNotifications > 0)
            _logger.LogInformation("Cleaned up {Count} old read notifications", deletedReadNotifications);
    }
}