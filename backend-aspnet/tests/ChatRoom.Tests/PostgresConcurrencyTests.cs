using System.Security.Cryptography;
using System.Text;
using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.BackgroundServices;
using ChatRoom.Api.Dtos;
using ChatRoom.Api.Realtime;
using ChatRoom.Api.Services;
using ChatRoom.Api.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace ChatRoom.Tests;

// Fix 2: REAL PostgreSQL integration tests for the delete-vs-dedup race.
// These run against a throwaway "chatroom_test" database on the local server
// (schema built from the real EF migrations, so the FOR UPDATE / zero_since
// behaviour matches production). The in-memory SQLite tests cannot exercise
// row locking, so the concurrency invariants are only proven here.
//
// Connection strings are supplied through the explicit environment variable only.
// The Database name is always rewritten to "chatroom_test".
public class PostgresConcurrencyTests : IAsyncLifetime
{
    private const string DbName = "chatroom_test";
    private string _conn = null!;      // to chatroom_test
    private string _master = null!;    // to the "postgres" maintenance db
    private long _userId;
    private long _roomId;
    private string[] _pendingAtFixtureStart = Array.Empty<string>();
    private readonly IRoomConnectionManager _manager = new WebSocketRoomConnectionManager();
    private readonly FakeFileStorage _storage = new();
    private readonly IOptions<StorageOptions> _opts = Options.Create(new StorageOptions
    {
        Limits = new StorageOptions.LimitsOptions { MinHashSkipBytes = 0 },
    });
    private readonly IOptions<JwtOptions> _jwt = Options.Create(new JwtOptions
    {
        SigningKey = "test-possession-key",
    });

    private AppDbContext NewContext(string? applicationName = null)
    {
        var connectionString = string.IsNullOrEmpty(applicationName)
            ? _conn
            : new NpgsqlConnectionStringBuilder(_conn) { ApplicationName = applicationName }.ConnectionString;
        return new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);
    }

    private async Task<bool> IsWaitingOnSqlAsync(string applicationName, string sqlFragment)
    {
        await using var connection = new NpgsqlConnection(_conn);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM pg_stat_activity " +
            "WHERE application_name = @app AND state = 'active' AND wait_event_type = 'Lock' " +
            "AND query ILIKE @query)", connection);
        command.Parameters.AddWithValue("app", applicationName);
        command.Parameters.AddWithValue("query", $"%{sqlFragment}%");
        return (bool)(await command.ExecuteScalarAsync())!;
    }

    private async Task<bool> WaitForSqlLockAsync(string applicationName, string sqlFragment)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (await IsWaitingOnSqlAsync(applicationName, sqlFragment)) return true;
            await Task.Delay(50);
        }
        return false;
    }

    public async Task InitializeAsync()
    {
        var baseConn = ResolveConnectionString()
            ?? throw new InvalidOperationException(
                "No PostgreSQL connection string. Set TestPostgres__ConnectionString to a restored test database.");
        var b = new NpgsqlConnectionStringBuilder(baseConn);
        _master = new NpgsqlConnectionStringBuilder(baseConn) { Database = "postgres" }.ConnectionString;
        b.Database = DbName;
        _conn = b.ConnectionString;

        await EnsureDatabaseAsync();
        using var db = NewContext();
        _pendingAtFixtureStart = (await db.Database.GetPendingMigrationsAsync()).ToArray();
        await db.Database.MigrateAsync(); // real schema, incl. zero_since

        // Seed one user + one public room reused by every iteration.
        var user = new User
        {
            Username = "race_user", Email = "race@x.com", Password = "x",
            NormalizedUsername = "RACE_USER", NormalizedEmail = "RACE@X.COM",
            IsActive = true, DateJoined = DateTime.UtcNow,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var room = new Room
        {
            Name = "race-room", Slug = "race-room", RoomType = RoomTypes.Public,
            CreatedAt = DateTime.UtcNow, CreatedBy = user.Id,
        };
        room.RoomMembers.Add(new RoomMember { User = user, Role = RoomRoles.Owner, JoinedAt = DateTime.UtcNow });
        db.Rooms.Add(room);
        await db.SaveChangesAsync();
        _userId = user.Id;
        _roomId = room.Id;
    }

    public async Task DisposeAsync()
    {
        // Reset the schema so the next test class starts clean.
        await using var conn = new NpgsqlConnection(_conn);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "DROP SCHEMA public CASCADE; CREATE SCHEMA public;", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task PendingMigrationsAreAppliedAndRepeatedApplyIsSafe()
    {
        await using var db = NewContext();

        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();

        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToHashSet(StringComparer.Ordinal);
        var pending = await db.Database.GetPendingMigrationsAsync();
        Assert.All(_pendingAtFixtureStart, migration => Assert.Contains(migration, applied));
        Assert.Empty(pending);
        Assert.NotEmpty(db.Database.GetMigrations());
    }

    private async Task EnsureDatabaseAsync()
    {
        await using var conn = new NpgsqlConnection(_master);
        await conn.OpenAsync();
        await using var check = new NpgsqlCommand(
            "SELECT 1 FROM pg_database WHERE datname = @n", conn);
        check.Parameters.AddWithValue("n", DbName);
        if (await check.ExecuteScalarAsync() is null)
        {
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{DbName}\"", conn);
            await create.ExecuteNonQueryAsync();
        }
    }

    private static string? ResolveConnectionString()
        => Environment.GetEnvironmentVariable("TestPostgres__ConnectionString");

    // One stored_files row (ref_count = 1) + one message + one attachment pointing at it.
    private async Task<(long FileId, long MessageId)> SeedFileWithAttachmentAsync(AppDbContext db, string sha, long size)
    {
        var file = new StoredFile
        {
            Sha256 = sha, Size = size, DetectedMime = "application/octet-stream",
            StorageKey = "k-" + Guid.NewGuid().ToString("N"), Status = StoredFileStatus.Verified,
            RefCount = 1, ZeroSince = null, CreatedAt = DateTime.UtcNow,
        };
        db.StoredFiles.Add(file);
        await db.SaveChangesAsync();

        var msg = new Message { RoomId = _roomId, SenderId = _userId, Content = "x", Timestamp = DateTime.UtcNow };
        db.Messages.Add(msg);
        await db.SaveChangesAsync();

        db.MessageAttachments.Add(new MessageAttachment
        {
            MessageId = msg.Id, FileId = file.Id, OriginalName = "a.bin", Kind = AttachmentKind.File,
        });
        await db.SaveChangesAsync();
        return (file.Id, msg.Id);
    }

    private MessagesService NewMessages(AppDbContext db) => new(db, new RoomAccessService(db), _manager, new FakeRobotService(), _storage);
    private FilesService NewFiles(AppDbContext db) => new(db, new RoomAccessService(db), _storage, _opts, _jwt);

    // Delete a message and a dedup /init on the same hash run at the same time.
    // Invariant: ref_count never goes negative, the file survives (dedup cleared
    // zero_since), and no attachment is left pointing at a gone file.
    [Fact]
    public async Task ConcurrentDeleteVsDedup_RefCountNeverNegative_NoOrphanAttachment()
    {
        const int iterations = 15;
        for (var i = 0; i < iterations; i++)
        {
            var data = Encoding.ASCII.GetBytes(new string((char)('a' + i), 700));
            var sha = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

            long fileId, messageId;
            using (var db = NewContext())
                (fileId, messageId) = await SeedFileWithAttachmentAsync(db, sha, data.Length);

            var del = Task.Run(async () =>
            {
                await using var db = NewContext();
                return await NewMessages(db).DeleteAsync(_userId, messageId, forEveryone: true, ct: CancellationToken.None);
            });
            var init = Task.Run(async () =>
            {
                await using var db = NewContext();
                return await NewFiles(db).InitAsync(_userId, new InitFileRequest
                {
                    Name = "a.bin", Size = data.Length, Mime = "application/octet-stream",
                    RoomId = _roomId, Sha256 = sha,
                }, CancellationToken.None);
            });

            await Task.WhenAll(del, init);

            await using var db2 = NewContext();
            var file = await db2.StoredFiles.FirstOrDefaultAsync(f => f.Id == fileId);
            Assert.NotNull(file);                       // dedup hit must keep the object alive
            Assert.True(file!.RefCount >= 0, $"ref_count went negative: {file.RefCount}");
            var attCount = await db2.MessageAttachments.CountAsync(a => a.FileId == fileId);
            Assert.Equal(0, attCount);                  // the message (and its attachment) is gone
            Assert.Equal(attCount, file.RefCount);      // ref_count mirrors live attachments
        }
    }

    // Many threads delete the SAME message concurrently (idempotent delete).
    // Invariant: ref_count floors at 0 (never negative), no attachment survives.
    [Fact]
    public async Task ManyConcurrentDeletes_RefCountFloorsAtZero()
    {
        var data = Encoding.ASCII.GetBytes(new string('z', 512));
        var sha = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

        long fileId, messageId;
        using (var db = NewContext())
            (fileId, messageId) = await SeedFileWithAttachmentAsync(db, sha, data.Length);

        var tasks = Enumerable.Range(0, 10).Select(_ => Task.Run(async () =>
        {
            await using var db = NewContext();
            return await NewMessages(db).DeleteAsync(_userId, messageId, forEveryone: true, ct: CancellationToken.None);
        })).ToArray();
        await Task.WhenAll(tasks);

        await using var db2 = NewContext();
        var file = await db2.StoredFiles.FirstOrDefaultAsync(f => f.Id == fileId);
        Assert.NotNull(file);
        Assert.Equal(0, file!.RefCount);
        Assert.Equal(0, await db2.MessageAttachments.CountAsync(a => a.FileId == fileId));
    }

    [Fact]
    public async Task CleanupVsDedup_DedupWinsRowLock_OrphanIsPreserved()
    {
        var data = Encoding.ASCII.GetBytes(new string('d', 700));
        var sha = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        const string key = "cleanup-dedup-race";
        long fileId;
        using (var db = NewContext())
        {
            var file = new StoredFile
            {
                Sha256 = sha,
                Size = data.Length,
                DetectedMime = "application/octet-stream",
                StorageKey = key,
                Status = StoredFileStatus.Verified,
                RefCount = 0,
                ZeroSince = DateTime.UtcNow.AddHours(-25),
                CreatedAt = DateTime.UtcNow.AddHours(-25),
            };
            db.StoredFiles.Add(file);
            await db.SaveChangesAsync();
            fileId = file.Id;
        }

        _storage.PutObject(key, data);

        var dedupApp = "dedup-lock-" + Guid.NewGuid().ToString("N");
        var cleanupApp = "cleanup-lock-" + Guid.NewGuid().ToString("N");
        var cleanupConnection = new NpgsqlConnectionStringBuilder(_conn) { ApplicationName = cleanupApp }.ConnectionString;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped(_ => new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(cleanupConnection).Options));
        services.AddSingleton<IFileStorage>(_storage);
        using var provider = services.BuildServiceProvider();
        var cleanup = new UploadCleanupService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<UploadCleanupService>.Instance,
            Options.Create(new StorageOptions { Bucket = "test-bucket" }));

        await using var lockConnection = new NpgsqlConnection(_conn);
        await lockConnection.OpenAsync();
        await using var lockTransaction = await lockConnection.BeginTransactionAsync();
        await using (var lockCommand = new NpgsqlCommand(
                         "SELECT id FROM stored_files WHERE id = @id FOR UPDATE", lockConnection, lockTransaction))
        {
            lockCommand.Parameters.AddWithValue("id", fileId);
            await lockCommand.ExecuteScalarAsync();
        }

        var dedupTask = Task.Run(async () =>
        {
            await using var db = NewContext(dedupApp);
            return await NewFiles(db).InitAsync(_userId, new InitFileRequest
            {
                Name = "same.bin",
                Size = data.Length,
                Mime = "application/octet-stream",
                RoomId = _roomId,
                Sha256 = sha,
            }, CancellationToken.None);
        });
        var dedupWaited = await WaitForSqlLockAsync(dedupApp, "UPDATE stored_files SET zero_since = NULL");

        var cleanupTask = cleanup.CleanupOnceAsync(CancellationToken.None);
        var cleanupWaited = await WaitForSqlLockAsync(cleanupApp, "FOR UPDATE");

        await lockTransaction.CommitAsync();
        var dedup = await dedupTask;
        await cleanupTask;

        Assert.True(dedupWaited, "dedup did not block on the held stored_files row lock");
        Assert.True(cleanupWaited, "cleanup did not block on the held stored_files row lock");
        Assert.True(dedup.Dedup);
        await using var verify = NewContext();
        var surviving = await verify.StoredFiles.FindAsync(fileId);
        Assert.NotNull(surviving);
        Assert.Equal(0, surviving!.RefCount);
        Assert.Null(surviving.ZeroSince);
        Assert.True(_storage.HasObject(key));
    }

    [Fact]
    public async Task ConcurrentDirectCallStarts_MergeIntoOneCall()
    {
        long secondUserId;
        long directRoomId;
        await using (var setup = NewContext())
        {
            var secondUser = new User
            {
                Username = "race_call_user",
                Email = "race-call@x.com",
                Password = "x",
                NormalizedUsername = "RACE_CALL_USER",
                NormalizedEmail = "RACE-CALL@X.COM",
                IsActive = true,
                DateJoined = DateTime.UtcNow,
            };
            setup.Users.Add(secondUser);
            await setup.SaveChangesAsync();
            secondUserId = secondUser.Id;

            var directRoom = new Room
            {
                Name = $"direct-{_userId}-{secondUserId}",
                Slug = $"direct-{_userId}-{secondUserId}",
                RoomType = RoomTypes.Direct,
                PairKey = $"{Math.Min(_userId, secondUserId)}:{Math.Max(_userId, secondUserId)}",
                CreatedAt = DateTime.UtcNow,
                CreatedBy = _userId,
            };
            var firstUser = await setup.Users.FirstAsync(user => user.Id == _userId);
            directRoom.RoomMembers.Add(new RoomMember { User = firstUser, Role = RoomRoles.Owner, JoinedAt = DateTime.UtcNow });
            directRoom.RoomMembers.Add(new RoomMember { User = secondUser, Role = RoomRoles.Member, JoinedAt = DateTime.UtcNow });
            setup.Rooms.Add(directRoom);
            await setup.SaveChangesAsync();
            directRoomId = directRoom.Id;
        }

        var users = new WebSocketUserConnectionManager();
        var roomConnections = new WebSocketRoomConnectionManager();
        var provider = new FakeCallProvider();
        var rateLimiter = new InMemoryCallInviteRateLimiter();
        var options = Options.Create(new CallsOptions());
        var liveKit = Options.Create(new LiveKitOptions());

        async Task<ChatRoom.Api.Dtos.CallDto> StartAsAsync(long userId)
        {
            await using var db = NewContext();
            var service = new CallsService(
                db,
                new RoomAccessService(db),
                roomConnections,
                users,
                provider,
                rateLimiter,
                options,
                liveKit,
                NullLogger<CallsService>.Instance);
            var slug = await db.Rooms.Where(room => room.Id == directRoomId)
                .Select(room => room.Slug).SingleAsync();
            return await service.StartAsync(userId, new StartCallRequest
            {
                RoomSlug = slug,
                Type = "video",
            }, CancellationToken.None);
        }

        var outcomes = await Task.WhenAll(
            Task.Run(() => StartAsAsync(_userId)),
            Task.Run(() => StartAsAsync(secondUserId)));

        Assert.Equal(outcomes[0].Id, outcomes[1].Id);
        await using var verify = NewContext();
        Assert.Equal(1, await verify.Calls.CountAsync(call =>
            call.RoomId == directRoomId &&
            (call.Status == CallStatuses.Ringing || call.Status == CallStatuses.Active)));
    }
}
