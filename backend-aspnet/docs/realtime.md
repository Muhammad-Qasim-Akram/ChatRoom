# Realtime (WebSocket) — Phase 2 + voice attachments (Phase 4)

## Connection auth

Sockets: `/ws/chat/{slug}/` (room) and `/ws/user/` (per-user events).
Authenticate with one of:

1. **Ticket (preferred):** `POST /api/ws/ticket` (auth required, rate-limited
   `ws_ticket` 30/60) with `{"kind":"user"|"chat","slug":"..."}` →
   `{"ticket":"...","expires_in":30}`. Connect with `?ticket=<ticket>`.
   Tickets are single-use, expire after 30s (`WebSockets:TicketTtlSeconds`),
   and are bound to kind (+ slug for chat, + optional `client_id`).
   A consumed/mismatched ticket does not fall through to token auth.
2. **Legacy query token:** `?token=<access_token>` — only when
   `WebSockets:AllowQueryToken=true` only for a temporary, controlled
   compatibility migration; it is disabled by default and should be disabled
   again after the client uses tickets.

Both paths validate signature, issuer/audience, lifetime (30s skew), the `tv`
(token-version) claim, and expiry. `Origin` header, when present and
`Cors:Origins` is configured, must be allowlisted (403 otherwise).

Client frames: `{"type":"ping"}` → `{"type":"pong"}`; `{"type":"reauth",
"token":"..."}` → `reauth_ok`/`reauth_failed` (refreshes the watchdog);
`{"type":"typing","state":"start"|"stop"}` in chat sockets.

## Watchdog (server → client)

Per connection, driven by the access token expiry carried at connect:

- `{"type":"auth_expiring"}` sent once at T-60s before expiry — client should
  refresh + `reauth`, or reconnect.
- Close `4401 token_expired` at expiry if not reauthenticated.
- Close `1008 idle_timeout` after >70s without a client frame.
- Chat sockets: membership rechecked periodically; close `4403 not_a_member`
  if the user was removed from the room.

## Message send: dedupe + rate limit

`{"type":"message","message":"...","client_msg_id":"<optional>","attachments":[...]}`

- `client_msg_id` must match `^[A-Za-z0-9_-]{1,64}$` (else
  `message_error invalid_client_msg_id`). Retrying with the same id returns
  the stored message frame with `"deduped":true` (unique index on
  `(room_id, sender_id, client_msg_id)`; the loser of a race also gets the
  deduped frame, never a second row).
- Per-user send limiter (`Messages` options): burst 20/10s, 120/min sliding
  windows → `message_error rate_limited` with `retry_after_seconds`; the
  socket stays open. Content over `Messages:MaxLength` (4000) →
  `message_error too_long`.

## Typing + presence

- Typing `start` is throttled to 1/2s per user+room; `stop` is unthrottled.
  Suppressed entirely when the sender has `show_online=false`. Broadcast to
  other room members: `{"type":"typing","room_slug","username","state"}`.
- Presence: `{"type":"presence","username","is_online"}` on `/ws/user` sockets
  of direct-room contacts only; subject hidden (`show_online=false`) → no
  broadcast. Offline is debounced 10s after last socket closes.
- REST: `GET /api/chat/presence/?usernames=a,b` (max 50, rate-limited
  `chat_presence`) → `[{"username","is_online"}]`; non-contacts report offline.
- History catch-up: `GET /api/chat/rooms/{slug}/messages?after_id=&limit=`
  (limit clamped 1–100) → `{"messages":[...asc],"has_more","next_after_id"}`.
  With no params the legacy bare array is returned.

## Voice attachments (Phase 4)

Send an uploaded audio file with client-side metadata in the attachment:

```json
{"type":"message","message":"","attachments":[
  {"upload_id":123,"name":"voice.webm",
   "meta":{"duration_ms":1500,"waveform":[1,2,3]}}]}
```

- `duration_ms`: required integer, 0–300000. `waveform`: optional array of
  ≤64 integers, each 0–255. Anything else →
  `message_error invalid_attachment_meta` and the message is not stored.
- Meta is accepted only when the file's **detected** (magic-number) mime is
  allowlisted audio: `audio/webm|ogg|mp4|mpeg|wav|x-wav|aac|flac|opus`.
  Detection now covers webm (EBML `webm` DocType), ogg, flac, mp3
  (ID3/frame sync), wav, and mp4/m4a brands.
- A valid meta marks the attachment `"kind":"voice"` and is stored normalized
  (`meta` jsonb) and projected as `meta` in WS frames, dedupe frames, and
  REST history. Audio **without** meta keeps the pre-existing `"file"` kind.

## Auth sessions (Phase 4)

- `GET /api/auth/sessions` → `[{id, created_at, last_used_at, user_agent,
  ip, current}]` — one entry per active refresh-token family, newest-used
  first. `id` is the family id; `current` matches the access token's `fam`
  claim. IPs are masked (IPv4 `a.b.c.0`, IPv6 first 4 hextets + `::`).
- `DELETE /api/auth/sessions/{id}` → revokes that family everywhere and
  closes its WebSockets (room + user sockets bound to the family). `204`;
  unknown/not-owned → `404 {"error":"session_not_found"}`.
- Both rate-limited (`auth_sessions` 60/60) and `[Authorize]`.
