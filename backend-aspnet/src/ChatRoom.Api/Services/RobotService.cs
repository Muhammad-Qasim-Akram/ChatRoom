using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ChatRoom.Api.Services;

public sealed record RobotContact(string Username, string? DisplayName, string? Email);

public class RobotService : IRobotService
{
    private readonly AppDbContext _db;
    private readonly GroqOptions _groq;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<RobotService> _logger;

    public RobotService(AppDbContext db, IOptions<GroqOptions> groq, IHttpClientFactory http, ILogger<RobotService> logger)
    {
        _db = db;
        _groq = groq.Value;
        _http = http;
        _logger = logger;
    }

    public async Task<string?> GetResponseAsync(long userId, string userMessage, IReadOnlyList<string> imageUrls, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_groq.ApiKey)) return null;

        var user = await _db.Users.AsNoTracking()
            .Include(u => u.Profile)
            .Include(u => u.Settings)
            .FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return null;

        // Contacts: users the viewer shares a direct room with.
        var userRoomIds = await _db.RoomMembers.AsNoTracking()
            .Where(rm => rm.UserId == userId && rm.Room.RoomType == RoomTypes.Direct)
            .Select(rm => rm.RoomId)
            .ToListAsync(ct);
        var contacts = await _db.RoomMembers.AsNoTracking()
            .Where(rm => userRoomIds.Contains(rm.RoomId) && rm.UserId != userId)
            .Select(rm => new RobotContact(
                rm.User.Username,
                rm.User.DisplayName,
                rm.User.Email))
            .Distinct()
            .Take(50)
            .ToListAsync(ct);

        var systemPrompt = BuildSystemPrompt(user, contacts);

        // Build multimodal user content: text + images
        var userContentParts = new List<object>();
        if (!string.IsNullOrWhiteSpace(userMessage))
            userContentParts.Add(new { type = "text", text = userMessage });
        foreach (var url in imageUrls)
            userContentParts.Add(new { type = "image_url", image_url = new { url } });

        var hasImages = imageUrls.Count > 0;
        var userContent = hasImages ? (object)userContentParts : userMessage;

        var payload = new
        {
            model = _groq.Model,
            messages = new object[]
            {
                new { role = "system", content = (object)systemPrompt },
                new { role = "user", content = userContent },
            },
            temperature = 0.7,
            max_tokens = 1000,
        };

        var json = JsonSerializer.Serialize(payload);
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.groq.com/openai/v1/chat/completions")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _groq.ApiKey);

        using var res = await _http.CreateClient().SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            _logger.LogWarning("Groq API returned {StatusCode} for user {UserId}", res.StatusCode, userId);
            return null;
        }

        var body = await res.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array
            && choices.GetArrayLength() > 0
            && choices[0].TryGetProperty("message", out var msg)
            && msg.TryGetProperty("content", out var content))
        {
            return content.GetString()?.Trim();
        }
        _logger.LogWarning("Groq API returned unexpected payload for user {UserId}", userId);
        return null;
    }

    public async Task<string?> TranslateAsync(string text, string targetLanguage, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_groq.ApiKey)) return null;
        if (string.IsNullOrWhiteSpace(text)) return null;

        var languageName = targetLanguage.ToLowerInvariant() switch
        {
            "ur" => "Urdu",
            "hi" => "Hindi",
            "pa" => "Punjabi",
            _ => null,
        };
        if (languageName is null) return null;

        var systemPrompt =
            "You are a professional translator. Translate the user's message into " + languageName + " (" + targetLanguage + "). " +
            "Preserve the original meaning, tone, and any markdown formatting (bold, lists, links, code). " +
            "Reply with only the translation — no explanations, no notes, no original text.";

        var payload = new
        {
            model = _groq.Model,
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = text },
            },
            temperature = 0.2,
            max_tokens = 1200,
        };

        return await ChatCompletionAsync(payload, ct);
    }

    private async Task<string?> ChatCompletionAsync(object payload, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_groq.ApiKey)) return null;

        var json = JsonSerializer.Serialize(payload);
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.groq.com/openai/v1/chat/completions")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _groq.ApiKey);

        using var res = await _http.CreateClient().SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            _logger.LogWarning("Groq API returned {StatusCode}", res.StatusCode);
            return null;
        }

        var body = await res.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array
            && choices.GetArrayLength() > 0
            && choices[0].TryGetProperty("message", out var msg)
            && msg.TryGetProperty("content", out var content))
        {
            return content.GetString()?.Trim();
        }
        _logger.LogWarning("Groq API returned unexpected payload");
        return null;
    }

    public async Task<byte[]?> GetSpeechAsync(string text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_groq.ApiKey)) return null;
        if (string.IsNullOrWhiteSpace(text)) return null;

        var payload = new
        {
            model = _groq.TtsModel,
            input = text,
            voice = _groq.TtsVoice,
            response_format = "wav",
        };
        var json = JsonSerializer.Serialize(payload);
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.groq.com/openai/v1/audio/speech")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _groq.ApiKey);

        using var res = await _http.CreateClient().SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            var errBody = await res.Content.ReadAsStringAsync(ct);
            _logger.LogWarning("Groq TTS returned {StatusCode}: {Body}", res.StatusCode, errBody);
            return null;
        }
        return await res.Content.ReadAsByteArrayAsync(ct);
    }

    private static string BuildSystemPrompt(User user, IReadOnlyList<RobotContact> contacts)
    {
        var displayName = string.IsNullOrWhiteSpace(user.DisplayName) ? user.Username : user.DisplayName;
        var joined = user.DateJoined.ToString("yyyy-MM-dd");
        var email = string.IsNullOrWhiteSpace(user.Email) ? "(not set)" : user.Email;
        var bio = string.IsNullOrWhiteSpace(user.Profile?.Bio) ? "(no bio set)" : user.Profile.Bio;

        var sb = new StringBuilder();
        sb.Append("You are Robot, the assistant that lives in ChatRoom, a real-time messaging app. ");
        sb.Append("You live in each user's personal direct room and answer questions about the app and about the user's own account and most importantly any other things as well. ");
        sb.Append("Keep answers concise, friendly, and helpful. Do not claim to be human. ");
        sb.Append("If asked about features you don't know, say so honestly.\n\n");
        sb.Append("=== THE USER ===\n");
        sb.Append($"- Username: {user.Username}\n");
        sb.Append($"- Display name: {displayName}\n");
        sb.Append($"- Email: {email}\n");
        sb.Append($"- Bio: {bio}\n");
        sb.Append($"- Member since: {joined}\n\n");
        sb.Append("=== THE USER'S CONTACTS (direct-message partners) ===\n");
        if (contacts.Count == 0)
        {
            sb.Append("(none yet)\n");
        }
        else
        {
            foreach (var c in contacts)
            {
                sb.Append($"- {c.Username}" + (string.IsNullOrWhiteSpace(c.DisplayName) ? "" : $" ({c.DisplayName})") + $" — {c.Email ?? "(no email)"}\n");
            }
        }
        sb.Append("\n=== ABOUT CHATROOM ===\n");
        sb.Append("- Real-time messaging over WebSockets with rooms (public, private, direct).\n");
        sb.Append("- Direct messages between two people; message requests for people you haven't chatted with.\n");
        sb.Append("- Emoji reactions, read receipts, message editing/deletion, typing indicators.\n");
        sb.Append("- File attachments with previews, download, and optional client-side compression.\n");
        sb.Append("- Voice notes recording and playback with waveform.\n");
        sb.Append("- Image attachments with vision understanding (I can see and describe images you send).\n");
        sb.Append("- 1:1 and group voice/video calls via LiveKit.\n");
        sb.Append("- Blocks, reports, user search, notifications with unread counts.\n");
        sb.Append("- Light/dark/system themes, read-receipt and auto-download media settings.\n\n");
        sb.Append("=== VOICE / AUDIO CAPABILITY ===\n");
        sb.Append("- You CAN speak and generate audio voice notes. When the user sends you a voice note, or asks you to \"answer in audio\", \"speak\", or \"talk back\", reply with a voice note only (no text).\n");
        sb.Append("- For normal text messages, reply with text only (the user can tap Speak to hear your voice).\n");
        sb.Append("- Keep spoken answers concise and natural-sounding since they will be read aloud.\n\n");
        sb.Append("=== VISION / IMAGE CAPABILITY ===\n");
        sb.Append("- You CAN see and understand images. When the user sends you an image (with or without a caption), describe what you see, answer questions about it, OCR text if present, and be helpful.\n");
        sb.Append("- If the image contains text, you can read and transcribe it.\n");
        sb.Append("- Keep image descriptions concise but accurate.\n\n");
        sb.Append(" Only use the user's contact info and profile above when answering. Never invent contacts or rooms. ");
        sb.Append(" Reply in the same language as the user's message.");

        return sb.ToString();
    }
}
