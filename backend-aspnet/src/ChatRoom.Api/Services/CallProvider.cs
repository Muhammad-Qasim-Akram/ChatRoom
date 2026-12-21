using Livekit.Server.Sdk.Dotnet;
using Microsoft.Extensions.Options;

namespace ChatRoom.Api.Services;

public sealed record CallTrackSnapshot(string Sid, bool IsAudio);

public sealed record CallParticipantSnapshot(
    string Identity,
    IReadOnlyList<CallTrackSnapshot> Tracks);

public sealed record CallWebhookEvent(
    string Event,
    string? RoomName,
    string? ParticipantIdentity);

public sealed class CallWebhookVerificationException : Exception
{
    public CallWebhookVerificationException(Exception innerException)
        : base("The LiveKit webhook signature or body is invalid.", innerException) { }
}

public interface ICallProvider
{
    bool IsConfigured { get; }
    string CreateToken(string identity, string displayName, string roomName, TimeSpan ttl);
    Task<IReadOnlyList<CallParticipantSnapshot>> ListParticipantsAsync(string roomName, CancellationToken ct);
    Task MuteAudioTracksAsync(string roomName, string identity, CancellationToken ct);
    Task RemoveParticipantAsync(string roomName, string identity, CancellationToken ct);
    Task EndRoomAsync(string roomName, CancellationToken ct);
    CallWebhookEvent VerifyWebhook(byte[] body, string authorization);
}

public sealed class LiveKitCallProvider : ICallProvider
{
    private readonly LiveKitOptions _options;

    public LiveKitCallProvider(IOptions<LiveKitOptions> options) => _options = options.Value;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_options.Url) &&
        !string.IsNullOrWhiteSpace(_options.ApiKey) &&
        !string.IsNullOrWhiteSpace(_options.ApiSecret);

    public string CreateToken(string identity, string displayName, string roomName, TimeSpan ttl)
    {
        EnsureConfigured();
        return new AccessToken(_options.ApiKey, _options.ApiSecret)
            .WithIdentity(identity)
            .WithName(displayName)
            .WithGrants(new VideoGrants
            {
                RoomJoin = true,
                Room = roomName,
                CanPublish = true,
                CanSubscribe = true,
                CanPublishData = true,
                RoomAdmin = false,
            })
            .WithTtl(ttl)
            .ToJwt();
    }

    public async Task<IReadOnlyList<CallParticipantSnapshot>> ListParticipantsAsync(
        string roomName,
        CancellationToken ct)
    {
        EnsureConfigured();
        ListParticipantsResponse response;
        try
        {
            response = await CreateRoomService().ListParticipants(new ListParticipantsRequest { Room = roomName });
        }
        catch (TwirpException exception) when (exception.Status == StatusCodes.Status404NotFound)
        {
            return Array.Empty<CallParticipantSnapshot>();
        }
        ct.ThrowIfCancellationRequested();
        return response.Participants
            .Select(participant => new CallParticipantSnapshot(
                participant.Identity,
                participant.Tracks.Select(track => new CallTrackSnapshot(
                    track.Sid,
                    track.Type == TrackType.Audio)).ToArray()))
            .ToArray();
    }

    public async Task MuteAudioTracksAsync(string roomName, string identity, CancellationToken ct)
    {
        var participant = (await ListParticipantsAsync(roomName, ct))
            .FirstOrDefault(candidate => candidate.Identity == identity);
        if (participant is null) return;

        var client = CreateRoomService();
        foreach (var track in participant.Tracks.Where(track => track.IsAudio))
        {
            await client.MutePublishedTrack(new MuteRoomTrackRequest
            {
                Room = roomName,
                Identity = identity,
                TrackSid = track.Sid,
                Muted = true,
            });
        }
    }

    public async Task RemoveParticipantAsync(string roomName, string identity, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            await CreateRoomService().RemoveParticipant(new RoomParticipantIdentity
            {
                Room = roomName,
                Identity = identity,
            });
        }
        catch (TwirpException exception) when (exception.Status == StatusCodes.Status404NotFound)
        {
        }
    }

    public async Task EndRoomAsync(string roomName, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            await CreateRoomService().DeleteRoom(new DeleteRoomRequest { Room = roomName });
        }
        catch (TwirpException exception) when (exception.Status == StatusCodes.Status404NotFound)
        {
        }
    }

    public CallWebhookEvent VerifyWebhook(byte[] body, string authorization)
    {
        EnsureConfigured();
        WebhookEvent parsed;
        try
        {
            parsed = new WebhookReceiver(_options.ApiKey, _options.ApiSecret).Receive(
                body,
                authorization,
                skipAuth: false,
                ignoreUnknownFields: true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new CallWebhookVerificationException(exception);
        }

        return new CallWebhookEvent(
            parsed.Event,
            parsed.Room?.Name,
            parsed.Participant?.Identity);
    }

    private RoomServiceClient CreateRoomService() =>
        new(GetHttpUrl(), _options.ApiKey, _options.ApiSecret);

    private string GetHttpUrl()
    {
        var uri = new Uri(_options.Url);
        var scheme = uri.Scheme switch
        {
            "ws" => "http",
            "wss" => "https",
            "http" => "http",
            "https" => "https",
            _ => throw new InvalidOperationException("LiveKit:Url must use ws, wss, http, or https."),
        };
        return new UriBuilder(uri) { Scheme = scheme }.Uri.ToString().TrimEnd('/');
    }

    private void EnsureConfigured()
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException(
                "LiveKit is not configured. Required settings: LiveKit:Url, LiveKit:ApiKey, LiveKit:ApiSecret.");
        }
    }
}
