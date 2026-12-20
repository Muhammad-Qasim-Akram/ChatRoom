using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Dtos;
using ChatRoom.Api.Files;
using ChatRoom.Api.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Buffers.Binary;
using System.Text;
using System.Security.Cryptography;

namespace ChatRoom.Api.Services;

public interface IFileService
{
    Task<InitFileResponse> InitAsync(long userId, InitFileRequest req, CancellationToken ct);
    Task<PartsResponse> GetPartsAsync(long userId, long uploadId, CancellationToken ct);
    Task<ResumeFileResponse> ResumeAsync(long userId, long uploadId, CancellationToken ct);
    Task<CompleteFileResponse> CompleteAsync(long userId, long uploadId, CompleteFileRequest req, CancellationToken ct);
    Task AbortAsync(long userId, long uploadId, CancellationToken ct);
    Task<DownloadResponse> DownloadAsync(long userId, long attachmentId, CancellationToken ct);
    Task<DownloadResponse> ThumbnailAsync(long userId, long attachmentId, CancellationToken ct);
    Task<DownloadResponse> DownloadAvatarAsync(long userId, long fileId, CancellationToken ct);
    Task PossessionAsync(long userId, long uploadId, PossessionRequest req, CancellationToken ct);
}

// All membership checks go through IRoomAccessService (condition 5) — never re-implemented here.
public class FilesService : IFileService
{
    private static readonly TimeSpan UploadLifetime = TimeSpan.FromHours(24);

    private readonly AppDbContext _db;
    private readonly IRoomAccessService _access;
    private readonly IFileStorage _storage;
    private readonly StorageOptions _opt;
    private readonly byte[] _possessionKey;
    private readonly IThumbnailService? _thumbnails;

    public FilesService(
        AppDbContext db,
        IRoomAccessService access,
        IFileStorage storage,
        IOptions<StorageOptions> opt,
        IOptions<JwtOptions> jwt,
        IThumbnailService? thumbnails = null)
    {
        _db = db;
        _access = access;
        _storage = storage;
        _opt = opt.Value;
        _thumbnails = thumbnails;
        _possessionKey = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(jwt.Value.SigningKey),
            Encoding.UTF8.GetBytes("ChatRoom file possession challenge v1"));
    }

    public async Task<InitFileResponse> InitAsync(long userId, InitFileRequest req, CancellationToken ct)
    {
        var limits = _opt.Limits;

        if (req.Size <= 0)
            throw new ValidationException(new Dictionary<string, string[]> { ["size"] = new[] { "Invalid size." } });
        if (req.Size > limits.MaxFileSize)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "file too large");
        if (string.IsNullOrWhiteSpace(req.Name) || req.Name.Length > 255)
            throw new ValidationException(new Dictionary<string, string[]> { ["name"] = new[] { "Invalid file name." } });
        if ((req.Mime?.Length ?? 0) > 100)
            throw new ValidationException(new Dictionary<string, string[]> { ["mime"] = new[] { "Invalid content type." } });

        var sha = req.Sha256?.Trim().ToLowerInvariant();
        if (sha is not null && (sha.Length != 64 || !sha.All(Uri.IsHexDigit)))
            throw new ValidationException(new Dictionary<string, string[]> { ["sha256"] = new[] { "Invalid SHA-256 hash." } });

        // Room must exist and be visible to the caller (404 for private/direct non-members).
        if (!await _access.CanAccessAsync(userId, req.RoomId, ct))
            throw new ApiErrorException(StatusCodes.Status404NotFound, "room not found");

        // Simple per-user rate limit on /init (count uploads in the last minute).
        var recent = await _db.FileUploads.CountAsync(
            u => u.UserId == userId && u.CreatedAt >= DateTime.UtcNow.AddMinutes(-1), ct);
        if (recent >= limits.InitRatePerMinute)
            throw new ApiErrorException(StatusCodes.Status429TooManyRequests, "too many uploads, slow down", 60);

        var partSize = _opt.PartSizeBytes;

        // Phase 2 dedup: if the client supplied a hash (and the file is large enough to
        // hash) and a VERIFIED file with the same hash+size already exists, don't upload —
        // create a pending upload that the client must unlock via the possession check.
        var canHash = !string.IsNullOrEmpty(sha) && sha.Length == 64 && req.Size >= _opt.Limits.MinHashSkipBytes;
        if (canHash)
        {
            var existing = await _db.StoredFiles.AsNoTracking().FirstOrDefaultAsync(
                f => f.Status == StoredFileStatus.Verified && f.Sha256 == sha && f.Size == req.Size, ct);
            if (existing is not null)
            {
                // A dedup hit on a file awaiting deletion must clear zero_since and succeed,
                // so the cleanup job won't delete it during the pending window.
                await _db.Database.ExecuteSqlRawAsync(
                    "UPDATE stored_files SET zero_since = NULL WHERE id = {0}",
                    new object[] { existing.Id }, ct);

                var dedupUpload = new FileUpload
                {
                    UserId = userId,
                    RoomId = req.RoomId,
                    StorageKey = existing.StorageKey,
                    Sha256 = sha,
                    OriginalName = req.Name ?? "",
                    Size = req.Size,
                    DetectedMime = existing.DetectedMime,
                    Status = FileUploadStatus.Pending, // stays pending until possession is proven
                    FileId = existing.Id,
                    CreatedAt = DateTime.UtcNow,
                };
                _db.FileUploads.Add(dedupUpload);
                await _db.SaveChangesAsync(ct);

                return new InitFileResponse
                {
                    UploadId = dedupUpload.Id,
                    Dedup = true,
                    FileId = existing.Id,
                    Ranges = BuildPossessionRanges(dedupUpload.Id, req.Size),
                };
            }
        }

        var used = await GetUserStoredBytesAsync(userId, ct);
        if (used + req.Size > limits.PerUserQuota)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "storage quota exceeded");

        var partCount = (int)Math.Max(1, (req.Size + partSize - 1) / partSize);
        var key = Guid.NewGuid().ToString("N"); // opaque object key; never exposed to clients

        var upload = new FileUpload
        {
            UserId = userId,
            RoomId = req.RoomId,
            StorageKey = key,
            OriginalName = req.Name ?? "",
            Sha256 = sha, // claimed hash (verified asynchronously after upload)
            Size = req.Size,
            DetectedMime = req.Mime ?? "",
            Status = FileUploadStatus.Pending,
            CreatedAt = DateTime.UtcNow,
        };
        _db.FileUploads.Add(upload);
        await _db.SaveChangesAsync(ct);

        try
        {
            var init = await _storage.InitiateAsync(key, req.Mime ?? "application/octet-stream", partCount, ct);
            upload.StorageUploadId = init.UploadId;
            await _db.SaveChangesAsync(ct);

            return new InitFileResponse
            {
                UploadId = upload.Id,
                PartSize = partSize,
                Parts = init.Parts.Select(p => new PresignedPartDto { PartNumber = p.PartNumber, Url = p.Url }).ToList(),
            };
        }
        catch
        {
            upload.Status = FileUploadStatus.Aborted;
            await _db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task<PartsResponse> GetPartsAsync(long userId, long uploadId, CancellationToken ct)
    {
        var upload = await _db.FileUploads.FirstOrDefaultAsync(u => u.Id == uploadId && u.UserId == userId, ct)
            ?? throw new ApiErrorException(StatusCodes.Status404NotFound, "upload not found");
        if (upload.Status != FileUploadStatus.Pending || string.IsNullOrEmpty(upload.StorageUploadId))
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "upload has no active multipart session");

        var parts = await _storage.ListPartsAsync(upload.StorageKey, upload.StorageUploadId!, ct);
        return new PartsResponse
        {
            Parts = parts.Select(p => new PartDto { PartNumber = p.PartNumber, ETag = p.ETag }).ToList(),
        };
    }

    public async Task<ResumeFileResponse> ResumeAsync(long userId, long uploadId, CancellationToken ct)
    {
        var upload = await _db.FileUploads.FirstOrDefaultAsync(u => u.Id == uploadId && u.UserId == userId, ct)
            ?? throw new ApiErrorException(StatusCodes.Status404NotFound, "upload not found");
        if (!await _access.CanAccessAsync(userId, upload.RoomId, ct))
            throw new ApiErrorException(StatusCodes.Status404NotFound, "upload not found");

        if (upload.Status != FileUploadStatus.Pending)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "upload is not pending");

        if (upload.CreatedAt <= DateTime.UtcNow - UploadLifetime)
        {
            if (!string.IsNullOrEmpty(upload.StorageUploadId))
                await _storage.AbortAsync(upload.StorageKey, upload.StorageUploadId, ct);
            upload.Status = FileUploadStatus.Aborted;
            await _db.SaveChangesAsync(ct);
            throw new ApiErrorException(StatusCodes.Status410Gone, "upload session expired");
        }

        if (string.IsNullOrEmpty(upload.StorageUploadId) || upload.FileId is not null)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "upload has no active multipart session");

        var partSize = _opt.PartSizeBytes;
        var partCount = (int)Math.Max(1, (upload.Size + partSize - 1) / partSize);
        var uploaded = await _storage.ListPartsAsync(upload.StorageKey, upload.StorageUploadId, ct);
        if (uploaded.Any(p => p.PartNumber < 1 || p.PartNumber > partCount || string.IsNullOrWhiteSpace(p.ETag)) ||
            uploaded.Select(p => p.PartNumber).Distinct().Count() != uploaded.Count)
            throw new ApiErrorException(StatusCodes.Status500InternalServerError, "invalid multipart upload state");

        var uploadedNumbers = uploaded.Select(p => p.PartNumber).ToHashSet();
        var missingNumbers = Enumerable.Range(1, partCount).Where(n => !uploadedNumbers.Contains(n)).ToArray();
        var urls = await _storage.PresignPartsAsync(upload.StorageKey, upload.StorageUploadId, missingNumbers, ct);
        if (urls.Count != missingNumbers.Length ||
            urls.Select(p => p.PartNumber).OrderBy(n => n).SequenceEqual(missingNumbers) is false)
            throw new ApiErrorException(StatusCodes.Status500InternalServerError, "could not prepare missing upload parts");

        return new ResumeFileResponse
        {
            FileName = upload.OriginalName,
            Size = upload.Size,
            PartSize = partSize,
            UploadedParts = uploaded
                .OrderBy(p => p.PartNumber)
                .Select(p => new PartDto { PartNumber = p.PartNumber, ETag = p.ETag })
                .ToList(),
            MissingParts = urls
                .OrderBy(p => p.PartNumber)
                .Select(p => new PresignedPartDto { PartNumber = p.PartNumber, Url = p.Url })
                .ToList(),
        };
    }

    public async Task<CompleteFileResponse> CompleteAsync(long userId, long uploadId, CompleteFileRequest req, CancellationToken ct)
    {
        var upload = await _db.FileUploads.FirstOrDefaultAsync(u => u.Id == uploadId && u.UserId == userId, ct)
            ?? throw new ApiErrorException(StatusCodes.Status404NotFound, "upload not found");
        if (upload.Status != FileUploadStatus.Pending)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "upload is not pending");
        var partCount = (int)Math.Max(1, (upload.Size + _opt.PartSizeBytes - 1) / _opt.PartSizeBytes);
        if (string.IsNullOrEmpty(upload.StorageUploadId) ||
            req.Parts is null ||
            req.Parts.Count != partCount ||
            req.Parts.Any(p => p is null || p.PartNumber < 1 || p.PartNumber > partCount || string.IsNullOrWhiteSpace(p.ETag)) ||
            req.Parts.Select(p => p.PartNumber).Distinct().Count() != partCount)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "invalid multipart parts");

        await _storage.CompleteAsync(upload.StorageKey, upload.StorageUploadId!,
            req.Parts.Select(p => new CompletedPart(p.PartNumber, p.ETag)).ToList(), ct);

        // Magic-number check on the real bytes now that they exist in storage (condition 1).
        var (detected, length) = await ReadHeaderAsync(upload.StorageKey, ct);

        if (length != upload.Size || length > _opt.Limits.MaxFileSize)
        {
            await _storage.DeleteAsync(upload.StorageKey, ct);
            upload.Status = FileUploadStatus.Aborted;
            await _db.SaveChangesAsync(ct);
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "uploaded file size does not match");
        }

        if (MagicNumbers.IsBlocked(detected, upload.OriginalName) ||
            MagicNumbers.IsImageMismatch(upload.DetectedMime, detected))
        {
            await _storage.DeleteAsync(upload.StorageKey, ct); // remove the bad object
            upload.Status = FileUploadStatus.Aborted;
            await _db.SaveChangesAsync(ct);
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "file type not allowed");
        }

        var stored = new StoredFile
        {
            Sha256 = upload.Sha256 ?? "", // claimed hash; verified asynchronously (Phase 2)
            Size = length,
            DetectedMime = detected,
            StorageKey = upload.StorageKey,
            Status = StoredFileStatus.Pending,
            RefCount = 0,
            ZeroSince = DateTime.UtcNow, // ref_count starts at 0; deletion timer starts now
            CreatedAt = DateTime.UtcNow,
        };
        _db.StoredFiles.Add(stored);
        await _db.SaveChangesAsync(ct);

        upload.Status = FileUploadStatus.Completed;
        upload.FileId = stored.Id;
        upload.DetectedMime = detected;
        await _db.SaveChangesAsync(ct);

        return new CompleteFileResponse { FileId = stored.Id, Status = stored.Status, Mime = detected };
    }

    public async Task AbortAsync(long userId, long uploadId, CancellationToken ct)
    {
        var upload = await _db.FileUploads.FirstOrDefaultAsync(u => u.Id == uploadId && u.UserId == userId, ct)
            ?? throw new ApiErrorException(StatusCodes.Status404NotFound, "upload not found");

        if (upload.Status != FileUploadStatus.Pending)
            return;

        if (upload.StorageUploadId is not null)
            await _storage.AbortAsync(upload.StorageKey, upload.StorageUploadId, ct);
        upload.Status = FileUploadStatus.Aborted;
        await _db.SaveChangesAsync(ct);
    }

    public async Task<DownloadResponse> DownloadAsync(long userId, long attachmentId, CancellationToken ct)
    {
        // {id} is the message_attachment id (permission is per message + room, not per hash).
        var att = await _db.MessageAttachments
                .Include(a => a.Message)
                .Include(a => a.File)
                .FirstOrDefaultAsync(a => a.Id == attachmentId, ct)
            ?? throw new ApiErrorException(StatusCodes.Status404NotFound, "file not found");

        if (!await _access.CanAccessAsync(userId, att.Message.RoomId, ct))
            throw new ApiErrorException(StatusCodes.Status404NotFound, "file not found");

        // Pending OR verified files are downloadable by members (condition 4).
        if (att.File.Status == StoredFileStatus.Rejected)
            throw new ApiErrorException(StatusCodes.Status404NotFound, "file not found");

        var dl = await _storage.PresignDownloadAsync(att.File.StorageKey, att.OriginalName, ct);
        return new DownloadResponse { Url = dl.Url, ExpiresIn = dl.ExpiresInSeconds };
    }

    // Presigned download for a server-generated thumbnail (same membership check).
    public async Task<DownloadResponse> ThumbnailAsync(long userId, long attachmentId, CancellationToken ct)
    {
        var att = await _db.MessageAttachments
                .Include(a => a.Message)
                .Include(a => a.File)
                .FirstOrDefaultAsync(a => a.Id == attachmentId, ct)
            ?? throw new ApiErrorException(StatusCodes.Status404NotFound, "file not found");

        if (!await _access.CanAccessAsync(userId, att.Message.RoomId, ct))
            throw new ApiErrorException(StatusCodes.Status404NotFound, "file not found");

        if (att.File.Status == StoredFileStatus.Rejected ||
            !att.File.DetectedMime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            throw new ApiErrorException(StatusCodes.Status404NotFound, "thumbnail not found");

        var thumb = att.ThumbnailFileId is null
            ? att.File
            : await _db.StoredFiles.FirstOrDefaultAsync(f => f.Id == att.ThumbnailFileId, ct);

        // Phase 1 item 4: never serve the original (with EXIF) as a thumbnail when a
        // stripped copy can be generated. Generate on demand and link it (the
        // verification job does the same for hash-claimed files).
        if (att.ThumbnailFileId is null && _thumbnails is not null
            && att.File.DetectedMime is ("image/jpeg" or "image/png" or "image/webp"))
        {
            var generated = await _thumbnails.GenerateAsync(att.File.StorageKey, att.File.DetectedMime, ct);
            if (generated is not null)
            {
                var thumbStored = new StoredFile
                {
                    Sha256 = Convert.ToHexString(SHA256.HashData(generated.Bytes)).ToLowerInvariant(),
                    Size = generated.Bytes.Length,
                    DetectedMime = "image/webp",
                    StorageKey = generated.StorageKey,
                    Status = StoredFileStatus.Verified,
                    RefCount = 0,
                    ZeroSince = DateTime.UtcNow,
                    CreatedAt = DateTime.UtcNow,
                };
                _db.StoredFiles.Add(thumbStored);
                await _db.SaveChangesAsync(ct);
                att.ThumbnailFileId = thumbStored.Id;
                att.Width = generated.Width;
                att.Height = generated.Height;
                await _db.SaveChangesAsync(ct);
                thumb = thumbStored;
            }
        }
        if (thumb is null || thumb.Status == StoredFileStatus.Rejected)
            throw new ApiErrorException(StatusCodes.Status404NotFound, "thumbnail not found");

        var dl = await _storage.PresignInlineAsync(thumb.StorageKey, thumb.DetectedMime, ct);
        return new DownloadResponse { Url = dl.Url, ExpiresIn = dl.ExpiresInSeconds };
    }

    // Download avatar file - accessible by any authenticated user (avatar exception)
    public async Task<DownloadResponse> DownloadAvatarAsync(long userId, long fileId, CancellationToken ct)
    {
        // Verify the file exists and is an image
        var file = await _db.StoredFiles.FirstOrDefaultAsync(f => f.Id == fileId, ct)
            ?? throw new ApiErrorException(StatusCodes.Status404NotFound, "file not found");

        if (file.Status == StoredFileStatus.Rejected)
            throw new ApiErrorException(StatusCodes.Status404NotFound, "file not found");

        if (!file.DetectedMime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            throw new ApiErrorException(StatusCodes.Status404NotFound, "file not found");

        // Verify this file is actually used as someone's avatar (user or room) (prevent abuse)
        var isAvatar = await _db.Users.AnyAsync(u => u.AvatarFileId == fileId, ct)
            || await _db.Rooms.AnyAsync(r => r.AvatarFileId == fileId, ct);
        if (!isAvatar)
            throw new ApiErrorException(StatusCodes.Status404NotFound, "file not found");

        var dl = await _storage.PresignInlineAsync(file.StorageKey, file.DetectedMime, ct);
        return new DownloadResponse { Url = dl.Url, ExpiresIn = dl.ExpiresInSeconds };
    }

    // Proves the client actually has the bytes behind a dedup hit before it can be used.
    public async Task PossessionAsync(long userId, long uploadId, PossessionRequest req, CancellationToken ct)
    {
        var upload = await _db.FileUploads.FirstOrDefaultAsync(
            u => u.Id == uploadId && u.UserId == userId && u.Status == FileUploadStatus.Pending && u.FileId != null, ct)
            ?? throw new ApiErrorException(StatusCodes.Status404NotFound, "upload not found");

        var file = await _db.StoredFiles.FirstOrDefaultAsync(f => f.Id == upload.FileId, ct)
            ?? throw new ApiErrorException(StatusCodes.Status404NotFound, "file not found");

        var expectedRanges = BuildPossessionRanges(upload.Id, file.Size);
        if (req.Proofs is null || req.Proofs.Count != expectedRanges.Count)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "possession check failed");

        for (var i = 0; i < expectedRanges.Count; i++)
        {
            var p = req.Proofs[i];
            var expected = expectedRanges[i];
            if (p is null || p.Offset != expected.Offset || p.Length != expected.Length ||
                string.IsNullOrEmpty(p.Sha256) || p.Sha256.Length != 64)
                throw new ApiErrorException(StatusCodes.Status400BadRequest, "possession check failed");

            var bytes = await _storage.ReadRangeAsync(file.StorageKey, p.Offset, p.Length, ct);
            if (bytes.Length != p.Length)
                throw new ApiErrorException(StatusCodes.Status400BadRequest, "possession check failed");

            var hex = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (!string.Equals(hex, p.Sha256?.Trim().ToLowerInvariant(), StringComparison.Ordinal))
                throw new ApiErrorException(StatusCodes.Status400BadRequest, "possession check failed");
        }

        // Self-heal stale classifications: rows stored before a detector fix
        // (e.g. videos saved as audio/mp4) are re-detected on dedup re-use so
        // every later attachment of this content gets the correct mime.
        try
        {
            var (detected, _) = await ReadHeaderAsync(file.StorageKey, ct);
            if (!string.Equals(detected, file.DetectedMime, StringComparison.Ordinal)
                && !MagicNumbers.IsBlocked(detected, upload.OriginalName))
            {
                file.DetectedMime = detected;
                upload.DetectedMime = detected;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* keep the stored mime when re-detection fails */ }

        upload.Status = FileUploadStatus.Completed;
        await _db.SaveChangesAsync(ct);
    }

    // 3 random 64 KB ranges for the possession challenge.
    private List<RangeDto> BuildPossessionRanges(long uploadId, long size)
    {
        var ranges = new List<RangeDto>();
        var len = (int)Math.Min(64 * 1024, size);
        if (len <= 0) return ranges;
        var maxOffset = size - len;
        for (var i = 0; i < 3; i++)
        {
            var seed = Encoding.UTF8.GetBytes($"file-possession-v1:{uploadId}:{size}:{i}");
            var digest = HMACSHA256.HashData(_possessionKey, seed);
            var random = BinaryPrimitives.ReadUInt64BigEndian(digest);
            var off = maxOffset == 0 ? 0 : (long)(random % ((ulong)maxOffset + 1));
            ranges.Add(new RangeDto { Offset = off, Length = len });
        }
        return ranges;
    }

    private async Task<long> GetUserStoredBytesAsync(long userId, CancellationToken ct)
    {
        var attachedFileIds = _db.MessageAttachments
            .Where(a => a.Message.SenderId == userId)
            .Select(a => a.FileId)
            .Distinct();
        var attachedBytes = await _db.StoredFiles
            .Where(f => attachedFileIds.Contains(f.Id))
            .SumAsync(f => (long?)f.Size, ct) ?? 0;

        var unattachedCompletedFileIds = _db.FileUploads
            .Where(u => u.UserId == userId &&
                        u.Status == FileUploadStatus.Completed &&
                        u.FileId != null &&
                        !_db.MessageAttachments.Any(a => a.FileId == u.FileId))
            .Select(u => u.FileId!.Value)
            .Distinct();
        var unattachedCompletedBytes = await _db.StoredFiles
            .Where(f => unattachedCompletedFileIds.Contains(f.Id))
            .SumAsync(f => (long?)f.Size, ct) ?? 0;

        var inFlightBytes = await _db.FileUploads
            .Where(u => u.UserId == userId &&
                        u.Status == FileUploadStatus.Pending &&
                        u.FileId == null)
            .SumAsync(u => (long?)u.Size, ct) ?? 0;

        return attachedBytes + unattachedCompletedBytes + inFlightBytes;
    }

    // Reads the object's first bytes (for magic detection) and its length.
    // Also reads a tail window: ISO-BMFF/EBML muxers often put the moov /
    // Tracks metadata at the end, which is where audio-only recordings can
    // be told apart from videos.
    private async Task<(string Mime, long Length)> ReadHeaderAsync(string key, CancellationToken ct)
    {
        using var obj = await _storage.OpenReadAsync(key, ct);
        var buf = new byte[4096];
        var total = 0;
        while (total < buf.Length)
        {
            var read = await obj.Stream.ReadAsync(buf.AsMemory(total, buf.Length - total), ct);
            if (read <= 0) break;
            total += read;
        }
        if (obj.Length > total)
        {
            try
            {
                var tailLength = (int)Math.Min(256 * 1024, obj.Length);
                var tail = await _storage.ReadRangeAsync(key, obj.Length - tailLength, tailLength, ct);
                return (MagicNumbers.Detect(buf.AsSpan(0, total), tail), obj.Length);
            }
            catch (OperationCanceledException) { throw; }
            catch { /* fall through to head-only detection */ }
        }
        return (MagicNumbers.Detect(buf.AsSpan(0, total)), obj.Length);
    }
}