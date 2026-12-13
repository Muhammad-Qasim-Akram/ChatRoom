# Rooms and read state (Step 3)

Backend reference for room fields, explicit membership, unread counts, the
preview room list, discover/join, member management and realtime frames.

## Schema

Migration `20261212040110_AddRoomFieldsAndReadState`.

### `chat_room` (new columns)

| Column | Notes |
|---|---|
| `description` | Plain text, max 200 chars, nullable (empty clears it). |
| `tags` | Comma-separated lowercase tags, max 5, each 2–20 chars `[a-z0-9_-]`. Stored normalized (trimmed, lowercased, deduped). |
| `last_message_id` | Pointer to the newest message (any kind, incl. `call_log`), nullable. |
| `last_message_at` | Timestamp of that message, indexed for list ordering. |

Backfill: newest message per room by `timestamp DESC, id DESC`.

### `chat_room_members` (explicit join entity `RoomMember`)

Replaces the implicit M2M. Composite PK `(room_id, user_id)`, cascade deletes.

| Column | Notes |
|---|---|
| `role` | `owner` \| `member`. Exactly one owner per room (backfilled from `Room.CreatedBy`; creator of new rooms). |
| `joined_at` | When the user joined. |
| `last_read_message_id` | Caller's read pointer (see Read state). Backfilled to the room's last message at migration time, so pre-existing history is not unread. |

Message indexes: `(room_id, id)` and `(room_id, timestamp)` for pagination/unread counts.

## Endpoints

All under `/api/chat/rooms`, authenticated. Private/direct rooms the caller is
not a member of return **404** (never 403) so existence is not leaked.

### Legacy list — unchanged

`GET /api/chat/rooms/` → `RoomDto[]` (`id, name, slug, created_at, message_count, members_count, type, description, tags`),
public-or-member visibility, ordered by name. Kept for existing clients/tests.
For direct rooms `name` is the other user's username.

### Create — `POST /api/chat/rooms/`

Existing semantics (exactly one other member ⇒ direct room; privacy checks
`CanCreateDirectRoomAsync`/`CanAddToGroupAsync`) plus:

- Optional `description` (≤200) and `tags` (≤5 × 2–20 chars) — validated with
  field errors `{"description":[...]}` / `{"tags":[...]}` (400). Ignored for direct rooms.
- Validation: `name` required (normal rooms), ≤100 chars, unique; the slugified
  slug must also be unique/non-empty (400 `{"name":[...]}`).
- Creator gets `role=owner`; added members `role=member`, `joined_at=now`,
  `last_read_message_id=null` (no messages yet).

### Update room — `PATCH /api/chat/rooms/{slug}/` (Part A)

- **Owner only** (403 `{"error":"only the owner can update this room"}`; legacy
  `CreatedBy` fallback if no owner row exists).
- Direct rooms: 400 `cannot update a direct room`.
- Body fields are optional/partial: `name`, `description`, `tags`.
  `description: ""` and `tags: []` clear the values. Same validation as create.
- **Slug does not change on rename** (stable URLs and WS group names).
- Unknown slug → 404. Returns the updated `RoomDto`.
- Broadcasts `room_updated` (below) to the room group.

### Preview list — `GET /api/chat/rooms/preview/?cursor=&limit=` (Part C)

Sidebar list: only rooms the caller is a **member** of (discover covers the rest).

Query: `limit` default 20, clamped 1–50. `cursor` is an opaque Base64
`<ticks>:<id>` keyset cursor from a previous `next_cursor`; invalid cursor → 400
`{"cursor":[...]}`.

Order: most recent activity first — `(last_message_at ?? created_at) DESC, id DESC`.

Response `{ items: RoomListItem[], next_cursor }`:

```jsonc
{
  "id": 1, "name": "general", "slug": "general", "type": "public",
  "description": null, "tags": [],
  "created_at": "…", "member_count": 3, "role": "owner",
  "last_message": {           // null when the room has no messages
    "id": 42, "kind": "text", // text | voice | file | call_log
    "preview": "…",           // plain text, ≤120 chars (call_log: message content;
                              // attachment-only: first attachment name)
    "sender_username": "bob", "sender_display_name": "Bob",
    "created_at": "…"
  },
  "last_message_at": "…",
  "unread_count": 2,
  "peer": null,               // direct rooms: { username, display_name, avatar_url, is_online }
  "member_previews": [ { "username": "…", "display_name": "…", "avatar_url": "…" } ] // non-direct, ≤3 others first
}
```

- Direct rooms: `name` = peer's username; `peer.is_online` is `null` unless the
  peer's `show_online` setting allows it.
- `member_previews` excludes the caller unless the caller is the only member.
- The preview list loads members/last-messages/attachments/unread rows in a
  **constant number of queries** (batched; no per-room queries).
- All `DateTime` values serialize as UTC ISO-8601 with a trailing `Z`.

### Read state — `POST /api/chat/rooms/{slug}/read/` (alias `.../mark-read/`) (Part B)

Body `{ "up_to_message_id": 42 }` → `{ "unread_count": n }`.

- Advances the caller's `last_read_message_id` **monotonically** (never regresses).
- `up_to_message_id` must be positive and belong to this room → otherwise 400
  `{"up_to_message_id":[...]}`.
- Non-member → 404. Sender's own messages never count as unread.
- Broadcasts `messages_read` (below) to the room group **only if the reader's
  `read_receipts` setting is true** (default true). With `read_receipts=false`
  the pointer still advances and the returned count is correct — only the
  frame is suppressed, so other members learn nothing about the read.

Unread count definition (preview list, mark-read):

```
count(messages where room_id = room AND id > (last_read_message_id ?? 0) AND sender_id != caller)
```

New joiners (join/add/create backfill) start with `last_read_message_id` set to
the room's current last message, so pre-join history is not unread.

**Last-message maintenance** (same transaction as the write):

- `RealtimeService.SaveMessageAsync`: sets `last_message_id/at`, and the
  sender's read pointer to the new message.
- Call-log messages (`CallsService`): same pointer updates.
- `MessagesService.DeleteAsync`: recomputes the pointer to the newest remaining
  message (or `null`), then broadcasts the existing `message_deleted` frame.
- After commit, `RealtimeService` also sends a `room_activity` frame to every
  member's `/ws/user` sockets (see Realtime frames).

### Discover — `GET /api/chat/rooms/discover/?q=&cursor=&limit=` (Part D)

Public rooms the caller has **not** joined. `q` (optional) is a case-insensitive
substring match over name/description/tags. Order: `created_at DESC, id DESC`
with the same keyset cursor format as the preview list.

Response `{ items: [{ name, slug, description, tags, member_count, member_previews, created_at }], next_cursor }`.

**Member visibility:** `member_previews` here are built for a non-member
viewer, so members with `discoverable=false` are hidden unless they are the
viewer's contact (share a direct room) — the same rule now applies for every
caller (see Members below). `member_count` still includes them.

### Join — `POST /api/chat/rooms/{slug}/join/` (Part D)

- Public rooms: joins (idempotently — no duplicate member row) and returns
  `{ "message": "joined <Name>", "room": <RoomListItem> }`.
- Already-member private/direct rooms keep the legacy `{ "message": … }` response.
- Non-member private/direct or unknown slug → 404 `{"error":"room not found"}`.
- Full room → `409 {"error":"room_full"}` (see Capacity & rate limits).
- Broadcasts `member_joined` when a new member actually joins.

### Members — `GET /api/chat/rooms/{slug}/members/?cursor=&limit=` (Part E)

Accessible rooms only (public, or member for private/direct); otherwise 404.

Order: owner first, then `joined_at`, then username. `cursor` is the last
returned **username** (usernames are unique); invalid cursor → 400.

```jsonc
{ "items": [ { "username": "…", "display_name": "…", "avatar_url": "…",
               "role": "owner", "joined_at": "…", "is_online": true } ],
  "next_cursor": null }
```

`is_online` is `null` when that user's `show_online` is false (caller's own
entry always shows their real status).

**Member visibility:** members with `discoverable=false` are hidden from
**every** caller — including co-members — in member lists, room-detail
members, and `member_previews` (room-list preview and discover), unless the
viewer is that user themselves or their contact (share a direct room). The
same filtering applies to the `members` list in `GET /rooms/{slug}` (room
detail). Member counts (`member_count`/`members_count`) are unaffected and
always include hidden members.

### Add / remove / leave / delete (existing routes, migrated to roles)

- `POST /{slug}/members/` — owner only; direct rooms rejected. Added users get
  `role=member`, `joined_at=now`, read pointer at current last message.
  Privacy (`add_to_groups`) silently skips ineligible users, as before.
  If adding the eligible users would exceed the member cap, the whole add is
  rejected with `409 room_full` (nothing is added).
- `DELETE /{slug}/members/{username}` — owner only; cannot remove self (use
  leave); direct rooms rejected.
- `POST /{slug}/leave/` — direct room: deletes the room. **Owner leaving
  transfers ownership** to the earliest-joined remaining member (and updates
  `created_by`); an owner leaving an empty room deletes it.
- `DELETE /{slug}/` — owner only.

## Capacity & rate limits

Config section `Rooms` (`appsettings.json`, env-overridable e.g. `Rooms__MaxMembersPerRoom`):

```jsonc
"Rooms": {
  "MaxMembersPerRoom": 500,
  "Join":     { "PermitLimit": 10,  "WindowSeconds": 60 },
  "Discover": { "PermitLimit": 30,  "WindowSeconds": 60 },
  "MarkRead": { "PermitLimit": 120, "WindowSeconds": 60 }
}
```

- **Member cap:** create (creator + accepted members), join/join-and-get, and
  add-members all check the resulting count. Exceeding it returns
  `409 {"error":"room_full"}` and changes nothing. Already-members re-joining
  an idempotent join are not affected.
- **Rate limits** (per authenticated user, fixed window; exceeded →
  `429 {"error":"rate_limited","retry_after_seconds":N}` + `Retry-After` header):

  | Endpoint | Policy | Default |
  |---|---|---|
  | `POST /rooms/{slug}/join/` | `rooms_join` | 10 / 60s per user |
  | `GET /rooms/discover/` | `rooms_discover` | 30 / 60s per user |
  | `POST /rooms/{slug}/read/` (+ alias) | `rooms_mark_read` | 120 / 60s per user |

## Realtime frames (Part F)

Room group `chat_{slug}` (existing `message`, `reaction`, `message_deleted`
frames unchanged). New frames are additive JSON:

| `type` | Channel | Fields | Sent when |
|---|---|---|---|
| `room_updated` | room group | `room_slug`, `room{id,name,slug,type,description,tags}` | PATCH succeeds |
| `messages_read` | room group | `room_slug`, `username`, `up_to_message_id`, `unread_count` | mark-read called **and reader's `read_receipts=true`** |
| `member_joined` | room group | `room_slug`, `username` | join actually adds a member |
| `member_added` | room group | `room_slug`, `username`, `added_by` | owner adds members |
| `member_removed` | room group | `room_slug`, `username` | owner removes a member |
| `member_left` | room group | `room_slug`, `username`, `new_owner_username` (nullable) | a member leaves |
| `room_activity` | `/ws/user`, per member | `room_slug`, `last_message{id,kind,preview,sender_username,sender_display_name,created_at}`, `unread_count` | a message is created (after commit) — sent to **every** member's user sockets; `unread_count` is per-recipient |

`room_activity.last_message.kind` is `text|voice|file` using the same preview
rules as the preview list (`call_log` messages are created outside
`SaveMessageAsync` and don't emit it).

## Security notes

- Every new read path goes through membership/`RoomAccessService`; private and
  direct rooms return 404 to non-members (no existence leak), including
  members-list, mark-read and join.
- Updates/deletes/add/remove are owner-checked server-side.
- `is_online` in member/peer previews respects `show_online`; member
  identities in discover previews / members lists respect `discoverable`
  for non-member viewers (contacts excepted).
- `messages_read` is only broadcast when the reader's `read_receipts` is true.
- Cursors are opaque but not signed; they only affect pagination position
  within results the caller is already authorized to see.

## Tests

`tests/ChatRoom.Tests/RoomsReadStateTests.cs` (create/PATCH validation,
preview+unread+pagination, mark-read monotonicity, discover/join idempotency,
members pagination, owner-leave transfer, delete-message recompute, direct-room
peer) plus `RealtimeServiceTests.SaveMessage_AdvancesLastMessagePointer_AndSenderReadPointer`.

Step 3 review additions in `tests/ChatRoom.Tests/Step3ReviewTests.cs`:
`MarkReadReceiptsTests` (frame only when `read_receipts=true`),
`PreviewQueryCountTests` (constant DB command count for 5 vs 50 rooms),
`Step3ReviewIntegrationTests` (`room_activity` on `/ws/user` to every member,
non-discoverable hiding vs contacts, `expires_at` trailing `Z`, reset/signup
error bodies, matrix cells), and `RoomsLimitsTests`
(`room_full` on create/join, join/discover/mark-read rate limits).
