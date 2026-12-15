namespace ChatRoom.Api.Data.Entities;

// A file attached to a message. A single message can have several attachments.
// thumbnail_file_id points at another stored_files row (server-generated, Phase 3).
public class MessageAttachment
{
    public long Id { get; set; }                   // "id"
    public long MessageId { get; set; }            // "message_id" (FK chat_message)
    public long FileId { get; set; }               // "file_id" (FK stored_files)
    public string OriginalName { get; set; } = ""; // "original_name" (as the user saw it)
    public string Kind { get; set; } = "file";     // "kind": image | voice | file
    // Phase 4: normalized voice metadata JSON
    // ({"duration_ms":..., "waveform":[...]}) — voice attachments only, else null.
    public string? Meta { get; set; }               // "meta" (jsonb)
    public int? Width { get; set; }                // "width" (images only)
    public int? Height { get; set; }               // "height" (images only)
    public long? ThumbnailFileId { get; set; }     // "thumbnail_file_id" (FK stored_files, nullable)

    public Message Message { get; set; } = null!;      // navigation
    public StoredFile File { get; set; } = null!;      // navigation
    public StoredFile? ThumbnailFile { get; set; } = null!; // navigation
}

public static class AttachmentKind
{
    public const string Image = "image";
    public const string Voice = "voice"; // Phase 4: audio + validated voice meta
    public const string File = "file";
}