using System.Net.Http.Json;
using System.Text.Json;
using ChatRoom.Api.Data.Entities;

namespace ChatRoom.Tests;

public static class IntegrationHelpers
{
    public static async Task<(string token, long userId, string username)> RegisterAndLoginAsync(
        CustomWebApplicationFactory factory, string username, string email, string password = "MySecret123", bool configureSettings = true)
    {
        var client = factory.CreateClient();

        var reg = await client.PostAsJsonAsync("/api/auth/register/", new
        {
            username, email, password, password2 = password,
        });
        reg.EnsureSuccessStatusCode();

        var login = await client.PostAsJsonAsync("/api/auth/login/", new { username, password });
        login.EnsureSuccessStatusCode();
        var loginBody = await login.Content.ReadFromJsonAsync<JsonElement>();
        var token = loginBody.GetProperty("access").GetString()!;

        // user id from the profile endpoint
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        var profile = await client.GetFromJsonAsync<JsonElement>("/api/auth/profile/");
        var userId = profile.GetProperty("id").GetInt64();

        // Update settings for test users to be more permissive (allow adding to groups, no message approval required)
        if (configureSettings)
        {
            await client.PutAsJsonAsync("/api/chat/settings", new
            {
                add_to_groups = "everyone",
                require_message_approval = false,
                robot_enabled = false,
            });
        }

        return (token, userId, username);
    }

    public static async Task<long> CreateMessageAsync(CustomWebApplicationFactory factory, long roomId, long senderId, string content)
    {
        using var scope = factory.CreateContext();
        var msg = new Message { RoomId = roomId, SenderId = senderId, Content = content, Timestamp = DateTime.UtcNow };
        scope.Messages.Add(msg);
        await scope.SaveChangesAsync();
        return msg.Id;
    }
}