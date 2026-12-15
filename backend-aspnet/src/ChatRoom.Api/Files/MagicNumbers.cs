namespace ChatRoom.Api.Files;

// Detects the REAL type from the first bytes (magic numbers), never the file name
// or the browser-provided mime. Returns a canonical mime, or "application/octet-stream"
// when unknown. Also flags executable types so we can reject them.
public static class MagicNumbers
{
    // Extensions we never accept, regardless of what the bytes claim.
    public static readonly HashSet<string> BlockedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "exe", "bat", "cmd", "msi", "scr", "ps1", "sh", "js", "jar", "apk",
    };

    // Mime types that are executable / scriptable and must be rejected.
    private static readonly HashSet<string> BlockedMimes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/x-msdownload", "application/x-executable", "application/x-sh",
        "application/javascript", "text/javascript", "application/java-archive",
        "application/vnd.android.package-archive",
    };

    public static string Detect(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 &&
            b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A) return "image/png";
        if (b.Length >= 6 && ((b[0] == 'G' && b[1] == 'I' && b[2] == 'F') )) return "image/gif";
        if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' &&
            b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "image/webp";
        if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' &&
            b[8] == 'W' && b[9] == 'A' && b[10] == 'V' && b[11] == 'E') return "audio/wav";
        // Phase 4 audio containers (voice notes): ogg/flac/mp3/webm/mp4.
        if (b.Length >= 4 && b[0] == 'O' && b[1] == 'g' && b[2] == 'g' && b[3] == 'S') return "audio/ogg";
        if (b.Length >= 4 && b[0] == 'f' && b[1] == 'L' && b[2] == 'a' && b[3] == 'C') return "audio/flac";
        if (b.Length >= 3 && b[0] == 'I' && b[1] == 'D' && b[2] == '3') return "audio/mpeg";
        if (b.Length >= 2 && b[0] == 0xFF && (b[1] & 0xE0) == 0xE0) return "audio/mpeg"; // MPEG audio frame sync
        // EBML: only call it webm audio when the DocType says so (not matroska video).
        if (b.Length >= 4 && b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3
            && ContainsAscii(b, "webm") && !ContainsAscii(b, "matroska")) return "audio/webm";
        // ISO-BMFF (m4a/mp4 voice notes from mobile Safari/MediaRecorder).
        if (b.Length >= 12 && b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p'
            && (StartsWithAsciiAt(b, 8, "M4A") || StartsWithAsciiAt(b, 8, "mp4")
                || StartsWithAsciiAt(b, 8, "isom") || StartsWithAsciiAt(b, 8, "iso2"))) return "audio/mp4";
        if (b.Length >= 4 && b[0] == 0x25 && b[1] == 0x50 && b[2] == 0x44 && b[3] == 0x46) return "application/pdf";
        if (b.Length >= 4 && b[0] == 0x50 && b[1] == 0x4B && (b[2] == 0x03 || b[2] == 0x05 || b[2] == 0x07)) return "application/zip";
        // Executables (so we can reject them even if the browser lied).
        if (b.Length >= 2 && b[0] == 'M' && b[1] == 'Z') return "application/x-msdownload";
        if (b.Length >= 4 && b[0] == 0x7F && b[1] == 'E' && b[2] == 'L' && b[3] == 'F') return "application/x-executable";
        return "application/octet-stream";
    }

    private static bool ContainsAscii(ReadOnlySpan<byte> b, string needle)
    {
        for (var i = 0; i + needle.Length <= b.Length; i++)
            if (StartsWithAsciiAt(b, i, needle)) return true;
        return false;
    }

    private static bool StartsWithAsciiAt(ReadOnlySpan<byte> b, int offset, string needle)
    {
        if (offset + needle.Length > b.Length) return false;
        for (var i = 0; i < needle.Length; i++)
            if (b[offset + i] != (byte)needle[i]) return false;
        return true;
    }

    public static bool IsBlocked(string mime, string originalName)
    {
        if (!string.IsNullOrEmpty(mime) && BlockedMimes.Contains(mime)) return true;

        var ext = Path.GetExtension(originalName)?.TrimStart('.') ?? "";
        return BlockedExtensions.Contains(ext);
    }

    // True when the browser claimed a concrete image type but the real bytes are something
    // else (e.g. a text file renamed .png). "image/*" or a generic claim is not a mismatch.
    public static bool IsImageMismatch(string claimed, string detected)
    {
        if (string.IsNullOrEmpty(claimed)) return false;
        // Normalize the common "image/jpg" typo to "image/jpeg".
        if (claimed.Equals("image/jpg", StringComparison.OrdinalIgnoreCase)) claimed = "image/jpeg";

        var claimedIsImage = claimed.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                             && !claimed.EndsWith("/*", StringComparison.OrdinalIgnoreCase);
        if (!claimedIsImage) return false;

        return !string.Equals(claimed, detected, StringComparison.OrdinalIgnoreCase);
    }
}