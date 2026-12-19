namespace ChatRoom.Api.Services;

public interface IRobotService
{
    /// <summary>
    /// Gets a response from the Robot (Groq) for a user's message in their Robot direct room.
    /// Returns null when Groq is not configured (no API key) so the caller can skip silently.
    /// </summary>
    /// <param name="userMessage">The user's text message (may be empty when only images are sent).</param>
    /// <param name="imageUrls">Presigned inline URLs of image attachments the user sent, if any.</param>
    Task<string?> GetResponseAsync(long userId, string userMessage, IReadOnlyList<string> imageUrls, CancellationToken ct);

    /// <summary>
    /// Synthesizes speech for the given text via Groq TTS.
    /// Returns null when Groq is not configured or synthesis fails.
    /// </summary>
    Task<byte[]?> GetSpeechAsync(string text, CancellationToken ct);

    /// <summary>
    /// Translates text into one of the supported languages (ur, hi, pa).
    /// Returns null when Groq is not configured or the language is unsupported.
    /// </summary>
    Task<string?> TranslateAsync(string text, string targetLanguage, CancellationToken ct);
}
