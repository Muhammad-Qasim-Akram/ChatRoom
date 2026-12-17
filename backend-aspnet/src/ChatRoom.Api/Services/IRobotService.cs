namespace ChatRoom.Api.Services;

public interface IRobotService
{
    /// <summary>
    /// Gets a response from the Robot (Groq) for a user's message in their Robot direct room.
    /// Returns null when Groq is not configured (no API key) so the caller can skip silently.
    /// </summary>
    Task<string?> GetResponseAsync(long userId, string userMessage, CancellationToken ct);

    /// <summary>
    /// Synthesizes speech for the given text via Groq TTS.
    /// Returns null when Groq is not configured or synthesis fails.
    /// </summary>
    Task<byte[]?> GetSpeechAsync(string text, CancellationToken ct);
}
