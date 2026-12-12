# Phase 0 report — hardening / realtime / requests / blocks / notifications

Read-only inspection of `backend-aspnet` before the new spec. Baseline: `dotnet build`
succeeds (0 errors); SQLite suite 135 passing (prior run). No code changed in this phase.

## Current state found

- **Notifications are per-message, uncoalesced.** `RealtimeService.SaveMessageAsync`
  (`RealtimeService.cs:145-165`) inserts one `Notification` per recipient per message
  (`notif_type="message"`, preview `"user: <80 chars>"`). `AddMembersAsync`
  (`ChatServices.cs:592-603`) inserts one per added user (also typed `message`).
  `Notification` entity has only `notif_type/preview/room_slug/is_read` (+ids/created_at) —
  no `type`, `payload`, `actor_id`, `read_at`. `NotifyMentionsOnly` is stored but never
  enforced; there is no @mention parsing, no reaction/missed-call notifications.
  Endpoints: list-unread, mark-all-read, unread-count only (`NotificationsController.cs`).
- **Send path is WebSocket-only.** No REST `POST` send endpoint exists in
  `MessagesController.cs` (only `DELETE /{id}`). Chat sends arrive as
  `{type:"message", message, attachments, client_message_id}` in
  `ChatWebSocketMiddleware.ReceiveLoop`; `client_msg_id` is echoed in the broadcast but
  **not stored or deduped** (`Message` has no such column). No length cap, no send rate limit.
- **Socket tracking** (`IRoomConnectionManager.cs`, `IUserConnectionManager.cs`):
  in-memory `ConcurrentDictionary` groups `chat_<slug>` and per-user sets; `RoomConnection`
  = socket + send lock + `UserId` + `ClientId` (GUID-generated for chat sockets,
  `?client_id=` honoured only on `/ws/user`). No expiry/family/activity state, no heartbeat:
  receive loops block on `ReceiveAsync` forever. Auth is `?token=` JWT validated once at
  upgrade (+ `tv` check); no Origin check, no ticket, no expiry recheck, no 4401/4403 closes.
  Revocation closes use 1008 `Token revoked` via `CloseAllForUserAsync`.
- **Rate limits** (`Program.cs:93-235`): global fixed window 1000/min + named auth/signup
  policies + partitioned per-user `rooms_join` (10/60), `rooms_discover` (30/60),
  `rooms_mark_read` (120/60). User search, room-member search, profile lookup: **no**
  per-endpoint limit (global only). 429 body `{error:"rate_limited", retry_after_seconds}`.
- **Avatars/thumbnails & EXIF:** `ThumbnailService` decode/re-encodes jpeg/png/webp to webp
  (metadata-free) and is used for chat thumbnails (`FileVerificationService`) — but only when
  a claimed hash matches; otherwise `FilesService.ThumbnailAsync` falls back to the
  **original** file. Avatars: `ProfileService.UpdateMeAsync` generates a fire-and-forget
  thumbnail but `DownloadAvatarAsync` serves the **original** upload (EXIF intact).
- **Room deletion leaks refcounts.** `MessagesService.DeleteAsync` decrements
  `stored_files.ref_count` atomically, but `RoomsService.DeleteAsync` and the
  direct/empty-room branches of `LeaveAsync` just remove the `Room` (cascade deletes
  messages/attachments) — `ref_count` never decremented, `zero_since` never set.
- **DateTime serialization:** REST is fully UTC `Z` via `UtcDateTimeJsonConverter`
  (registered in MVC, `CallsService.JsonOptions`, `RealtimeService.JsonOpts`,
  `ChatServices.BroadcastToRoomAsync`). Gaps: manual-string timestamps in the
  add-members notification frame (`ChatServices.cs:624`, `.fffZ`) and the WS text
  `timestamp` fields (`RealtimeService.cs:328` `"yyyy-MM-dd HH:mm:sszzz"`,
  `CallsService.cs:793`) — the latter are the documented-keep text format.
- **Already done (keep):** Step 3 room fields + explicit `RoomMember` (role/joined/read
  pointer), preview/discover/mark-read with constant query count, `room_activity` frames,
  privacy policy (discoverable/add-to-groups/require-approval/show-online/read-receipts
  send-gate), `room_full` 409 + partitioned room rate limits, UTC converter, error-body
  normalization, auth suite (signup flow, reset validate reasons, change-password
  rotation, token-version revocation).

## Profile privacy today (Phase 1 item 1)

`ProfileService.GetAsync` returns the full profile to any authenticated viewer;
`discoverable` is ignored there (search already hides non-discoverable users except exact
username matches, via `PrivacyPolicy.CanFindInSearchAsync`).

## Conflicts with earlier answers — resolved by the new spec's DECISIONs

| Earlier choice | New spec DECISION (followed) |
|---|---|
| Profile lookup stays public | Gate full profiles (404) unless discoverable/contact/shared-room; exact-username **search** still returns minimal `{id, username, display_name, avatar}` |
| Skip WS tickets | Tickets in scope; `?token=` kept behind `WebSockets:AllowQueryToken` (default `true`) |
| Defer account deletion | Not in this spec's scope (no deletion work) |

No DECISION disagreement requiring a stop: the new spec explicitly supersedes the above.
One unanswered earlier set (Redis/VAPID/admin/group-invites/emoji) is answered by the spec:
Redis and web push are out of scope; emoji allowlist default
`["👍","❤️","😂","😮","😢","🔥"]`; request defaults 20/day, 7d decline cooldown, 30d expiry.

## Plan

Phase 1 (no migration) → Phase 2 (client_msg_id) → 3A (message_requests) →
3B (blocks/reports) → 3C (notifications + mute) → Phase 4 (voice meta + sessions).
SQLite tests only; Postgres tests not run (user runs them).
