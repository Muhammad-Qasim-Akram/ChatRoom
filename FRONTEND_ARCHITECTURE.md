# Frontend Architecture — Target Structure and Migration

Phase: Frontend Architecture, Security & Cleanup
Baseline: `d9a2ee6`
Scope: `frontend/` only. No backend changes.

---

## Status (this pass)

Focused audit fixes are applied and verified: typecheck, lint (0 errors/warnings), unit tests (2 suites / 11 tests), and a production build without source maps. Manual UI smoke and E2E were not run in this pass. The full relocation described below was **not** executed; it is a separate, behavior-sensitive migration. The target tree, import map and rules remain the plan for that phase. Do not treat the current files as moved.

---

## 1. Goal

Move the working frontend from a flat, prototype-named module set (`src/proto`, `src/context`, `src/api`, `src/auth`, `src/theme`, `src/utils`) into a feature-oriented structure while preserving every route, realtime behavior, file/upload flow, call flow and visual result.

This phase is **focused fixes plus a target design**, not a feature rewrite or an executed relocation. The two large components stay single components; any future relocation changes only their file locations and imports. Any UI text, class names, data shape, network call or timing that changes must be justified and verified.

---

## 2. Target tree

```
frontend/
  index.tsx                     # bootstrap (currently src/index.tsx)
  index.css                     # global styles (currently src/index.css)
  App.tsx                       # providers + routes (currently src/App.tsx)
  config/
    constants.ts                # public API/WS URL, storage keys, shared limits
  auth/
    AuthContext.tsx             # auth state, hydration, refresh, logout
    tokenStore.ts               # token/user persistence + storage events
    session.ts                  # session validation/refresh helpers
    useAuth.ts                  # optional convenience hook
  features/
    auth/
      AuthScreen.tsx            # login/signup/reset/complete
    calls/
      CallGrid.tsx              # LiveKit grid + call state
      CallGrid.css
    chat/
      ChatRoomApp.tsx           # shell: tabs, room list, selection, dialogs, toasts
      Conversation.tsx          # conversation: history, frames, media, uploads
      AddMembersDialog.tsx + .css
      RoomSettings.tsx          # + .css
      UserProfile.tsx           # + .css
      uploadSession.ts          # optional, only if resume is implemented
  realtime/
    UserRealtimeContext.tsx
    wsTicket.ts
  shared/
    ui/
      Avatar.tsx + .css
      Brand.tsx
      AiMessage.tsx + .css (if style lives in this file)
    lib/
      assistantIdentity.ts
      emoji.ts
      time.ts
  api/
    api.ts                      # Axios instance + refresh
    auth.ts
    chat.ts
    calls.ts
    files.ts
    errors.ts
    wsTicket.ts
    avatarUrls.ts               # moved Avatar presigned cache (or re-export)
  types/
    index.ts
    auth.ts, calls.ts, chat.ts, files.ts, uploads.ts, ws.ts
    TYPE_NOTES.md               # updated/removed stale sections
  theme/
    ThemeContext.tsx
  hooks/
    useCountdown.ts
  workers/
    hash.worker.ts
  e2e_*.js                      # operational tooling, unchanged
```

`src/proto/` is removed after every module is relocated and imports are updated. Empty directories are not tracked.

---

## 3. Ownership and boundaries

### App shell
- `app/App.tsx` owns providers and route definitions only. It does not fetch rooms or hold chat state.
- `features/chat/ChatRoomApp.tsx` owns the authenticated application experience: selected room, room/people/discover tabs, profile/settings/room dialogs, notifications, calls mounting, toasts, and local preferences.
- `features/chat/Conversation.tsx` owns the conversation pane: message list, history pagination, WebSocket frames, reactions/replies/translation/TTS, attachments/voice notes, recording, uploads and media preview/download.
- `features/auth/AuthScreen.tsx` owns only authentication UI and auth-flow state.
- `features/calls/CallGrid.tsx` owns LiveKit room/grid behavior and its styles.

### Shared
- `shared/ui/Avatar.tsx` owns avatar display and the presigned URL cache. It exports `clearAvatarUrlCache()` for auth lifecycle events. It must not import chat-specific APIs beyond the avatar endpoint.
- `shared/ui/Brand.tsx` owns branding/logo lockup.
- `shared/ui/AiMessage.tsx` owns assistant markdown rendering. It must remain safe (no raw HTML, secure link handling).
- `shared/lib/*` are pure helpers with no React dependency where possible.
- `api/` and `types/` remain cross-feature boundaries. Feature modules may import them; other features must not import one feature’s internals except shared UI.

### Realtime
- `realtime/UserRealtimeContext.tsx` owns the per-user socket and ticket lifecycle.
- `realtime/wsTicket.ts` owns ticket fetch/reauth helpers.
- `Conversation.tsx` owns its room socket and reauth behavior; it may import `wsTicket.ts` and types.

### Auth/token
- `auth/tokenStore.ts` is the only place that chooses/reads/writes token keys and storage backends.
- `auth/session.ts` owns refresh/logout/session validation.
- `auth/AuthContext.tsx` owns React auth state and calls `clearAvatarUrlCache()` when the authenticated user id changes or becomes null.

### Docs
- `types/TYPE_NOTES.md` must not reference removed files or claim missing guards that exist.
- `types/index.ts` comments must be accurate; redundant re-export comments can be removed.

---

## 4. Import migration map

| From | To | Notes |
|------|----|-------|
| `../context/AuthContext` | `../../auth/AuthContext` | `ChatRoomApp`, `Conversation`, `AuthScreen` (if imported) |
| `../context/UserRealtimeContext` | `../../realtime/UserRealtimeContext` | `ChatRoomApp`, `Conversation` |
| `../theme/ThemeContext` | `../../theme/ThemeContext` | `ChatRoomApp`, `Conversation` |
| `../api/files` | `../../api/files` | `Conversation` |
| `../api/chat` | `../../api/chat` | `Conversation` |
| `../api/wsTicket` | `../../realtime/wsTicket` | `Conversation` |
| `../api/errors` | `../../api/errors` | `AuthScreen` |
| `../api/auth` | `../../api/auth` | `AuthScreen` |
| `../hooks/useCountdown` | `../../hooks/useCountdown` | `AuthScreen` |
| `../types/chat` | `../../types/chat` | `AddMembersDialog` |
| `../shared/lib/assistantIdentity` | `../../shared/lib/assistantIdentity` | `ChatRoomApp`, `Conversation`, `UserProfile` |
| `../shared/ui/Avatar` | `../../shared/ui/Avatar` | `ChatRoomApp`, `Conversation`, `CallGrid`, `UserProfile` |
| `../shared/ui/Brand` | `../../shared/ui/Brand` | `AuthScreen`, `ChatRoomApp` (as applicable) |
| `../shared/ui/AiMessage` | `../../shared/ui/AiMessage` | `Conversation` |
| `../shared/lib/time` | `../../shared/lib/time` | `ChatRoomApp`, `Conversation` |
| `../shared/lib/emoji` | `../../shared/lib/emoji` | `Conversation` |
| `../types` | `../../types` | broad imports preserved where already used |

Relative depth: `src/features/chat/*` is three levels below `src`, so sibling `api/auth` imports become `../../api/auth`, while `src/proto/*` was one level below `src`. `src/features/auth/AuthScreen.tsx` is also three levels below `src`. `src/features/calls/CallGrid.tsx` is three levels below `src`.

After relocation, update every import with a TypeScript/ESLint check. Do not create `src/proto` compatibility re-exports unless a rollout requires them; none are needed for production.

---

## 5. Relocation rules

1. **Move, do not rewrite.** Preserve component/function/class names, CSS files, exported symbols and behavior. Use `git mv` where possible so history is preserved.
2. **Update imports mechanically, then typecheck.** Every moved file must be reachable from `src/index.tsx`; all route/component imports must resolve.
3. **Keep shared code generic.** Move a component to `shared/ui` only if it is reused or clearly generic. Chat-specific dialogs stay under `features/chat`.
4. **No behavior changes during relocation.** If a fix is needed (the Stage 3 list), separate it from the move or verify it immediately after; the final report must distinguish relocation-only changes from behavior fixes.
5. **CSS stays with the feature/component** unless it is truly global (`index.css`) or shared by multiple features (`shared/ui`). Colocate `.css` next to the component and update relative paths.
6. **Tests move with behavior.** `UserRealtimeContext.test.tsx` moves with the context; any Jest globals/types needed for lint must be fixed in the same step.
7. **E2E scripts remain** at `frontend/e2e_*.js`; they are not application code and are not relocated.
8. **Do not split** `ChatRoomApp`/`Conversation` during this phase. Future work may extract hooks (`useRoomSocket`, `useConversationUploads`, `useMediaPreview`) with behavior-preserving tests/manual checks.

---

## 6. Proposed feature responsibilities in detail

### `ChatRoomApp.tsx`
- App-level session/route integration already exists in `App.tsx`; this component should remain the authenticated workspace.
- Owns: selected room and members, notification list/request handling, create/join/settings/profile dialogs, calls element, toasts, collapsed-panel and theme preferences.
- Keeps: `roomAvatarPreview` cleanup and adds settings avatar preview cleanup.
- Removes unused `accessToken` if present; imports `clearAvatarUrlCache` on user identity change/null if it owns the auth listener (or use `AuthContext` effect).
- Must not become a place for conversation internals.

### `Conversation.tsx`
- Owns room socket lifecycle, history pagination and frames.
- Replaces `innerHTML` rendering with cloned nodes, preserving text/HTML semantics for the composer echo/attachment metadata.
- Adds `revokeObjectURL` cleanup for fetched media URLs and preview URLs on unmount/room change.
- Uses `clearAvatarUrlCache` indirectly through `AuthContext`; no direct cache access unless necessary.
- Keeps upload resume hook interface; if resume is not implemented, leave the no-op only if tests rely on it, but remove misleading type docs separately.
- Must not call auth actions directly beyond the existing contract.

### `AddMembersDialog.tsx` / `RoomSettings.tsx` / `UserProfile.tsx`
- Move as-is; keep local CSS; update only imports/paths. `RoomSettings` already revokes preview on change/unmount; verify.
- `UserProfile` moves to `shared/ui/Avatar` if it uses it; keeps assistant identity import in `shared/lib`.

### `CallGrid.tsx`
- Move to `features/calls`; use `shared/ui/Avatar`; no LiveKit logic changes.

### `AuthScreen.tsx`
- Move to `features/auth`; strip `#token=` after successful reset/sign-up completion; use `shared/ui/Brand`; no auth logic changes.

### `UserRealtimeContext.tsx`
- Move to `realtime/`; fix non-production logging; keep backoff/ticket/reauth behavior; move the test.

---

## 7. Verification gates for the migration

- `npm run typecheck` — no errors.
- `npm run lint` — no errors; no new warnings (warnings allowed only with an explicit reason).
- Unit tests — 2 suites / 11 tests pass; no test behavior changes.
- Production build — succeeds; no unused-symbol warning; source maps disabled if adopted.
- Manual smoke: login, room open, send text, upload image/file, voice note, avatar change, notification click, call join, logout/login. E2E scripts are optional and blocked by the missing `puppeteer-core`/fixed test password; do not claim E2E pass without running them.
- `git diff --stat` and `git status` confirm only intended files changed; no build artifacts or `.env` files.

---

## 8. What not to do

- Do not change backend behavior, CORS, headers, JWT lifetimes or storage protocol.
- Do not add a build-tool migration from CRA in this phase; `react-scripts` remains deprecated but functional.
- Do not force-fix CRA via `npm audit fix --force`; it can replace `react-scripts` with an invalid `0.0.0`.
- Do not add a blind CSP that breaks fonts/media/blob/blob WASM/WebSocket flows; header work belongs in server/infra.
- Do not delete `build/` artifacts without confirming they are not deployed; they are gitignored and regenerated.
- Do not start new Agent Manager sessions or commit/push for this phase unless explicitly requested.