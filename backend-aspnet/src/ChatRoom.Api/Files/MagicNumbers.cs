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

    public static string Detect(ReadOnlySpan<byte> b) => Detect(b, ReadOnlySpan<byte>.Empty);

    // `tail` carries the file's last bytes when available: ISO-BMFF/EBML muxers
    // often write the moov/Tracks metadata at the END of the file, and only
    // there can audio-only recordings be told apart from videos.
    public static string Detect(ReadOnlySpan<byte> b, ReadOnlySpan<byte> tail)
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
        // EBML: webm is used for voice notes AND videos — tell them apart by
        // the CodecID strings in the Tracks element (written near the front).
        // matroska stays unclassified (generic file) as before.
        if (b.Length >= 4 && b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3
            && ContainsAscii(b, "webm") && !ContainsAscii(b, "matroska"))
        {
            return ContainsAnyAscii(b, VideoCodecIds) ? "video/webm" : "audio/webm";
        }
        // ISO-BMFF (mp4/mov/m4a): classify by handler types + brands — the
        // major brand alone cannot distinguish audio-only recordings from
        // videos (both commonly use isom/mp4 brands).
        if (b.Length >= 12 && b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p')
            return DetectBmff(b, tail);
        // Legacy QuickTime (no ftyp): first box type at offset 4.
        if (b.Length >= 8 && (BoxTypeAt(b, 4) is "moov" or "mdat" or "free" or "skip" or "wide" or "pnot"))
            return "video/quicktime";
        if (b.Length >= 4 && b[0] == 0x25 && b[1] == 0x50 && b[2] == 0x44 && b[3] == 0x46) return "application/pdf";
        if (b.Length >= 4 && b[0] == 0x50 && b[1] == 0x4B && (b[2] == 0x03 || b[2] == 0x05 || b[2] == 0x07)) return "application/zip";
        // Executables (so we can reject them even if the browser lied).
        if (b.Length >= 2 && b[0] == 'M' && b[1] == 'Z') return "application/x-msdownload";
        if (b.Length >= 4 && b[0] == 0x7F && b[1] == 'E' && b[2] == 'L' && b[3] == 'F') return "application/x-executable";
        return "application/octet-stream";
    }

    private static readonly string[] VideoCodecIds =
    {
        "V_VP8", "V_VP9", "V_AV1", "V_MPEG2", "V_MPEG4", "V_THEORA", "V_REAL", "V_MS/VFW",
    };

    // ISO-BMFF major brands that are unambiguously video-capable containers
    // (audio-only files use M4A-family brands, or unknown "mp4"-family brands
    // when written by MediaRecorder muxers).
    private static readonly HashSet<string> VideoBrands = new()
    {
        "isom", "iso2", "iso3", "iso4", "iso5", "iso6", "iso7", "iso8", "iso9",
        "mp41", "mp42", "mp4v", "avc1", "avc3", "hvc1", "hev1", "dash",
        "msnv", "sinv", "M4V ", "3gp4", "3gp5", "3gp6",
    };

    private static readonly HashSet<string> AudioBrands = new() { "M4A ", "M4B ", "M4P " };

    private static string DetectBmff(ReadOnlySpan<byte> b, ReadOnlySpan<byte> tail)
    {
        var major = AsciiAt(b, 8, 4);
        // Compatible brands follow major+minor (16 bytes) inside the ftyp box.
        long boxSize = ((long)b[0] << 24) | ((long)b[1] << 16) | ((long)b[2] << 8) | b[3];
        var ftypLen = boxSize >= 8 && boxSize <= 4096 ? (int)Math.Min(boxSize, b.Length) : Math.Min(64, b.Length);
        var brands = new List<string> { major };
        for (var off = 16; off + 4 <= ftypLen; off += 4) brands.Add(AsciiAt(b, off, 4));

        if (major == "qt  ") return "video/quicktime";

        // Handler types (hdlr) in the moov metadata are definitive when the
        // sniffed head/tail windows contain them. A video file usually has
        // both tracks, so "vide" wins over "soun".
        var hasVide = ContainsAscii(b, "vide") || ContainsAscii(tail, "vide");
        if (hasVide) return "video/mp4";
        var hasSoun = ContainsAscii(b, "soun") || ContainsAscii(tail, "soun");
        if (hasSoun) return "audio/mp4";

        if (brands.Any(AudioBrands.Contains)) return "audio/mp4";
        if (VideoBrands.Contains(major)) return "video/mp4";
        // Unknown mp4-family major brand: keep the legacy audio classification
        // (browser MediaRecorder voice notes land here when their moov is
        // outside both sniff windows).
        return "audio/mp4";
    }

    private static string AsciiAt(ReadOnlySpan<byte> b, int offset, int length)
    {
        if (offset < 0 || offset + length > b.Length) return "";
        var chars = new char[length];
        for (var i = 0; i < length; i++) chars[i] = (char)b[offset + i];
        return new string(chars);
    }

    private static string BoxTypeAt(ReadOnlySpan<byte> b, int offset) => AsciiAt(b, offset, 4);

    private static bool ContainsAnyAscii(ReadOnlySpan<byte> b, IEnumerable<string> needles)
    {
        foreach (var needle in needles)
            if (ContainsAscii(b, needle)) return true;
        return false;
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