# Message requests, blocks, reports — Phases 3A/3B

All endpoints require `[Authorize]` and are rate-limited (`chat_requests` /
`chat_blocks`, 30/60 per user). Errors use `{ "error": "<code>" }` unless
noted. Blocked pairs are treated silently wherever the UI would leak state:
creating a direct room or sending a message request to someone who blocked
you (or whom you blocked) returns a fake/empty success value and stores
nothing.

## Message requests (`/api/chat/requests`)

For users with `require_message_approval=true`, a non-contact's first direct
contact starts as a request instead of a room.

| Endpoint | Behavior |
|---|---|
| `POST /api/chat/requests` `{"to_username","first_message"}` | `201` request DTO `{id,from_username,to_username,status,first_message,created_at,expires_at}`. Unknown user → `404 user_not_found`; self → `400 cannot_request_self`; `first_message` > 300 chars → field error. Same-direction resend is idempotent (returns the pending request); a reverse pending request → `409 incoming_request_exists` with `{id,from_username}`. Declined < 7 days ago → silent success DTO with `id:0` (no row, nothing delivered). Cap 20/day per sender (`Requests:MaxPerDay`) → `429 request_limit_reached` + `retry_after_seconds` (to UTC midnight). Blocked pair → silent `id:0`. |
| `GET /api/chat/requests?direction=incoming\|outgoing` | Pending only when direction given; without it, all statuses. Newest first, max 100. Expired pendings are marked `expired` lazily. |
| `POST /api/chat/requests/{id}/accept` | Recipient only (else `404 request_not_found`). Already-accepted → returns the room. Expired/non-pending → `409 request_not_pending`. Creates/returns the direct room (`201`-style room DTO, `200`). |
| `POST /api/chat/requests/{id}/decline` | Recipient only; idempotent. Starts the 7-day resend cooldown. |
| `DELETE /api/chat/requests/{id}` | Sender cancels; idempotent. |

Requests expire after 30 days (`Requests:ExpiryDays`); a background sweep
marks overdue pendings `expired`. One pending request per ordered pair
(partial unique index).

## Blocks (`/api/chat/blocks`)

| Endpoint | Behavior |
|---|---|
| `POST /api/chat/blocks/{username}` | `201` `{"username","blocked_at"}`; idempotent; unknown → `404 user_not_found`, self → `400 cannot_block_self`. Cancels pending message requests in both directions. |
| `DELETE /api/chat/blocks/{username}` | `204`; idempotent silent even if never blocked. |
| `GET /api/chat/blocks` | Caller's blocks, newest first. |

Effects of a block (either direction):

- Direct-room creation returns a fake room (`id:0`, empty slug) — no room is
  created and nothing is revealed.
- Sending in an existing direct room → WS `message_error cannot_send`; the
  blocked user receives nothing (message is not stored).
- Blocked users are excluded from user search, typing, presence, reaction
  and message notifications, and call invites (call participants get `busy`,
  no ring).
- Group add-members silently skips blocked users.
- Profile visibility is unchanged by blocks (profile gating is
  discoverable/contact/shared-room based — see `docs/verification/api-contract.md`).

## Reports (`/api/chat/reports`)

`POST /api/chat/reports` `{"to_username","reason","details"?,"message_id"?}`
→ `202` report DTO. `reason` ∈ `spam|harassment|impersonation|other`
(else 400). `details` ≤ 500 chars. Unknown target → `404 user_not_found`;
unknown `message_id` → field error. Cap `Reports:MaxPerDay` (10) →
`429 report_limit_reached` + `retry_after_seconds`.

## Notifications tie-in (Phase 3C)

Creating a request notifies the target (`message_request`, payload
`{"request_id","from_username"}`); accepting notifies the sender
(`request_accepted`, payload `{"request_id","room_slug","from_username"}`).
See `docs/notifications.md`.
