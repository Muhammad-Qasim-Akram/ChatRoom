using System.Text;
using System.Text.Json;

namespace ChatRoom.Api.Files;

// Phase 4: voice-note attachment metadata.
// Shape: {"duration_ms": <int 0..300000>, "waveform": [<int 0..255> x <=64]}
// (waveform optional). Meta is accepted only for audio files whose DETECTED
// (magic-number) mime is in the allowlist below, and is stored normalized.
public static class VoiceMeta
{
    public const int MaxDurationMs = 300_000;
    public const int MaxWaveformSamples = 64;
    public const int MaxWaveformValue = 255;

    public static readonly HashSet<string> AudioMimes = new(StringComparer.OrdinalIgnoreCase)
    {
        "audio/webm", "audio/ogg", "audio/mp4", "audio/mpeg",
        "audio/wav", "audio/x-wav", "audio/aac", "audio/flac", "audio/opus",
    };

    public static bool IsVoiceMime(string? detectedMime) =>
        !string.IsNullOrEmpty(detectedMime) && AudioMimes.Contains(detectedMime);

    // Validates raw client meta against the detected mime and returns the
    // normalized JSON to store. Returns false when meta is present but invalid
    // (malformed, out of range, or the file is not allowlisted audio).
    // rawMeta null -> valid, normalized null (plain attachment, no voice).
    public static bool TryNormalize(string? rawMeta, string? detectedMime, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(rawMeta)) return true;
        if (!IsVoiceMime(detectedMime)) return false;

        try
        {
            using var doc = JsonDocument.Parse(rawMeta);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            if (!root.TryGetProperty("duration_ms", out var duration)
                || duration.ValueKind != JsonValueKind.Number
                || !duration.TryGetInt32(out var durationMs)
                || durationMs < 0 || durationMs > MaxDurationMs)
                return false;

            var waveform = new List<int>();
            if (root.TryGetProperty("waveform", out var wave)
                && wave.ValueKind != JsonValueKind.Null)
            {
                if (wave.ValueKind != JsonValueKind.Array || wave.GetArrayLength() > MaxWaveformSamples)
                    return false;
                foreach (var sample in wave.EnumerateArray())
                {
                    if (sample.ValueKind != JsonValueKind.Number || !sample.TryGetInt32(out var v)
                        || v < 0 || v > MaxWaveformValue)
                        return false;
                    waveform.Add(v);
                }
            }

            var sb = new StringBuilder();
            sb.Append("{\"duration_ms\":").Append(durationMs);
            if (waveform.Count > 0 || (root.TryGetProperty("waveform", out var w2) && w2.ValueKind == JsonValueKind.Array))
                sb.Append(",\"waveform\":[").Append(string.Join(",", waveform)).Append(']');
            sb.Append('}');
            normalized = sb.ToString();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // Parses stored meta for DTO projection; null when absent/corrupt.
    public static JsonElement? Parse(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return null;
        try { return JsonDocument.Parse(stored).RootElement.Clone(); }
        catch (JsonException) { return null; }
    }
}
