using System.IdentityModel.Tokens.Jwt;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Realtime;
using ChatRoom.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace ChatRoom.Api.Middleware;

// Raw WebSocket endpoint at the SAME path the Django Channels consumer used:
//   ws/chat/{room_slug}/?ticket=<single-use ticket>
// It speaks the SAME JSON frames (message / reaction / user_join / user_leave).
// All fan-out goes through IRoomConnectionManager, so this can be swapped for
// SignalR later without touching the frontend.
public class ChatWebSocketMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IRoomConnectionManager _manager;
    private readonly IUserConnectionManager _userConnections;
    private readonly JwtOptions _jwt;

    private static readonly JsonSerializerOptions FrameJsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new UtcDateTimeJsonConverter() },
    };

    private const int CloseTokenExpired = 4401;
    private const int CloseNotAMember = 4403;

    public ChatWebSocketMiddleware(
        RequestDelegate next,
        IRoomConnectionManager manager,
        IUserConnectionManager userConnections,
        IOptions<JwtOptions> jwt)
    {
        _next = next;
        _manager = manager;
        _userConnections = userConnections;
        _jwt = jwt.Value;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.WebSockets.IsWebSocketRequest &&
            (context.Request.Path == "/ws/user" || context.Request.Path == "/ws/user/"))
        {
            await HandleUserSocketAsync(context);
            return;
        }

        // Only handle websocket requests on /ws/chat/{slug}; everything else flows on.
        if (!context.WebSockets.IsWebSocketRequest ||
            !context.Request.Path.StartsWithSegments("/ws/chat"))
        {
            await _next(context);
            return;
        }

        var slug = context.Request.Path.Value?
            .Substring("/ws/chat".Length).Trim('/') ?? "";
        var group = $"chat_{slug}";

        if (!OriginAllowed(context))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        // 1) Authenticate via a single-use ticket, or an explicitly enabled legacy token.
        var auth = await AuthenticateAsync(context, "chat", slug);
        if (auth.User is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        var user = auth.User;

        // 2) Room must exist AND be visible to this user (private/direct => member only).
        //    Non-members get 404 so the room's existence is not leaked.
        var access = context.RequestServices.GetRequiredService<IRoomAccessService>();
        var room = await access.GetAccessibleRoomBySlugAsync(user.Id, slug, CancellationToken.None);
        if (room is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var socket = await context.WebSockets.AcceptWebSocketAsync();
        var connection = new RoomConnection(socket, user.Id)
        {
            ExpiresAt = auth.ExpiresAt,
            FamilyId = auth.FamilyId,
            TokenVersion = user.TokenVersion,
        };
        await _manager.AddAsync(group, connection, CancellationToken.None);

        var realtime = context.RequestServices.GetRequiredService<IRealtimeService>();
        await realtime.SetOnlineAsync(user, true, CancellationToken.None);
        await _manager.BroadcastAsync(group, JsonSerializer.Serialize(new { type = "user_join", username = user.Username }), CancellationToken.None);

        using var watchdogCts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        var watchdog = RunWatchdogAsync(context.RequestServices, connection, slug, watchdogCts.Token);
        try
        {
            await ReceiveLoop(socket, connection, user, room, group, realtime, context.RequestServices.GetRequiredService<IWsTicketService>());
        }
        finally
        {
            watchdogCts.Cancel();
            try { await watchdog; } catch { }
            // Disconnect: set offline, broadcast user_leave, drop from group.
            await realtime.SetOnlineAsync(user, false, CancellationToken.None);
            await _manager.BroadcastAsync(group, JsonSerializer.Serialize(new { type = "user_leave", username = user.Username }), CancellationToken.None);
            await _manager.RemoveAsync(group, connection, CancellationToken.None);
            socket.Dispose();
        }
    }

    private async Task HandleUserSocketAsync(HttpContext context)
    {
        if (!OriginAllowed(context))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var auth = await AuthenticateAsync(context, "user", null);
        if (auth.User is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        var user = auth.User;

        var socket = await context.WebSockets.AcceptWebSocketAsync();
        var clientId = context.Request.Query["client_id"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(clientId) || clientId.Length > 80)
            clientId = auth.TicketClientId ?? Guid.NewGuid().ToString("N");
        var connection = new RoomConnection(socket, user.Id, clientId)
        {
            ExpiresAt = auth.ExpiresAt,
            FamilyId = auth.FamilyId,
            TokenVersion = user.TokenVersion,
        };
        await _userConnections.AddAsync(user.Id, connection, CancellationToken.None);

        var realtime = context.RequestServices.GetRequiredService<IRealtimeService>();
        try { await realtime.BroadcastPresenceAsync(user, true, CancellationToken.None); } catch { }
        var tickets = context.RequestServices.GetRequiredService<IWsTicketService>();

        using var watchdogCts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        var watchdog = RunWatchdogAsync(context.RequestServices, connection, null, watchdogCts.Token);
        try
        {
            var buffer = new byte[8192];
            while (socket.State == WebSocketState.Open)
            {
                var result = await socket.ReceiveAsync(
                    new ArraySegment<byte>(buffer),
                    context.RequestAborted);
                if (result.MessageType == WebSocketMessageType.Close)
                    break;
                connection.LastActivityAt = DateTime.UtcNow;
                if (result.MessageType != WebSocketMessageType.Text || !result.EndOfMessage) continue;

                var text = Encoding.UTF8.GetString(buffer, 0, result.Count);
                await HandleControlFrameAsync(connection, text, "user", tickets, null, connection.ClientId);
            }
        }
        finally
        {
            watchdogCts.Cancel();
            try { await watchdog; } catch { }
            await _userConnections.RemoveAsync(user.Id, connection, CancellationToken.None);
            realtime.SchedulePresenceOfflineAsync(user);
            if (socket.State == WebSocketState.Open)
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
            else if (socket.State == WebSocketState.CloseReceived)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
            socket.Dispose();
        }
    }

    private async Task ReceiveLoop(
        WebSocket socket,
        RoomConnection connection,
        Data.Entities.User user,
        Data.Entities.Room room,
        string group,
        IRealtimeService realtime,
        IWsTicketService tickets)
    {
        var buffer = new byte[8 * 1024];
        while (socket.State == WebSocketState.Open)
        {
            string text;
            using (var ms = new MemoryStream())
            {
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                    if (result.MessageType == WebSocketMessageType.Close)
                        return;
                    connection.LastActivityAt = DateTime.UtcNow;
                    ms.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                text = Encoding.UTF8.GetString(ms.ToArray());
            }

            JsonDocument doc;
            try { doc = JsonDocument.Parse(text); }
            catch (JsonException) { continue; } // Django ignored invalid JSON

            using (doc)
            {
                var root = doc.RootElement;
                var type = root.TryGetProperty("type", out var t) ? t.GetString() ?? "message" : "message";

                if (type == "ping")
                {
                    await connection.SendAsync(JsonSerializer.Serialize(new { type = "pong" }), CancellationToken.None);
                    continue;
                }

                if (type == "reauth")
                {
                    var reauthTicket = root.TryGetProperty("ticket", out var rt) && rt.ValueKind == JsonValueKind.String
                        ? rt.GetString() ?? "" : "";
                    await HandleReauthAsync(connection, reauthTicket, "chat", tickets, room.Slug, null);
                    continue;
                }

                if (type == "typing")
                {
                    var state = root.TryGetProperty("state", out var st) && st.ValueKind == JsonValueKind.String
                        ? st.GetString() ?? "" : "";
                    await realtime.HandleTypingAsync(user, room, state, CancellationToken.None);
                    continue;
                }

                if (type == "message")
                {
                    var content = root.TryGetProperty("message", out var m) ? m.GetString()?.Trim() ?? "" : "";
                    if (content.Length == 0 && !root.TryGetProperty("attachments", out _)) continue;

                    // Optional attachments: [{ upload_id, name }] (validated in the service).
                    var attachments = new List<IncomingAttachment>();
                    if (root.TryGetProperty("attachments", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in arr.EnumerateArray())
                        {
                            // upload_id may arrive as a JSON string or number; accept both.
                            var uploadId = 0L;
                            if (el.TryGetProperty("upload_id", out var u))
                            {
                                if (u.ValueKind == JsonValueKind.String && long.TryParse(u.GetString(), out var uid)) uploadId = uid;
                                else if (u.ValueKind == JsonValueKind.Number && u.TryGetInt64(out var nid)) uploadId = nid;
                            }
                            var name = el.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
                            var meta = el.TryGetProperty("meta", out var metaEl) ? metaEl.GetRawText() : null;
                            if (uploadId > 0) attachments.Add(new IncomingAttachment(uploadId, name, meta));
                        }
                    }

                    var clientMessageId = root.TryGetProperty("client_message_id", out var clientId) &&
                                          clientId.ValueKind == JsonValueKind.String
                        ? clientId.GetString()
                        : null;
                    long? replyToId = null;
                    if (root.TryGetProperty("reply_to_id", out var rid) && rid.ValueKind == JsonValueKind.Number
                        && rid.TryGetInt64(out var ridVal))
                        replyToId = ridVal;
                    var frame = await realtime.SaveMessageAsync(
                        user, room, content, attachments, CancellationToken.None, clientMessageId, replyToId);
                    if (frame is not null)
                    {
                        using var response = JsonDocument.Parse(frame);
                        var responseType = response.RootElement.TryGetProperty("type", out var responseTypeElement)
                            ? responseTypeElement.GetString()
                            : null;
                        // Phase 2: deduped retries go only to the sender's socket.
                        var deduped = response.RootElement.TryGetProperty("deduped", out var d) && d.ValueKind == JsonValueKind.True;
                        if (responseType == "message_error" || deduped)
                            await connection.SendAsync(frame, CancellationToken.None);
                        else
                            await _manager.BroadcastAsync(group, frame, CancellationToken.None);
                    }
                }
                else if (type == "reaction")
                {
                    var hasId = root.TryGetProperty("message_id", out var idEl);
                    var hasEmoji = root.TryGetProperty("emoji", out var emojiEl);
                    if (!hasId || !hasEmoji) continue;

                    var messageId = idEl.GetInt64();
                    var emoji = emojiEl.GetString() ?? "";
                    if (emoji.Length == 0) continue;

                    var frame = await realtime.ToggleReactionAsync(user, room, messageId, emoji, CancellationToken.None);
                    if (frame is not null) await _manager.BroadcastAsync(group, frame, CancellationToken.None);
                }
                // unknown types are ignored (Django's consumer did the same)
            }
        }
    }

    private sealed record SocketAuth(Data.Entities.User? User, DateTime? ExpiresAt, string? FamilyId, string? TicketClientId);

    private static bool OriginAllowed(HttpContext context)
    {
        var origins = context.RequestServices.GetRequiredService<IConfiguration>()
            .GetSection("Cors:Origins").Get<string[]>() ?? Array.Empty<string>();
        var origin = context.Request.Headers.Origin.FirstOrDefault();
        if (string.IsNullOrEmpty(origin) || origins.Length == 0) return true;
        return origins.Contains(origin, StringComparer.OrdinalIgnoreCase);
    }

    private async Task<SocketAuth> AuthenticateAsync(HttpContext context, string kind, string? slug)
    {
        // Phase 2: single-use ticket first (?ticket=). The ticket is bound to
        // user + token_version and carries the underlying access-token expiry.
        var ticket = context.Request.Query["ticket"].FirstOrDefault();
        if (!string.IsNullOrEmpty(ticket))
        {
            var tickets = context.RequestServices.GetRequiredService<IWsTicketService>();
            if (!tickets.TryConsume(ticket, kind, out var info) || info is null)
                return new SocketAuth(null, null, null, null);
            if (kind == "chat" && info.RoomSlug is not null && slug is not null
                && !string.Equals(info.RoomSlug, slug, StringComparison.OrdinalIgnoreCase))
                return new SocketAuth(null, null, null, null);
            var queryClientId = context.Request.Query["client_id"].FirstOrDefault();
            if (info.ClientId is not null && !string.IsNullOrEmpty(queryClientId)
                && !string.Equals(info.ClientId, queryClientId, StringComparison.Ordinal))
                return new SocketAuth(null, null, null, null);

            var db = context.RequestServices.GetRequiredService<AppDbContext>();
            var ticketUser = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == info.UserId);
            if (ticketUser is null) return new SocketAuth(null, null, null, null);
            if (info.TokenVersion != ticketUser.TokenVersion)
            {
                var cache = context.RequestServices.GetRequiredService<ITokenVersionCache>();
                var current = await cache.GetTokenVersionAsync(ticketUser.Id, context.RequestAborted);
                if (info.TokenVersion < current)
                    return new SocketAuth(null, null, null, null);
            }
            return new SocketAuth(ticketUser, info.AccessExpiresAt, info.FamilyId, info.ClientId);
        }

        // Legacy ?token= path, disabled by default and retained only for controlled migration.
        var wsOptions = context.RequestServices.GetRequiredService<IOptions<WebSocketsOptions>>().Value;
        if (!wsOptions.AllowQueryToken)
            return new SocketAuth(null, null, null, null);

        var token = context.Request.Query["token"].FirstOrDefault();
        if (string.IsNullOrEmpty(token)) return new SocketAuth(null, null, null, null);

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwt.SigningKey));
        var handler = new JwtSecurityTokenHandler();
        try
        {
            handler.ValidateToken(token, new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = _jwt.Issuer,
                ValidateAudience = true,
                ValidAudience = _jwt.Audience,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = key,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromSeconds(30),
            }, out _);
        }
        catch
        {
            return new SocketAuth(null, null, null, null); // invalid/expired token -> anonymous (Django closed the socket)
        }

        var principal = handler.ReadJwtToken(token);
        var idClaim = principal.Claims.FirstOrDefault(c =>
            c.Type == ClaimTypes.NameIdentifier || c.Type == JwtRegisteredClaimNames.Sub);
        if (idClaim is null || !long.TryParse(idClaim.Value, out var userId)) return new SocketAuth(null, null, null, null);

        // Validate token version (Fix 4)
        var tvClaim = principal.Claims.FirstOrDefault(c => c.Type == "tv");
        if (tvClaim is not null && int.TryParse(tvClaim.Value, out var tokenVersion))
        {
            var tokenVersionCache = context.RequestServices.GetRequiredService<ITokenVersionCache>();
            var currentVersion = await tokenVersionCache.GetTokenVersionAsync(userId, context.RequestAborted);
            if (tokenVersion < currentVersion)
            {
                return new SocketAuth(null, null, null, null); // token revoked
            }
        }

        var db2 = context.RequestServices.GetRequiredService<AppDbContext>();
        var user = await db2.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        var family = principal.Claims.FirstOrDefault(c => c.Type == "fam")?.Value;
        return new SocketAuth(user, principal.ValidTo, family, null);
    }

    // Phase 2 per-socket watchdog: auth_expiring 60s before access expiry, close
    // 4401 at expiry without reauth, idle close after 70s without any frame
    // (clients ping every 25s), and 4403 when a chat member loses membership.
    private static async Task RunWatchdogAsync(IServiceProvider services, RoomConnection connection, string? slug, CancellationToken stop)
    {
        var iterations = 0;
        while (!stop.IsCancellationRequested && connection.Socket.State == WebSocketState.Open)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), stop);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            iterations++;
            var now = DateTime.UtcNow;
            try
            {
                if (connection.ExpiresAt is { } expiresAt)
                {
                    if (now >= expiresAt)
                    {
                        await connection.CloseAsync((WebSocketCloseStatus)CloseTokenExpired, "token_expired");
                        break;
                    }
                    if (!connection.AuthExpiringSent && now >= expiresAt.AddSeconds(-60))
                    {
                        connection.AuthExpiringSent = true;
                        await connection.SendAsync(
                            JsonSerializer.Serialize(new { type = "auth_expiring", expires_at = expiresAt }, FrameJsonOpts),
                            CancellationToken.None);
                    }
                }

                if (now - connection.LastActivityAt > TimeSpan.FromSeconds(70))
                {
                    await connection.CloseAsync(WebSocketCloseStatus.PolicyViolation, "idle_timeout");
                    break;
                }

                if (slug is not null && iterations % 5 == 0 && connection.Socket.State == WebSocketState.Open)
                {
                    using var scope = services.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var stillMember = await db.RoomMembers.AsNoTracking()
                        .AnyAsync(m => m.UserId == connection.UserId && m.Room.Slug == slug);
                    if (!stillMember)
                    {
                        await connection.CloseAsync((WebSocketCloseStatus)CloseNotAMember, "not_a_member");
                        break;
                    }
                }
            }
            catch
            {
                break;
            }
        }
    }

    private async Task HandleControlFrameAsync(
        RoomConnection connection,
        string text,
        string kind,
        IWsTicketService tickets,
        string? roomSlug,
        string? clientId)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text); }
        catch (JsonException) { return; }
        using (doc)
        {
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var t) || t.ValueKind != JsonValueKind.String) return;
            var type = t.GetString();
            if (type == "ping")
            {
                await connection.SendAsync(JsonSerializer.Serialize(new { type = "pong" }), CancellationToken.None);
            }
            else if (type == "reauth")
            {
                var reauthTicket = root.TryGetProperty("ticket", out var rt) && rt.ValueKind == JsonValueKind.String
                    ? rt.GetString() ?? "" : "";
                await HandleReauthAsync(connection, reauthTicket, kind, tickets, roomSlug, clientId);
            }
        }
    }

    private static async Task HandleReauthAsync(
        RoomConnection connection,
        string ticket,
        string kind,
        IWsTicketService tickets,
        string? roomSlug,
        string? clientId)
    {
        var ok = tickets.TryConsume(ticket, kind, out var info) && info is not null
            && info.UserId == connection.UserId
            && (connection.TokenVersion == 0 || info.TokenVersion == connection.TokenVersion)
            && (info.RoomSlug is null || (roomSlug is not null &&
                string.Equals(info.RoomSlug, roomSlug, StringComparison.OrdinalIgnoreCase)))
            && (info.ClientId is null || string.Equals(info.ClientId, clientId, StringComparison.Ordinal));
        if (ok)
        {
            connection.ExpiresAt = info!.AccessExpiresAt;
            connection.AuthExpiringSent = false;
            await connection.SendAsync(
                JsonSerializer.Serialize(new { type = "reauth_ok", expires_at = connection.ExpiresAt }, FrameJsonOpts),
                CancellationToken.None);
        }
        else
        {
            await connection.SendAsync(
                JsonSerializer.Serialize(new { type = "reauth_failed" }, FrameJsonOpts),
                CancellationToken.None);
        }
    }
}
