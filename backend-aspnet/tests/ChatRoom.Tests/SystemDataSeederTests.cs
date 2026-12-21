using ChatRoom.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace ChatRoom.Tests;

public sealed class SystemDataSeederTests
{
    [Fact]
    public async Task StartupReportsPendingMigrationsWithoutChangingSchema()
    {
        var (db, connection) = await TestDb.NewAsync();
        await using var ownedConnection = connection;
        await using var ownedDb = db;
        var schemaBefore = await ReadSchemaObjectsAsync(db);
        var expectedPending = db.Database.GetMigrations().First();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DatabaseStartupInitializer.InitializeAsync(db));

        Assert.Contains("pending EF Core migrations", error.Message);
        Assert.Contains(expectedPending, error.Message);
        Assert.Equal(schemaBefore, await ReadSchemaObjectsAsync(db));
    }

    [Fact]
    public async Task SeederCreatesRobotOfflineWithoutChangingSchema()
    {
        var (db, connection) = await TestDb.NewAsync();
        await using var ownedConnection = connection;
        await using var ownedDb = db;
        var schemaBefore = await ReadSchemaObjectsAsync(db);

        await SystemDataSeeder.SeedAsync(db);
        var robot = await db.Users.SingleAsync(user => user.Username == "robot");
        var profile = await db.UserProfiles.SingleAsync(item => item.UserId == robot.Id);
        Assert.False(profile.IsOnline);
        Assert.Equal("ChatRoom assistant — I can chat, describe images, and speak voice notes.", profile.Bio);
        Assert.Equal(DateTime.MinValue, profile.LastSeen);
        Assert.Equal(schemaBefore, await ReadSchemaObjectsAsync(db));
    }

    [Fact]
    public async Task SeederClearsStaleRobotOnlineFlagAndPreservesProfileAndLastSeen()
    {
        var (db, connection) = await TestDb.NewAsync();
        await using var ownedConnection = connection;
        await using var ownedDb = db;
        await SystemDataSeeder.SeedAsync(db);
        var robot = await db.Users.SingleAsync(user => user.Username == "robot");
        var profile = await db.UserProfiles.SingleAsync(item => item.UserId == robot.Id);

        profile.IsOnline = true;
        profile.Bio = "existing profile bio";
        profile.AvatarUrl = "https://example.test/robot.png";
        profile.LastSeen = DateTime.UtcNow.AddDays(-1);
        robot.DisplayName = "preserve existing user";
        robot.Email = "preserve-robot@example.test";
        await db.SaveChangesAsync();
        var oldLastSeen = profile.LastSeen;

        await SystemDataSeeder.SeedAsync(db);

        Assert.Equal("preserve existing user", robot.DisplayName);
        Assert.Equal("preserve-robot@example.test", robot.Email);
        Assert.Equal("existing profile bio", profile.Bio);
        Assert.Equal("https://example.test/robot.png", profile.AvatarUrl);
        Assert.False(profile.IsOnline);
        Assert.Equal(oldLastSeen, profile.LastSeen);
    }

    [Fact]
    public async Task SeederDoesNotChangeOrdinaryUserPresence()
    {
        var (db, connection) = await TestDb.NewAsync();
        await using var ownedConnection = connection;
        await using var ownedDb = db;
        var user = new ChatRoom.Api.Data.Entities.User
        {
            Username = "alice",
            NormalizedUsername = "ALICE",
            Email = "alice@example.test",
            NormalizedEmail = "ALICE@EXAMPLE.TEST",
            Password = "x",
            IsActive = true,
            DateJoined = DateTime.UtcNow,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var lastSeen = DateTime.UtcNow.AddHours(-1);
        var profile = new ChatRoom.Api.Data.Entities.UserProfile { UserId = user.Id, IsOnline = true, LastSeen = lastSeen };
        db.UserProfiles.Add(profile);
        await db.SaveChangesAsync();

        await SystemDataSeeder.SeedAsync(db);

        Assert.True(profile.IsOnline);
        Assert.Equal(lastSeen, profile.LastSeen);
    }

    private static async Task<string[]> ReadSchemaObjectsAsync(AppDbContext db)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT type || ':' || name FROM sqlite_master WHERE type IN ('table', 'index') ORDER BY type, name";
        await using var reader = await command.ExecuteReaderAsync();
        var objects = new List<string>();
        while (await reader.ReadAsync()) objects.Add(reader.GetString(0));
        return objects.ToArray();
    }
}
