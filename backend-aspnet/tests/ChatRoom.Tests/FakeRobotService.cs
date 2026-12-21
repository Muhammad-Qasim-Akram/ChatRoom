using ChatRoom.Api.Services;

namespace ChatRoom.Tests;

internal sealed class FakeRobotService : IRobotService
{
    public Task<string?> GetResponseAsync(long userId, string userMessage, IReadOnlyList<string> imageUrls, CancellationToken ct)
        => Task.FromResult<string?>(null);

    public Task<byte[]?> GetSpeechAsync(string text, CancellationToken ct)
        => Task.FromResult<byte[]?>(null);

    public Task<string?> TranslateAsync(string text, string targetLanguage, CancellationToken ct)
        => Task.FromResult<string?>(null);
}
