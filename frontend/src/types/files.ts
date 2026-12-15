// File-sharing boundary types. Match C# Dtos/FilesDtos.cs exactly (snake_case JSON).
// C# long -> JavaScript number. C# DateTime is not used here.

export type AttachmentKind = "file" | "image" | "voice";

export interface InitFileRequest {
  name: string;
  size: number;
  mime: string;
  room_id: number;
  sha256?: string | null; // C# string? -> nullable; omitted when undefined (matches original JS behavior)
}

export interface CompleteFileRequest {
  parts: PartDto[];
}

export interface PartDto {
  part_number: number;
  etag: string; // C# [JsonPropertyName("etag")]
}

export interface PresignedPartDto {
  part_number: number;
  url: string;
}

export interface InitFileResponse {
  upload_id: number;
  part_size: number;
  parts: PresignedPartDto[];
  dedup: boolean;
  file_id: number | null; // C# long? -> nullable
  ranges: RangeDto[];
}

export interface RangeDto {
  offset: number;
  length: number;
}

export interface PossessionRequest {
  proofs: ProofDto[];
}

export interface ProofDto {
  offset: number;
  length: number;
  sha256: string;
}

export interface PartsResponse {
  parts: PartDto[];
}

export interface ResumeFileResponse {
  file_name: string;
  size: number;
  part_size: number;
  uploaded_parts: PartDto[];
  missing_parts: PresignedPartDto[];
}

export interface CompleteFileResponse {
  file_id: number;
  status: string; // stored_files status after magic check
  mime: string;
}

export interface DownloadResponse {
  url: string;
  expires_in: number;
}

// The shape embedded in the chat_message WebSocket frame (additive; never the hash/key).
export interface AttachmentDto {
  id: number;
  name: string;
  size: number;
  mime: string;
  kind: AttachmentKind; // "file" | "image" | "voice"
  meta?: { duration_ms?: number; waveform?: number[] } | null;
}

// File status values referenced by the backend (StoredFileStatus / FileUploadStatus).
// Kept here as string literals since the frontend only observes them via the API/WS.
export type StoredFileStatus = "pending" | "verified" | "rejected";
export type FileUploadStatus = "completed";
