using Microsoft.AspNetCore.TestHost;
using System.Net.WebSockets;

namespace ChatRoom.Tests;

// Real WebSocket connections against the in-memory TestServer (no TCP, no connection-refused).
public static class TestWebSocket
{
    // pathAndQuery e.g. "/ws/chat/general/?token=abc".
    // Retries transient handshake 500s: on the shared in-memory SQLite
    // connection a background callback (presence timers) can briefly hold
    // active statements and fail the auth query during connect.
    public static async Task<WebSocket> ConnectAsync(TestServer server, string pathAndQuery)
    {
        var uri = new Uri("ws://localhost" + pathAndQuery);
        for (var attempt = 0; ; attempt++)
        {
            var client = server.CreateWebSocketClient();
            try
            {
                return await client.ConnectAsync(uri, CancellationToken.None);
            }
            catch (Exception) when (attempt < 5)
            {
                await Task.Delay(250);
            }
        }
    }

    // Send a text frame.
    public static Task SendAsync(WebSocket socket, string json, CancellationToken ct = default)
        => socket.SendAsync(System.Text.Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);

    // Receive one text frame and deserialize it.
    public static async Task<System.Text.Json.JsonElement> ReceiveAsync(WebSocket socket, CancellationToken ct = default)
    {
        var buf = new byte[8192];
        var res = await socket.ReceiveAsync(buf, ct);
        return System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(
            System.Text.Encoding.UTF8.GetString(buf, 0, res.Count));
    }

    // Receive frames until one matches the given type (skips user_join etc.).
    public static async Task<System.Text.Json.JsonElement> ReceiveTypeAsync(WebSocket socket, string type, CancellationToken ct = default)
    {
        for (var i = 0; i < 10; i++)
        {
            var el = await ReceiveAsync(socket, ct);
            if (el.GetProperty("type").GetString() == type) return el;
        }
        throw new InvalidOperationException($"frame {type} not received");
    }
}