using System.Text.Json;
using ChatRoom.Api.Services;
using Livekit.Server.Sdk.Dotnet;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace ChatRoom.Tests;

public sealed class CallProviderTests
{
    [Fact]
    public void TokenUsesUserIdentityCallIdRoomAndTenMinuteNonAdminGrants()
    {
        var provider = new LiveKitCallProvider(Options.Create(new LiveKitOptions
        {
            Url = "wss://livekit.example.test",
            ApiKey = "test-api-key",
            ApiSecret = "test-api-secret-0123456789-abcdefgh",
        }));

        var encoded = provider.CreateToken(
            "42",
            "alice",
            "c9d334c2-717a-4be2-a2ee-6df215adcf09",
            TimeSpan.FromMinutes(10));
        var segments = encoded.Split('.');
        using var payload = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(segments[1]));
        var root = payload.RootElement;
        var video = root.GetProperty("video");

        Assert.Equal("42", root.GetProperty("sub").GetString());
        Assert.Equal("alice", root.GetProperty("name").GetString());
        Assert.Equal(
            "c9d334c2-717a-4be2-a2ee-6df215adcf09",
            video.GetProperty("room").GetString());
        Assert.True(video.GetProperty("roomJoin").GetBoolean());
        Assert.True(video.GetProperty("canPublish").GetBoolean());
        Assert.True(video.GetProperty("canSubscribe").GetBoolean());
        Assert.True(video.GetProperty("canPublishData").GetBoolean());
        Assert.True(!video.TryGetProperty("roomAdmin", out var admin) || !admin.GetBoolean());
        Assert.Equal(600, root.GetProperty("exp").GetInt64() - root.GetProperty("iat").GetInt64());
    }

    [Fact]
    public void WebhookProviderRejectsInvalidSignature()
    {
        var provider = new LiveKitCallProvider(Options.Create(new LiveKitOptions
        {
            Url = "wss://livekit.example.test",
            ApiKey = "test-api-key",
            ApiSecret = "test-api-secret-0123456789-abcdefgh",
        }));

        Assert.Throws<CallWebhookVerificationException>(() =>
            provider.VerifyWebhook(System.Text.Encoding.UTF8.GetBytes("{\"event\":\"participant_joined\"}"), "not-a-valid-signature"));
    }

    [Fact]
    public void WebhookProviderAcceptsValidSignatureForRawBody()
    {
        const string body = "{\"event\":\"participant_joined\"}";
        const string apiKey = "test-api-key";
        const string apiSecret = "test-api-secret-0123456789-abcdefgh";
        var bytes = System.Text.Encoding.UTF8.GetBytes(body);
        var hash = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(bytes));
        var authorization = new AccessToken(apiKey, apiSecret)
            .WithSha256(hash)
            .WithTtl(TimeSpan.FromMinutes(1))
            .ToJwt();
        var provider = new LiveKitCallProvider(Options.Create(new LiveKitOptions
        {
            Url = "wss://livekit.example.test",
            ApiKey = apiKey,
            ApiSecret = apiSecret,
        }));

        var parsed = provider.VerifyWebhook(bytes, authorization);

        Assert.Equal("participant_joined", parsed.Event);
    }
}
