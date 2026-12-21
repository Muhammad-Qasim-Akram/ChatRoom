# Notifications — Phase 3C

Notifications are rows in `chat_notification` with a canonical `type`
(legacy `notif_type` column kept in sync), a JSON `payload`, an `actor_id`
(who caused it; legacy `sender_id` mirrors it), and `read_at` (set when read;
legacy `is_read` mirrors it). DTO: `{id,type,notif_type,payload,actor_id,
actor_username,sender_username,preview,room_slug,is_read,read_at,created_at}`.
Null legacy payloads project as `{"count":1}` for messages.

## Types and payloads

| Type | When | Payload |
|---|---|---|
| `message` | Room message, coalesced (below) | `{"room_slug","count","last_message_id","sender_username"}` |
| `mention` | `@username` in a room message (members only, ≤10 distinct, appearance order) | `{"room_slug","message_id","sender_username"}` |
| `reaction` | Someone reacts to your message (WS or REST) | `{"room_slug","message_id","emoji"}` |
| `added_to_room` | Added via `POST /{slug}/members` or create-with-members | `{"room_slug"}` |
| `message_request` | Incoming message request created | `{"request_id","from_username"}` |
| `request_accepted` | Your outgoing request was accepted | `{"request_id","room_slug","from_username"}` |
| `missed_call` | Call ended `missed` (ring timeout) while you were ringing/waiting | `{"call_id","room_slug","caller_username"}` |

## Fan-out rules (evaluated per recipient)

- **Coalescing:** plain messages bump the single unread `message`
  notification for (recipient, room): `count` increments, preview/actor/
  `created_at` refresh to the latest message.
- **Mentions always notify** — even when the room is muted or the user set
  `notify_mentions_only`.
- **Mute (`RoomMember.muted_until`):** suppresses `message` and `reaction`;
  mentions and missed calls still notify. Expired mutes are treated as
  unmuted (lazy).
- **`notify_mentions_only`:** suppresses plain `message` and `reaction`;
  allows `mention`, `missed_call`, and request notifications.
- **Blocks:** a blocked pair (either direction) never notifies.
- Self-actions never notify (own messages/reactions/calls).

## Mute endpoints

- `POST /api/chat/rooms/{slug}/mute` `{"until":"<ISO-8601>"}` → sets
  `muted_until`; `200 {"room_slug","muted":true,"muted_until"}`. Invalid or
  past `until` → `400 {"until":[...]}`. Non-member/unknown room →
  `404 {"error":"room not found"}`.
- `DELETE /api/chat/rooms/{slug}/mute` → clears; `200 {"muted":false,"muted_until":null}`.
- Room list items (`GET /api/chat/rooms/preview`) carry `"muted": bool` for
  the caller.

## Endpoints (`/api/chat/notifications`)

| Endpoint | Behavior |
|---|---|
| `GET` (no params) | Legacy: bare array of unread notifications. |
| `GET ?cursor=&limit=&unread_only=` | Paged: `{"items":[...],"next_cursor":<string\|null>}`. Cursor is base64 `"<ticks>:<id>"` (same scheme as rooms); `limit` clamped 1–100 (default 20). |
| `POST {id}/read` | Marks one read (sets `read_at`); returns the DTO. Unknown/not-owned → `404 notification_not_found`. |
| `DELETE {id}` | Deletes one; `204`. Unknown/not-owned → `404`. |
| `POST clear` | Deletes all of the caller's; `{"cleared":N}`. |
| `POST read` | Marks all read (legacy). |
| `GET unread-count` | `{"count":N}` (legacy). |

Read notifications are deleted after 30 days by the cleanup service
(`read_at < now-30d`).

## Schema notes

Migration `AddNotificationFieldsAndMute` adds `type` (default `message`),
`payload` (jsonb), `actor_id`, `read_at`, backfills from legacy columns
(`type = notif_type`, `actor_id = sender_id`,
`read_at = created_at` when read), and `room_members.muted_until`. Apply this
and other pending changes through the reviewed EF migration workflow in
`database-deployment.md`; API startup reports pending versions and does not
apply them.
