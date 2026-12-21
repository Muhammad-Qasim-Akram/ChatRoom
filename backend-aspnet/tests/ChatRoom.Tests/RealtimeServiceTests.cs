using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Files;
using ChatRoom.Api.Realtime;
using ChatRoom.Api.Services;
using ChatRoom.Api.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace ChatRoom.Tests;

public class RealtimeServiceTests
{
    private static async Task<(RealtimeService svc, AppDbContext db, User a, User b, Room room)> SeedAsync()
    {
        var (db, _) = await TestDb.NewAsync();

        var a = new User 
        { 
            Username = "alice", 
            NormalizedUsername = "alice",
            Email = "alice@test.com",
            NormalizedEmail = "alice@test.com",
            Password = "x", 
            DateJoined = DateTime.UtcNow,
            IsActive = true
        };
        var b = new User 
        { 
            Username = "bob", 
            NormalizedUsername = "bob",
            Email = "bob@test.com",
            NormalizedEmail = "bob@test.com",
            Password = "x", 
            DateJoined = DateTime.UtcNow,
            IsActive = true
        };
        db.Users.AddRange(a, b);
        await db.SaveChangesAsync();

        db.UserProfiles.AddRange(
            new UserProfile { UserId = a.Id, LastSeen = DateTime.UtcNow },
            new UserProfile { UserId = b.Id, LastSeen = DateTime.UtcNow });

        var room = new Room { Name = "General", Slug = "general", CreatedAt = DateTime.UtcNow };
        room.RoomMembers.Add(new RoomMember { User = a, Role = RoomRoles.Owner, JoinedAt = DateTime.UtcNow });
        room.RoomMembers.Add(new RoomMember { User = b, Role = RoomRoles.Member, JoinedAt = DateTime.UtcNow });
        db.Rooms.Add(room);
        await db.SaveChangesAsync();

        return (
            new RealtimeService(
                db,
                new RoomAccessService(db),
                new WebSocketRoomConnectionManager(),
                new WebSocketUserConnectionManager(),
                Options.Create(new StorageOptions()),
                new FakeFileStorage(),
                NullLogger<RealtimeService>.Instance,
                new FakeRobotService()),
            db, a, b, room);
    }

    [Fact]
    public async Task SaveMessage_Persists_Message_And_Notifies_Other_Member_Only()
    {
        var (svc, db, a, b, room) = await SeedAsync();

        var frame = await svc.SaveMessageAsync(a, room, "hello", Array.Empty<IncomingAttachment>(), CancellationToken.None);

        Assert.NotNull(frame);
        Assert.Contains("\"type\":\"message\"", frame);
        Assert.Contains("hello", frame);

        Assert.Equal(1, await db.Messages.CountAsync());
        // bob (other member) gets a notification; alice (sender) does not.
        Assert.Equal(1, await db.Notifications.CountAsync(n => n.RecipientId == b.Id));
        Assert.Equal(0, await db.Notifications.CountAsync(n => n.RecipientId == a.Id));
    }

    [Fact]
    public async Task ToggleReaction_Adds_Then_Removes()
    {
        var (svc, db, a, _, room) = await SeedAsync();
        await svc.SaveMessageAsync(a, room, "x", Array.Empty<IncomingAttachment>(), CancellationToken.None);
        var messageId = await db.Messages.Select(m => m.Id).FirstAsync();

        var added = await svc.ToggleReactionAsync(a, room, messageId, "👍", CancellationToken.None);
        Assert.Contains("\"action\":\"added\"", added);
        Assert.Equal(1, await db.MessageReactions.CountAsync());

        var removed = await svc.ToggleReactionAsync(a, room, messageId, "👍", CancellationToken.None);
        Assert.Contains("\"action\":\"removed\"", removed);
        Assert.Equal(0, await db.MessageReactions.CountAsync());
    }

    [Fact]
    public async Task SetOnline_Updates_Profile()
    {
        var (svc, db, a, _, _) = await SeedAsync();

        await svc.SetOnlineAsync(a, true, CancellationToken.None);
        Assert.True(await db.UserProfiles.Where(p => p.UserId == a.Id).Select(p => p.IsOnline).FirstAsync());

        await svc.SetOnlineAsync(a, false, CancellationToken.None);
        Assert.False(await db.UserProfiles.Where(p => p.UserId == a.Id).Select(p => p.IsOnline).FirstAsync());
    }

    [Fact]
    public async Task RobotRemainsOfflineInRealtimePresenceWithoutChangingLastSeen()
    {
        var (svc, db, viewer, robot, room) = await SeedAsync();
        robot.Username = "robot";
        robot.NormalizedUsername = "ROBOT";
        room.RoomType = RoomTypes.Direct;
        var profile = await db.UserProfiles.SingleAsync(p => p.UserId == robot.Id);
        profile.IsOnline = true;
        profile.LastSeen = DateTime.UtcNow.AddDays(-2);
        var lastSeen = profile.LastSeen;
        await db.SaveChangesAsync();

        await svc.SetOnlineAsync(robot, true, CancellationToken.None);
        await svc.BroadcastPresenceAsync(robot, true, CancellationToken.None);
        var presence = await svc.GetPresenceAsync(viewer.Id, new[] { "robot" }, CancellationToken.None);

        Assert.False(profile.IsOnline);
        Assert.Equal(lastSeen, profile.LastSeen);
        Assert.Single(presence);
        Assert.False(presence[0].IsOnline);
    }

    [Fact]
    public async Task SaveMessage_AdvancesLastMessagePointer_AndSenderReadPointer()
    {
        var (svc, db, a, b, room) = await SeedAsync();

        await svc.SaveMessageAsync(a, room, "one", Array.Empty<IncomingAttachment>(), CancellationToken.None);
        await svc.SaveMessageAsync(b, room, "two", Array.Empty<IncomingAttachment>(), CancellationToken.None);

        var trackedRoom = await db.Rooms.AsNoTracking().FirstAsync(r => r.Id == room.Id);
        var lastId = await db.Messages.MaxAsync(m => m.Id);
        Assert.Equal(lastId, trackedRoom.LastMessageId);
        Assert.NotNull(trackedRoom.LastMessageAt);

        // Each sender's read pointer is at their own latest message only.
        Assert.Equal(lastId - 1, await db.RoomMembers.Where(m => m.RoomId == room.Id && m.UserId == a.Id).Select(m => m.LastReadMessageId).FirstAsync());
        Assert.Equal(lastId, await db.RoomMembers.Where(m => m.RoomId == room.Id && m.UserId == b.Id).Select(m => m.LastReadMessageId).FirstAsync());
    }

    [Fact]
    public async Task SaveMessage_RejectsTooManyAttachments()
    {
        var (svc, db, a, _, room) = await SeedAsync();
        var attachments = Enumerable.Range(1, 11)
            .Select(i => new IncomingAttachment(i, $"file-{i}.txt"))
            .ToArray();

        var frame = await svc.SaveMessageAsync(
            a, room, "files", attachments, CancellationToken.None, "client-1");

        Assert.Contains("\"type\":\"message_error\"", frame);
        Assert.Contains("\"code\":\"too_many_attachments\"", frame);
        Assert.Equal(0, await db.Messages.CountAsync());
    }
}
