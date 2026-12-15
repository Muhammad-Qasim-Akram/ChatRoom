import { AttachmentDto } from "./files";

// WebSocket frame types. Match the frames produced by ChatWebSocketMiddleware.cs
// and RealtimeService.cs (System.Text.Json, SnakeCaseLower).
//
// Dates: the WebSocket timestamp uses Django's str(datetime) text format
//   "YYYY-MM-DD HH:MM:SS+00:00" (RealtimeService.FormatTimestamp),
//   NOT ISO-8601. Typed as string either way.
//
// C# long -> JavaScript number.

// ---- frames the backend can send (server -> client) ----

export interface ServerUserJoin {
  type: "user_join";
  username: string;
}

export interface ServerUserLeave {
  type: "user_leave";
  username: string;
}

export interface ServerMessage {
  type: "message";
  message_id: number;
  message: string;
  username: string;
  avatar_url?: string;
  timestamp: string; // Django text format "YYYY-MM-DD HH:MM:SS+00:00"
  client_message_id: string | null;
  attachments: AttachmentDto[];
  message_type?: "text" | "call_log";
  call_id?: string | null;
}

export interface ServerReaction {
  type: "reaction";
  message_id: number;
  emoji: string;
  username: string;
  action: "added" | "removed" | "error";
}

export interface ServerMessageError {
  type: "message_error";
  code: string;
  client_message_id: string | null;
}

export interface ServerMessageDeleted {
  type: "message_deleted";
  message_id: number;
}

export interface ServerAttachmentRemoved {
  type: "attachment_removed";
  attachment_id: number;
}

export type ServerFrame =
  | ServerUserJoin
  | ServerUserLeave
  | ServerMessage
  | ServerReaction
  | ServerMessageError
  | ServerMessageDeleted
  | ServerAttachmentRemoved;

// ---- frames the client sends (client -> server) ----

export interface ClientMessage {
  type: "message";
  message: string;
  client_message_id?: string;
  attachments?: { upload_id: number; name: string }[];
}

export interface ClientReaction {
  type: "reaction";
  message_id: number;
  emoji: string;
}

export type ClientFrame = ClientMessage | ClientReaction;

// Every frame that can cross the WebSocket boundary, in either direction.
// Note: "message" appears in both directions with different payloads; keep
// ServerFrame and ClientFrame separate for the onmessage handler and send calls.
export type WebSocketFrame = ServerFrame | ClientFrame;

// Exhaustive switch helper. Calling assertNever in a default branch makes the
// compiler fail to compile if a frame type is not handled.
export function assertNever(x: never): never {
  throw new Error(`Unhandled WebSocket frame type: ${x}`);
}
