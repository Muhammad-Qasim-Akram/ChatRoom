# TYPE_NOTES.md

Disagreements/gaps between the C# DTOs and WebSocket frames and the way the
frontend consumes the data. These are documented only — not fixed in this phase.

## 1. Nullable `room_slug` on NotificationDto

`NotificationDto.room_slug` is `string | null` (C# `string?`), i.e. the backend
can send `null` for notifications that are not tied to a room.

`ChatRoomApp.tsx` guards notification navigation:

```ts
if (n.room_slug) openRoomBySlug(n.room_slug);
```

so a null slug cannot produce the route `/rooms/null`. No action required.

## Notes on matching (no disagreement)

- REST DateTime fields serialize as ISO-8601 (System.Text.Json default).
- WebSocket timestamps use `RealtimeService.FormatTimestamp`:
  `yyyy-MM-dd HH:mm:sszzz` with invariant culture (for example
  `2026-12-22 12:00:00+00:00`). `utils/time.ts` `parseUtc` appends `Z` when no
  zone is present and otherwise parses the supplied zone.
- C# `long` ids map to JavaScript `number`.
- C# `string?` reference types map to `string | null` (not optional `?`).
- Attachment `kind`, room `type`, and file statuses use exact string literal
  values matching the C# enums/constants.
- The client-sent WebSocket `message` frame differs in shape from the
  server-sent `message` frame (client omits message_id/username/timestamp and
  includes `client_message_id`/`attachments` to attach). They are typed as
  `ClientMessage` and `ServerMessage` separately to avoid an ambiguous union.

## Room DTO — direct chat participant name (gap, not a disagreement)

`RoomDto` has `id, name, slug, created_at, message_count, members_count, type`.
There is no separate "other person's name" or participants field. The UI renders
`room.name` for direct chats too (ChatRoomApp.tsx), so the `name` field doubles
as the direct-chat peer name. The backend does not send a separate peer-name
field, so nothing to type here — documented as a gap in case a peer-name field
is added later.