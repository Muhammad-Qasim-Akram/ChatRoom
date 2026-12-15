using System.Globalization;
using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Dtos;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ChatRoom.Api.Services;

// Phase 3B: blocks + reports.
public interface IBlocksService
{
    Task<BlockDto> BlockAsync(long blockerId, string username, CancellationToken ct);
    Task UnblockAsync(long blockerId, string username, CancellationToken ct);
    Task<List<BlockDto>> ListAsync(long blockerId, CancellationToken ct);
    Task<ReportDto> CreateReportAsync(long reporterId, CreateReportRequest request, CancellationToken ct);
}

public sealed class BlocksService : IBlocksService
{
    private readonly AppDbContext _db;
    private readonly ReportsOptions _reportsOptions;

    public BlocksService(AppDbContext db, IOptions<ReportsOptions>? reportsOptions = null)
    {
        _db = db;
        _reportsOptions = reportsOptions?.Value ?? new ReportsOptions();
    }

    // User ids blocked with the given user in EITHER direction.
    public static async Task<HashSet<long>> BlockedWithAsync(AppDbContext db, long userId, CancellationToken ct)
    {
        var blockedByMe = await db.UserBlocks.AsNoTracking()
            .Where(b => b.BlockerId == userId).Select(b => b.BlockedId).ToListAsync(ct);
        var blockedMe = await db.UserBlocks.AsNoTracking()
            .Where(b => b.BlockedId == userId).Select(b => b.BlockerId).ToListAsync(ct);
        return blockedByMe.Concat(blockedMe).ToHashSet();
    }

    public static async Task<bool> IsBlockedEitherWayAsync(AppDbContext db, long a, long b, CancellationToken ct) =>
        await db.UserBlocks.AsNoTracking().AnyAsync(x =>
            (x.BlockerId == a && x.BlockedId == b) || (x.BlockerId == b && x.BlockedId == a), ct);

    private async Task<User?> FindByUsernameAsync(string username, CancellationToken ct) =>
        await _db.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.NormalizedUsername == username.Trim().ToLowerInvariant(), ct);

    public async Task<BlockDto> BlockAsync(long blockerId, string username, CancellationToken ct)
    {
        var target = await FindByUsernameAsync(username, ct)
            ?? throw new ApiErrorException(StatusCodes.Status404NotFound, "user_not_found");
        if (target.Id == blockerId)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "cannot_block_self");

        var existing = await _db.UserBlocks.AsNoTracking().FirstOrDefaultAsync(b =>
            b.BlockerId == blockerId && b.BlockedId == target.Id, ct);
        if (existing is not null)
            return new BlockDto { Username = target.Username, CreatedAt = existing.CreatedAt };

        var row = new UserBlock { BlockerId = blockerId, BlockedId = target.Id, CreatedAt = DateTime.UtcNow };
        _db.UserBlocks.Add(row);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            _db.ChangeTracker.Clear();
            var again = await _db.UserBlocks.AsNoTracking().FirstOrDefaultAsync(b =>
                b.BlockerId == blockerId && b.BlockedId == target.Id, ct);
            if (again is null) throw;
            return new BlockDto { Username = target.Username, CreatedAt = again.CreatedAt };
        }

        // Cancel any pending message requests between the pair (either direction).
        var pending = await _db.MessageRequests
            .Where(r => ((r.FromUserId == blockerId && r.ToUserId == target.Id)
                      || (r.FromUserId == target.Id && r.ToUserId == blockerId))
                && r.Status == MessageRequestStatuses.Pending)
            .ToListAsync(ct);
        foreach (var r in pending)
        {
            r.Status = MessageRequestStatuses.Cancelled;
            r.RespondedAt = DateTime.UtcNow;
        }
        if (pending.Count > 0) await _db.SaveChangesAsync(ct);

        return new BlockDto { Username = target.Username, CreatedAt = row.CreatedAt };
    }

    public async Task UnblockAsync(long blockerId, string username, CancellationToken ct)
    {
        var target = await FindByUsernameAsync(username, ct);
        if (target is null) return; // idempotent
        var row = await _db.UserBlocks.FirstOrDefaultAsync(b =>
            b.BlockerId == blockerId && b.BlockedId == target.Id, ct);
        if (row is null) return;
        _db.UserBlocks.Remove(row);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<List<BlockDto>> ListAsync(long blockerId, CancellationToken ct) =>
        await _db.UserBlocks.AsNoTracking()
            .Where(b => b.BlockerId == blockerId)
            .OrderByDescending(b => b.CreatedAt)
            .Select(b => new BlockDto { Username = b.Blocked.Username, CreatedAt = b.CreatedAt })
            .ToListAsync(ct);

    public async Task<ReportDto> CreateReportAsync(long reporterId, CreateReportRequest request, CancellationToken ct)
    {
        if (!ReportReasons.Allowed.Contains(request.Reason))
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["reason"] = new[] { "reason must be one of: spam, harassment, impersonation, other" },
            });
        if (request.Details is { } details && new StringInfo(details).LengthInTextElements > _reportsOptions.DetailsMaxLength)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["details"] = new[] { $"ensure this field has no more than {_reportsOptions.DetailsMaxLength} characters" },
            });

        var target = await FindByUsernameAsync(request.Username, ct)
            ?? throw new ApiErrorException(StatusCodes.Status404NotFound, "user_not_found");

        if (request.MessageId is { } messageId)
        {
            var exists = await _db.Messages.AsNoTracking().AnyAsync(m => m.Id == messageId, ct);
            if (!exists)
                throw new ValidationException(new Dictionary<string, string[]>
                {
                    ["message_id"] = new[] { "message not found" },
                });
        }

        var dayStart = DateTime.UtcNow.Date;
        var sentToday = await _db.Reports.CountAsync(r =>
            r.ReporterId == reporterId && r.CreatedAt >= dayStart, ct);
        if (sentToday >= _reportsOptions.MaxPerDay)
        {
            var retry = Math.Max(1, (int)Math.Ceiling((dayStart.AddDays(1) - DateTime.UtcNow).TotalSeconds));
            throw new ApiErrorException(StatusCodes.Status429TooManyRequests, "report_limit_reached", retry);
        }

        var row = new Report
        {
            ReporterId = reporterId,
            TargetUserId = target.Id,
            Reason = request.Reason,
            Details = string.IsNullOrWhiteSpace(request.Details) ? null : request.Details.Trim(),
            MessageId = request.MessageId,
            CreatedAt = DateTime.UtcNow,
        };
        _db.Reports.Add(row);
        await _db.SaveChangesAsync(ct);

        return new ReportDto { Id = row.Id, Username = target.Username, Reason = row.Reason, CreatedAt = row.CreatedAt };
    }
}
