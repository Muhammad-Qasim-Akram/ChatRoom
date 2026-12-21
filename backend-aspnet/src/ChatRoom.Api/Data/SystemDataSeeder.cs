using ChatRoom.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace ChatRoom.Api.Data;

public static class SystemDataSeeder
{
    public static async Task SeedAsync(AppDbContext db, CancellationToken ct = default)
    {
        var botUser = await db.Users.FirstOrDefaultAsync(user => user.Username == "robot", ct);
        if (botUser is null)
        {
            botUser = new User
            {
                Username = "robot",
                NormalizedUsername = "ROBOT",
                Email = "robot@chatroom.local",
                NormalizedEmail = "ROBOT@CHATROOM.LOCAL",
                Password = "",
                IsActive = true,
                IsSuperuser = false,
                IsStaff = false,
                DateJoined = DateTime.UtcNow,
                DisplayName = "Robot",
            };
            db.Users.Add(botUser);
            await db.SaveChangesAsync(ct);
        }

        var botProfile = await db.UserProfiles.FirstOrDefaultAsync(profile => profile.UserId == botUser.Id, ct);
        if (botProfile is null)
        {
            db.UserProfiles.Add(new UserProfile
            {
                UserId = botUser.Id,
                Bio = "ChatRoom assistant — I can chat, describe images, and speak voice notes.",
                IsOnline = false,
                LastSeen = DateTime.MinValue,
            });
        }
        else
        {
            // Robot is an on-demand assistant, not a connected realtime user.
            // Clear stale online state without changing its last-seen timestamp.
            botProfile.IsOnline = false;
        }

        await db.SaveChangesAsync(ct);
    }
}
