using System.Text.Json;
using System.Text.Json.Serialization;

namespace ChatRoom.Api.Dtos;

// ---- request DTOs ----

public class InitFileRequest
{
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public string Mime { get; set; } = "";
    public long RoomId { get; set; }
    public string? Sha256 { get; set; } // Phase 2 (optional in Phase 1)
}

public class CompleteFileRequest
{
    public List<PartDto> Parts { get; set; } = new();
}

public class PartDto
{
    public int PartNumber { get; set; }

    [JsonPropertyName("etag")]
    public string ETag { get; set; } = "";
}

// ---- response DTOs ----

public class PresignedPartDto
{
    public int PartNumber { get; set; }
    public string Url { get; set; } = "";
}

public class InitFileResponse
{
    public long UploadId { get; set; }
    public int PartSize { get; set; }
    public List<PresignedPartDto> Parts { get; set; } = new();

    // Phase 2 dedup: when a verified file with the same hash+size exists, no upload is
    // needed. The client must prove possession of the claimed ranges before sending.
    public bool Dedup { get; set; }
    public long? FileId { get; set; }
    public List<RangeDto> Ranges { get; set; } = new();
}

public class RangeDto
{
    public long Offset { get; set; }
    public int Length { get; set; }
}

public class PossessionRequest
{
    public List<ProofDto> Proofs { get; set; } = new();
}

public class ProofDto
{
    public long Offset { get; set; }
    public int Length { get; set; }
    public string Sha256 { get; set; } = "";
}

public class PartsResponse
{
    public List<PartDto> Parts { get; set; } = new();
}

public class ResumeFileResponse
{
    public string FileName { get; set; } = "";
    public long Size { get; set; }
    public int PartSize { get; set; }
    public List<PartDto> UploadedParts { get; set; } = new();
    public List<PresignedPartDto> MissingParts { get; set; } = new();
}

public class CompleteFileResponse
{
    public long FileId { get; set; }
    public string Status { get; set; } = "pending"; // stored_files status after magic check
    public string Mime { get; set; } = "";
}

public class DownloadResponse
{
    public string Url { get; set; } = "";
    public int ExpiresIn { get; set; }
}

// The shape embedded in the chat_message WebSocket frame (additive; never the hash/key).
public class AttachmentDto
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public string Mime { get; set; } = "";
    public string Kind { get; set; } = "file";
    // Phase 4: voice metadata {"duration_ms":..., "waveform":[...]} — voice only.
    public JsonElement? Meta { get; set; }
}