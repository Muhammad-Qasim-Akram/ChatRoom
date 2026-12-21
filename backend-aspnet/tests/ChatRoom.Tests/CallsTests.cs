using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Services;
using Microsoft.Extensions.DependencyInjection;

namespace ChatRoom.Tests;

public sealed class CallsTests : IAsyncLifetime
{
    private readonly CustomWebApplicationFactory _factory = new();

    public Task InitializeAsync()
    {
        _factory.EnsureDb();
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task DirectCall_MembersAnswerBeforeToken_AndNonMemberIsRejected()
    {
        var (aliceToken, aliceId, _) = await RegisterAsync("alice");
        var (bobToken, bobId, _) = await RegisterAsync("bob");
        var (strangerToken, _, _) = await RegisterAsync("stranger");
        var roomSlug = await CreateDirectRoomAsync(aliceToken, "bob");
        var alice = Authorized(aliceToken);
        var bob = Authorized(bobToken);
        var stranger = Authorized(strangerToken);

        var start = await alice.PostAsJsonAsync("/api/calls", new { room_slug = roomSlug, type = "audio" });
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var call = await start.Content.ReadFromJsonAsync<JsonElement>();
        var callId = call.GetProperty("id").GetString()!;

        var strangerTokenResponse = await stranger.PostAsync($"/api/calls/{callId}/token", null);
        Assert.Equal(HttpStatusCode.NotFound, strangerTokenResponse.StatusCode);
        var strangerJoinResponse = await stranger.PostAsJsonAsync(
            $"/api/calls/{callId}/answer",
            new { client_id = "stranger-tab" });
        Assert.Equal(HttpStatusCode.NotFound, strangerJoinResponse.StatusCode);

        var bobTokenResponse = await bob.PostAsJsonAsync($"/api/calls/{callId}/answer", new { client_id = "bob-tab" });
        Assert.Equal(HttpStatusCode.OK, bobTokenResponse.StatusCode);

        var tokenResponse = await bob.PostAsync($"/api/calls/{callId}/token", null);
        Assert.Equal(HttpStatusCode.OK, tokenResponse.StatusCode);
        var token = await tokenResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(bobId.ToString(), token.GetProperty("token").GetString());
        Assert.Equal(callId, token.GetProperty("call").GetProperty("id").GetString());
        Assert.Equal(aliceId, call.GetProperty("started_by").GetInt64());
    }

    [Fact]
    public async Task SimultaneousDirectStartsMergeAndBusyMembersCannotStartAnotherCall()
    {
        var (aliceToken, _, _) = await RegisterAsync("alice");
        var (bobToken, _, _) = await RegisterAsync("bob");
        var (charlieToken, _, _) = await RegisterAsync("charlie");
        var aliceBobRoom = await CreateDirectRoomAsync(aliceToken, "bob");
        var bobCharlieRoom = await CreateDirectRoomAsync(bobToken, "charlie");
        using var bobSocket = await ConnectUserSocketAsync(bobToken, "bob-tab");

        var alice = Authorized(aliceToken);
        var bob = Authorized(bobToken);
        var firstStart = await alice.PostAsJsonAsync(
            "/api/calls",
            new { room_slug = aliceBobRoom, type = "video" });
        var firstCall = await firstStart.Content.ReadFromJsonAsync<JsonElement>();
        var firstCallId = firstCall.GetProperty("id").GetString();

        var mergedStart = await bob.PostAsJsonAsync(
            "/api/calls",
            new { room_slug = aliceBobRoom, type = "audio" });
        var mergedCall = await mergedStart.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(firstCallId, mergedCall.GetProperty("id").GetString());

        var busyStart = await Authorized(charlieToken).PostAsJsonAsync(
            "/api/calls",
            new { room_slug = bobCharlieRoom, type = "audio" });
        var busyCall = await busyStart.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("busy", busyCall.GetProperty("status").GetString());
    }

    [Fact]
    public async Task OnlyCallHostCanMuteParticipants()
    {
        var (aliceToken, _, _) = await RegisterAsync("alice");
        var (bobToken, bobId, _) = await RegisterAsync("bob");
        var roomSlug = await CreateDirectRoomAsync(aliceToken, "bob");
        var call = await (await Authorized(aliceToken).PostAsJsonAsync(
            "/api/calls",
            new { room_slug = roomSlug, type = "audio" })).Content.ReadFromJsonAsync<JsonElement>();
        var callId = call.GetProperty("id").GetString();

        var answer = await Authorized(bobToken).PostAsJsonAsync(
            $"/api/calls/{callId}/answer",
            new { client_id = "bob-tab" });
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);

        var forbidden = await Authorized(bobToken).PostAsync(
            $"/api/calls/{callId}/participants/{bobId}/mute",
            null);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var hostMuted = await Authorized(aliceToken).PostAsync(
            $"/api/calls/{callId}/participants/{bobId}/mute",
            null);
        Assert.Equal(HttpStatusCode.NoContent, hostMuted.StatusCode);
        Assert.True(_factory.CallProvider.WasMuted(callId!, bobId.ToString()));
    }

    [Fact]
    public async Task EighthAdditionalParticipantCannotExceedEightParticipantLimit()
    {
        var (hostToken, _, _) = await RegisterAsync("host");
        var invitees = new List<(string Token, long Id)>();
        for (var index = 0; index < 8; index++)
        {
            var user = await RegisterAsync($"member{index}");
            invitees.Add((user.Token, user.UserId));
        }

        var roomResponse = await Authorized(hostToken).PostAsJsonAsync(
            "/api/chat/rooms/",
            new
            {
                name = "Eight participant group",
                type = "private",
                members = Enumerable.Range(0, 8).Select(index => $"member{index}").ToArray(),
            });
        var room = await roomResponse.Content.ReadFromJsonAsync<JsonElement>();
        var started = await Authorized(hostToken).PostAsJsonAsync(
            "/api/calls",
            new { room_slug = room.GetProperty("slug").GetString(), type = "video" });
        var call = await started.Content.ReadFromJsonAsync<JsonElement>();
        var callId = call.GetProperty("id").GetString();

        foreach (var invitee in invitees.Take(7))
        {
            var answer = await Authorized(invitee.Token).PostAsJsonAsync(
                $"/api/calls/{callId}/answer",
                new { client_id = $"tab-{invitee.Id}" });
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        }

        var overLimit = await Authorized(invitees[7].Token).PostAsJsonAsync(
            $"/api/calls/{callId}/answer",
            new { client_id = $"tab-{invitees[7].Id}" });
        Assert.Equal(HttpStatusCode.Conflict, overLimit.StatusCode);
    }

    [Fact]
    public async Task InvitingAnOnlineMemberWhenFullShowsInProgressWithoutRinging()
    {
        var (hostToken, _, _) = await RegisterAsync("host");
        var invitees = new List<(string Token, long Id)>();
        for (var index = 0; index < 8; index++)
        {
            var user = await RegisterAsync($"member{index}");
            invitees.Add((user.Token, user.UserId));
        }

        var roomResponse = await Authorized(hostToken).PostAsJsonAsync(
            "/api/chat/rooms/",
            new
            {
                name = "Full call invite",
                type = "private",
                members = Enumerable.Range(0, 8).Select(index => $"member{index}").ToArray(),
            });
        var room = await roomResponse.Content.ReadFromJsonAsync<JsonElement>();
        var started = await Authorized(hostToken).PostAsJsonAsync(
            "/api/calls",
            new { room_slug = room.GetProperty("slug").GetString(), type = "video" });
        var call = await started.Content.ReadFromJsonAsync<JsonElement>();
        var callId = call.GetProperty("id").GetString()!;

        foreach (var invitee in invitees.Take(7))
        {
            var answer = await Authorized(invitee.Token).PostAsJsonAsync(
                $"/api/calls/{callId}/answer",
                new { client_id = $"tab-{invitee.Id}" });
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        }

        using var waitingMemberSocket = await ConnectUserSocketAsync(invitees[7].Token, "waiting-tab");
        var invited = await Authorized(hostToken).PostAsJsonAsync(
            $"/api/calls/{callId}/invite",
            new { user_ids = new[] { invitees[7].Id } });
        Assert.Equal(HttpStatusCode.OK, invited.StatusCode);
        Assert.Equal("call_in_progress", (await ReceiveFrameAsync(waitingMemberSocket)).GetProperty("type").GetString());

        using var db = _factory.CreateContext();
        var participant = await db.CallParticipants.FindAsync(Guid.Parse(callId), invitees[7].Id);
        Assert.Equal(CallParticipantStatuses.Waiting, participant!.Status);
    }

    [Fact]
    public async Task PublicRoomCallsAreDisabledByDefault()
    {
        var (token, _, _) = await RegisterAsync("alice");
        var client = Authorized(token);
        var roomResponse = await client.PostAsJsonAsync("/api/chat/rooms/", new { name = "Public room" });
        var room = await roomResponse.Content.ReadFromJsonAsync<JsonElement>();

        var response = await client.PostAsJsonAsync("/api/calls", new
        {
            room_slug = room.GetProperty("slug").GetString(),
            type = "video",
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task DirectCallCanBeEndedByReconcilerAndCreatesCallLogFromRecord()
    {
        var (aliceToken, _, _) = await RegisterAsync("alice");
        await RegisterAsync("bob");
        var roomSlug = await CreateDirectRoomAsync(aliceToken, "bob");
        var client = Authorized(aliceToken);
        var started = await client.PostAsJsonAsync("/api/calls", new { room_slug = roomSlug, type = "video" });
        var call = await started.Content.ReadFromJsonAsync<JsonElement>();
        var callId = Guid.Parse(call.GetProperty("id").GetString()!);

        using (var db = _factory.CreateContext())
        {
            var storedCall = await db.Calls.FindAsync(callId);
            Assert.NotNull(storedCall);
            storedCall!.StartedAt = DateTime.UtcNow.AddMinutes(-2);
            await db.SaveChangesAsync();
        }

        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ICallsService>()
                .ReconcileAsync(CancellationToken.None);
        }

        using var resultDb = _factory.CreateContext();
        var endedCall = await resultDb.Calls.FindAsync(callId);
        var log = resultDb.Messages.Single(message => message.CallId == callId);
        Assert.Equal(CallStatuses.Missed, endedCall!.Status);
        Assert.Equal("Missed video call", log.Content);
        Assert.Equal("call_log", log.MessageType);
    }

    [Fact]
    public async Task ReachingPerUserUsageGateRefusesNewCall()
    {
        var (aliceToken, aliceId, _) = await RegisterAsync("alice");
        await RegisterAsync("bob");
        var roomSlug = await CreateDirectRoomAsync(aliceToken, "bob");

        using (var db = _factory.CreateContext())
        {
            db.CallUsage.Add(new CallUsage
            {
                UserId = aliceId,
                MonthUtc = new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1),
                ParticipantMinutes = 480m,
            });
            await db.SaveChangesAsync();
        }

        var response = await Authorized(aliceToken).PostAsJsonAsync(
            "/api/calls",
            new { room_slug = roomSlug, type = "video" });

        Assert.Equal((HttpStatusCode)429, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("per-user", error.GetProperty("error").GetString());
    }

    [Fact]
    public async Task InviteRateLimitAppliesPerUserAcrossRequests()
    {
        var (aliceToken, _, _) = await RegisterAsync("alice");
        await RegisterAsync("bob");
        var roomSlug = await CreateDirectRoomAsync(aliceToken, "bob");
        var client = Authorized(aliceToken);

        for (var index = 0; index < 10; index++)
        {
            var allowed = await client.PostAsJsonAsync(
                "/api/calls",
                new { room_slug = roomSlug, type = "audio" });
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        var limited = await client.PostAsJsonAsync(
            "/api/calls",
            new { room_slug = roomSlug, type = "audio" });
        Assert.Equal((HttpStatusCode)429, limited.StatusCode);
    }

    [Fact]
    public async Task ReconcilerEnforcesMaximumCallDuration()
    {
        var (aliceToken, _, _) = await RegisterAsync("alice");
        var (bobToken, _, _) = await RegisterAsync("bob");
        var roomSlug = await CreateDirectRoomAsync(aliceToken, "bob");
        var started = await Authorized(aliceToken).PostAsJsonAsync(
            "/api/calls",
            new { room_slug = roomSlug, type = "audio" });
        var call = await started.Content.ReadFromJsonAsync<JsonElement>();
        var callId = Guid.Parse(call.GetProperty("id").GetString()!);
        var answer = await Authorized(bobToken).PostAsJsonAsync(
            $"/api/calls/{callId}/answer",
            new { client_id = "bob-tab" });
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);

        using (var db = _factory.CreateContext())
        {
            var storedCall = await db.Calls.FindAsync(callId);
            Assert.NotNull(storedCall);
            storedCall!.AnsweredAt = DateTime.UtcNow.AddMinutes(-61);
            await db.SaveChangesAsync();
        }

        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ICallsService>()
                .ReconcileAsync(CancellationToken.None);
        }

        using var resultDb = _factory.CreateContext();
        var ended = await resultDb.Calls.FindAsync(callId);
        Assert.Equal(CallStatuses.Ended, ended!.Status);
        Assert.Equal("duration_limit", ended.EndReason);
        Assert.True(_factory.CallProvider.WasEnded(callId.ToString()));
    }

    [Fact]
    public async Task GlobalUsageGateCountsParticipantMinutesAcrossUsers()
    {
        var (aliceToken, _, _) = await RegisterAsync("alice");
        var (bobToken, bobId, _) = await RegisterAsync("bob");
        var roomSlug = await CreateDirectRoomAsync(aliceToken, "bob");

        using (var db = _factory.CreateContext())
        {
            db.CallUsage.Add(new CallUsage
            {
                UserId = bobId,
                MonthUtc = new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1),
                ParticipantMinutes = 4000m,
            });
            await db.SaveChangesAsync();
        }

        var response = await Authorized(aliceToken).PostAsJsonAsync(
            "/api/calls",
            new { room_slug = roomSlug, type = "video" });

        Assert.Equal((HttpStatusCode)429, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("account-wide", error.GetProperty("error").GetString());
    }

    [Fact]
    public async Task WebhookRejectsInvalidSignature()
    {
        using var request = WebhookRequest("{\"event\":\"participant_joined\"}", signed: true);
        request.Headers.Remove("Authorization");
        request.Headers.TryAddWithoutValidation("Authorization", "invalid-signature");

        using var response = await _factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task WebhookAcceptsValidRequestAtBodyLimit()
    {
        var body = "{\"event\":\"participant_joined\",\"room_name\":\"not-a-call-id\"}";
        body = body.PadRight(256 * 1024, ' ');
        using var request = WebhookRequest(body, signed: true);

        using var response = await _factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task WebhookRejectsBodyOverLimit()
    {
        var body = "{\"event\":\"participant_joined\"}".PadRight(256 * 1024 + 1, ' ');
        using var request = WebhookRequest(body, signed: true);

        using var response = await _factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task WebhookRejectsChunkedBodyOverLimit()
    {
        var body = Encoding.UTF8.GetBytes("{\"event\":\"participant_joined\"}".PadRight(256 * 1024 + 1, ' '));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/calls/webhook")
        {
            Content = new UnknownLengthContent(body),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/webhook+json");
        request.Headers.TryAddWithoutValidation("Authorization", "test-webhook-signature");

        using var response = await _factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task WebhookRejectsMissingSignature()
    {
        using var request = WebhookRequest("{\"event\":\"participant_joined\"}", signed: false);

        using var response = await _factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task WebhookRejectsMalformedJson()
    {
        using var request = WebhookRequest("{invalid-json", signed: true);

        using var response = await _factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static HttpRequestMessage WebhookRequest(string body, bool signed)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/calls/webhook")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/webhook+json"),
        };
        if (signed) request.Headers.TryAddWithoutValidation("Authorization", "test-webhook-signature");
        return request;
    }

    private sealed class UnknownLengthContent(byte[] bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(bytes, 0, bytes.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task UserSocketRingsAllTabsAndAnswersElsewhereOnlyToOtherTab()
    {
        var (aliceToken, _, _) = await RegisterAsync("alice");
        var (bobToken, _, _) = await RegisterAsync("bob");
        var roomSlug = await CreateDirectRoomAsync(aliceToken, "bob");

        using var tabOne = await ConnectUserSocketAsync(bobToken, "tab-one");
        using var tabTwo = await ConnectUserSocketAsync(bobToken, "tab-two");
        var alice = Authorized(aliceToken);

        var start = await alice.PostAsJsonAsync("/api/calls", new { room_slug = roomSlug, type = "video" });
        var call = await start.Content.ReadFromJsonAsync<JsonElement>();
        var callId = call.GetProperty("id").GetString()!;

        Assert.Equal("call_ringing", (await ReceiveFrameAsync(tabOne)).GetProperty("type").GetString());
        Assert.Equal("call_ringing", (await ReceiveFrameAsync(tabTwo)).GetProperty("type").GetString());

        var bob = Authorized(bobToken);
        var answer = await bob.PostAsJsonAsync($"/api/calls/{callId}/answer", new { client_id = "tab-one" });
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        var answeredElsewhere = await ReceiveFrameAsync(tabTwo);
        Assert.Equal("call_answered_elsewhere", answeredElsewhere.GetProperty("type").GetString());
        Assert.Equal(callId, answeredElsewhere.GetProperty("call_id").GetString());

        var end = await alice.PostAsJsonAsync($"/api/calls/{callId}/end", new { for_all = true });
        Assert.Equal(HttpStatusCode.NoContent, end.StatusCode);
        Assert.Equal("call_ended", (await ReceiveFrameAsync(tabOne)).GetProperty("type").GetString());
        Assert.Equal("call_ended", (await ReceiveFrameAsync(tabTwo)).GetProperty("type").GetString());
    }

    private async Task<(string Token, long UserId, string Username)> RegisterAsync(string username) =>
        await IntegrationHelpers.RegisterAndLoginAsync(
            _factory, username, $"{username}@example.test", "secret123");

    private async Task<string> CreateDirectRoomAsync(string token, string memberUsername)
    {
        var response = await Authorized(token).PostAsJsonAsync(
            "/api/chat/rooms/",
            new { members = new[] { memberUsername } });
        response.EnsureSuccessStatusCode();
        var room = await response.Content.ReadFromJsonAsync<JsonElement>();
        return room.GetProperty("slug").GetString()!;
    }

    private HttpClient Authorized(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    private async Task<WebSocket> ConnectUserSocketAsync(string token, string clientId)
    {
        var socketClient = _factory.Server.CreateWebSocketClient();
        return await socketClient.ConnectAsync(
            new Uri($"ws://localhost/ws/user/?token={Uri.EscapeDataString(token)}&client_id={clientId}"),
            CancellationToken.None);
    }

    private static async Task<JsonElement> ReceiveFrameAsync(WebSocket socket)
    {
        var buffer = new byte[4096];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var message = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), timeout.Token);
            message.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        return JsonDocument.Parse(Encoding.UTF8.GetString(message.ToArray())).RootElement.Clone();
    }
}
