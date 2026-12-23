# Frontend Audit — ChatRoom React + TypeScript

Phase: Frontend Architecture, Security & Cleanup
Scope: `frontend/` (React 18, TypeScript, CRA 5 / `react-scripts` 5.0.1)
Baseline commit: `d9a2ee6`
Working tree at audit start: clean
Stage 1 status: read-only investigation complete; no application files were changed before this report.

---

## 1. Current architecture

### Entry, routing and providers
- `frontend/src/index.tsx` mounts `<App />` into `#root` and imports global `index.css`.
- `frontend/src/App.tsx` composes, outside-in: `ThemeProvider` → `AuthProvider` → `BrowserRouter` → `UserRealtimeProvider` → `AppRoutes`.
- `AppRoutes` gates protected UI on `useAuth().user`: authenticated routes are `/`, `/rooms`, `/rooms/:slug` (redirecting `/` to `/rooms`); unauthenticated routes are `/login`, `/signup`, `/register`, `/forgot-password`, `/complete-signup`, `/signup/complete`, `/reset-password`. Unknown routes redirect.
- There is a startup reveal animation (`RevealOverlay`) and an intro/outro phase; `/` redirects to `/rooms` when authenticated.
- There is no data-fetching library, no route-level code splitting, and no nested route tree. One top-level `ChatRoomApp` component owns the rooms/people/discover tabs, the selected room, the chat pane, dialogs, calls and notifications.

### Authentication and sessions
- `auth/tokenStore.ts` persists `access_token`, `refresh_token` and a serialized `user` in `localStorage` (remember me) or `sessionStorage`, with a module-level listener set and a `storage` event listener for cross-tab sync.
- `auth/session.ts` holds the Axios base URL, decodes JWT `exp` for timing, refreshes access tokens with a single in-flight promise plus a Web Lock (`chatroom-token-refresh`) across tabs, and clears storage on 400/401/403 refresh failure.
- `context/AuthContext.tsx` hydrates `user`/`accessToken` from the store, validates the session with `GET /auth/profile`, schedules refresh ~90 seconds before expiry and on visibility change, exposes `login`, `logout`, `clearSession`, `logoutError` and `sessionExpired`. Logout calls `POST /auth/logout` with the refresh token, then clears both storages.
- `api/api.ts` is a single Axios instance with a request interceptor attaching `Authorization: Bearer …` and a response interceptor that retries one time after refresh. Auth endpoints in `NO_REFRESH` are not retried.
- WebSocket authentication uses short-lived tickets: `api/wsTicket.ts` calls `POST /ws/ticket`, and both `UserRealtimeContext` (user socket) and `Conversation` (room socket) open `WebSocket` URLs with `?ticket=…`. Reauth sends a `reauth` frame containing a new ticket.

### API and feature code
- `api/api.ts` (instance/refresh), `api/auth.ts` (auth endpoints), `api/chat.ts` (rooms, messages, profile, settings, notifications, requests, blocks, reports), `api/calls.ts` (call lifecycle/tokens), `api/files.ts` (init/resume/complete/upload/download/avatar URLs, client image/video compression, SHA-256 worker), `api/errors.ts` (normalized API errors), `api/wsTicket.ts`.
- `types/` contains DTO boundaries (`auth`, `chat`, `files`, `uploads`, `calls`, `ws`) plus `index.ts` re-exports and `TYPE_NOTES.md`.
- `context/UserRealtimeContext.tsx` maintains the per-user socket, ticket refresh/reauth, reconnect backoff, ping interval, and a bounded frame ring buffer.
- `proto/ChatRoomApp.tsx` (~2,900 lines) is the application shell: tabs, room list/detail, messaging composer hand-off, profile/settings/room dialogs, notifications, calls/LiveKit, toasts, and local UI preferences.
- `proto/Conversation.tsx` (~3,000 lines) is the room conversation: history pagination, WebSocket frames, reactions, replies, translations, text-to-speech, attachments/voice notes, recording, emoji picker, uploads/compression/resume hooks, and media preview/download.
- `proto/AuthScreen.tsx` is the full auth flow (login, signup link, complete signup, forgot/reset, link validation).
- Shared-ish UI in `proto/`: `Avatar` (presigned avatar resolution/cache), `Brand`, `AiMessage` (react-markdown), `AddMembersDialog`, `RoomSettings`, `UserProfile`, `CallGrid` (LiveKit tiles/stage), `RevealOverlay`, `assistantIdentity`.
- `theme/ThemeContext.tsx` stores a light/dark choice in two legacy localStorage keys; `hooks/useCountdown.ts`; `utils/emoji.ts` and `utils/time.ts`; `workers/hash.worker.ts`.
- E2E scripts (`frontend/e2e_*.js`) are standalone Puppeteer-core scripts against localhost:3000/5086. They are not npm scripts and `puppeteer-core` is not declared.

### Build, tests and environment
- `package.json` scripts: `start`, `build`, `typecheck` (`tsc --noEmit`), `lint` (`eslint src --ext .js,.jsx,.ts,.tsx`). There is no `test` script; tests run through CRA's Jest.
- TypeScript 5.9.3, strict, `noEmit`, `isolatedModules`, jsx react-jsx, target es5. ESLint 8.57 with `@typescript-eslint` 5.62 recommended plus `no-explicit-any: error`.
- `public/` contains `index.html`, logo, emoji data and local Noto emoji fonts. `index.html` preconnects/loads Google Fonts and sets `referrer` meta to `no-referrer`; it has no CSP or other security headers.
- `build/` exists locally and is gitignored. It contains bundles and `.map` files (largest `main.*.js.map` ≈ 5.6 MB). It is not tracked by Git and the ASP.NET backend does not serve static files.
- Environment: only `.env.production.example` (API/WS URLs) is tracked. No `.env` file is tracked. Build embeds only `REACT_APP_API_URL` and `REACT_APP_WS_URL`.

### Tests
- `src/context/UserRealtimeContext.test.tsx` — socket auth, refresh/reauth, ticket backoff, logout during ticket issuance.
- `src/proto/assistantIdentity.test.ts` — assistant identity/presentation helpers.
- 11 tests, 2 suites, all passing at baseline. No E2E runner is configured.

---

## 2. Architectural weaknesses

1. **Two very large feature modules.** `ChatRoomApp.tsx` and `Conversation.tsx` are single-file monoliths (roughly 2,900 and 3,000 lines) combining state, effects, WebSocket lifecycle, uploads, media, calls, dialogs and presentational markup. This makes changes risky and slows navigation. Splitting them was deliberately not done in this phase because it would rewrite working behavior; the phase moves/owns modules instead.
2. **`src/proto` naming.** Everything lives under `proto`, including production code. The folder name communicates “prototype” and obscures ownership. It should be `app`, `features/*`, `shared/*`.
3. **Flat/broad API modules.** `api/chat.ts` mixes rooms, messages, profile, settings, notifications, message requests, blocks and reports. It is coherent as a chat boundary but could be split as the app grows; not split now to avoid churn.
4. **Types are centrally re-exported.** `types/index.ts` is a convenience barrel with several stale explanatory comments. It works, but it encourages cross-feature import of any type. A barrel is acceptable at this size; document the boundary rule.
5. **Mixed ownership of UI and logic.** `Avatar` owns a module-level presigned-URL cache; `ChatRoomApp` owns nested dialogs (`SettingsDialog`, `CreateRoomDialog`, `DiscoverDeck`) inside its body. Some “shared” components are chat-specific (`AddMembersDialog`, `RoomSettings`, `UserProfile`), while generic ones (`Avatar`, `Brand`, `AiMessage`) are colocated.
6. **No test script and weak test configuration.** Tests exist but `package.json` has no `test` script; the test file uses manual `any` declarations for Jest globals because `@types/jest` is not installed. ESLint currently fails on those `any`s.
7. **Stale documentation.** `types/TYPE_NOTES.md` references removed `RoomsPage.jsx`/old flow and claims a null `room_slug` guard is missing; current `ChatRoomApp.tsx` already guards `if (n.room_slug)` before opening a notification. `types/index.ts` has redundant comments.
8. **Build artifact and source maps.** A local `build/` with source maps exists even though it is gitignored. It is not the deployment source of truth, but it demonstrates that production builds currently emit maps.
9. **E2E operational gaps.** E2E scripts require an undeclared `puppeteer-core` and a fixed test password; they are not wired to npm and are not run by verification. They are operational tooling, not dead application code.
10. **Duplicate theme keys.** `ThemeContext` reads/writes both `fh-theme` and `chatroom_theme`, duplicating persisted state. Low priority; behavior preserved if consolidated carefully.

---

## 3. Security findings

Severity reflects frontend-only exploitability and whether a backend/infrastructure change is required. “Fixed” means changed in this phase; “Documented” means out of frontend scope or an accepted limitation.

| ID | Severity | Finding | Evidence | Impact | Remediation |
|----|----------|---------|----------|--------|-------------|
| S1 | Medium (fixed) | One-time sign-up/reset link token remains in the URL hash after a successful password reset. | `AuthScreen.tsx` reset success (around lines 268–273) does not clear `location.hash`; sign-up success navigates with `replace` to `/rooms`. | Token can remain in browser history, address-bar restoration, extensions or screenshots. Backend one-time/expiring links limit replay, but the token need not stay exposed. | Strip the hash after successful reset (and sign-up completion) with `history.replaceState`. |
| S2 | Low (fixed) | `innerHTML` sink fed by serializing live composer DOM (`el.outerHTML`). | `Conversation.tsx:1523-1525` sets `holder.innerHTML = spec.html`; specs are built from `el.outerHTML` at `:1787`. | Current content is React-escaped DOM, so this is not directly attacker-controlled HTML. It is an unsafe sink: any future composer widget/raw HTML would be re-parsed and could execute. | Replace the HTML round-trip with `cloneNode(true)` of the source element; keep text specs as `textContent`. |
| S3 | Low (fixed) | Object URL lifecycle gaps. | `Conversation.tsx:787` creates a blob URL for fetched media but has no revocation; `:1040` revokes preview URLs only when the room slug changes, not on unmount; `ChatRoomApp.tsx` `SettingsDialog` keeps `avatarPreview` with no unmount cleanup (`:2593`, `:2686`). | Blob media/avatar previews can remain referenced until page unload; memory retention of local file content. | Revoke blob URLs on replace/unmount; revoke preview maps on unmount; add effect cleanup for settings avatar preview. |
| S4 | Low (fixed) | Presigned avatar URL cache persists after logout/account switch. | `Avatar.tsx` module-level `avatarUrlCache`/`avatarInflight` (`:21-32`, `:64-80`); no invalidation on logout. | Temporary signed avatar URLs remain in memory after logout or account switch. | Export/cache module and clear it when the authenticated user id changes or becomes null in `AuthContext`. |
| S5 | Low (fixed) | Production console logging of WebSocket parse errors. | `UserRealtimeContext.tsx:278` `console.error('Could not decode user WebSocket frame.', error)`. | Logs untrusted frame details and error objects in production; current path does not include credentials, but it is unnecessary noise. | Gate the log to non-production builds. |
| S6 | Medium (documented) | Access/refresh tokens persisted in browser storage. | `tokenStore.ts:15-81`; remember-me uses `localStorage`, otherwise `sessionStorage`. | Any XSS can read tokens and act as the user until expiry/rotation. Frontend-only mitigation would require a protocol/session change (httpOnly cookies/BFF), which this phase forbids. | Document as accepted frontend risk; recommend backend httpOnly Secure cookies + CSRF or a BFF, and a strict CSP/Trusted Types strategy. Keep rotation/short access tokens. |
| S7 | Medium (documented) | Logout is best-effort server revocation. | `AuthContext.tsx:128-148` calls `/auth/logout` and clears locally even on non-401 failure, showing a warning. | If the logout call fails, the server refresh token remains valid until expiry while the client loses its copy. A stolen refresh token elsewhere is not revoked by this client action. | Backend/infra: client-side queued/retry logout or explicit offline logout semantics; document residual risk. The backend already implements refresh rotation/family revocation. |
| S8 | Low/Info (documented, compliant) | WebSocket tickets are passed in the query string. | `UserRealtimeContext.tsx:234-237`, `Conversation.tsx:1113` use `?ticket=…`; tickets are not long-lived JWTs. | Tickets are short-lived (backend 30s), bound and single-use; they may appear in proxy/server logs. This satisfies the requirement that long-lived JWTs not be sent via WebSocket query parameters. | No frontend change. If the backend can support it, prefer a subprotocol/first-auth-frame ticket to reduce log exposure; backend change required. |
| S9 | Medium (documented) | ffmpeg core is fetched at runtime from jsDelivr. | `api/files.ts:81,96-115` loads `@ffmpeg/core` ESM/WASM/worker from `cdn.jsdelivr.net/npm/@ffmpeg/core@0.12.6`. | The fetched JS/WASM runs in the app origin and could access tokens/storage if the CDN or package version is compromised. Pinned version, no SRI/self-host. | Recommended: self-host the ffmpeg core/assets under the app origin (or install/copy `@ffmpeg/core` and serve it) and remove the third-party runtime fetch. Not changed here to avoid altering video-compression behavior/build outputs; document as a follow-up. |
| S10 | Medium if build published (fixed) | Production build emits source maps. | `frontend/build/static/js/*.map` exist, including a ~5.6 MB `main.*.map`; the JS does not currently reference them, but the map files are present and guessable. `build/` is gitignored and the backend does not serve static files. | If the build folder is deployed/served, source code and comments can be recovered. | Disable maps for production builds (`GENERATE_SOURCEMAP=false`); keep maps private/uploaded to an error tracker if needed. Rebuilt artifact verified. |
| S11 | Informational (documented) | No CSP or security headers in the frontend; backend does not set them. | `public/index.html` has no CSP/permissions policy; backend `Program.cs` middleware has no security-header middleware. | Increases impact of XSS/injection and enables clickjacking/MIME sniffing if other headers are absent. `referrer` meta is already `no-referrer`. | Recommend CSP report-only then enforce (needs account for Google Fonts, inline style attributes, blob/media, WebRTC/WSS), HSTS, `X-Content-Type-Options: nosniff`, `frame-ancestors`/`X-Frame-Options`, `Permissions-Policy`. This is largely server/infrastructure; do not add a blind header policy. |
| S12 | Informational | No production secrets found in tracked frontend/backend configuration. | `.env.production.example` has URL placeholders; `appsettings.json` has empty `SigningKey`/`ConnectionStrings`/`Groq.ApiKey`; build embeds only API/WS URLs; git-tracked scan found no private keys/AWS keys/DB URLs with credentials. | Low. | Continue secret scanning in CI; keep user-secrets/environment for real values. |
| S13 | Low/Info (test fixture) | E2E scripts use a fixed test password and an undeclared `puppeteer-core`; they inject tokens into `localStorage`. | `e2e_*.js` use one fixed password for newly registered accounts and `loginKnown` for seeded users; `require('puppeteer-core')` is not in `package.json`. | Test-only credential, not a production secret. Scripts cannot run without the undeclared package; they are not part of `npm test`. | Keep as operational tooling or move to a declared dev dependency/script; generate/randomize test passwords or read them from env; do not use real user credentials. Not changed to avoid breaking existing E2E workflows. |
| S14 | Informational | Interrupted-upload persistence is documented but not implemented. | `types/uploads.ts`/comments describe `chatroom:uploads:{userId}:{roomId}`; no storage write/read exists, and `uploadFile` has no caller passing `resumeSession`. | No current leak because no session is persisted; the contract/comments are misleading. | Either implement resume persistence with logout cleanup or remove the misleading contract. Out of scope for this phase; document. |
| S15 | Low (fixed) | Unused `accessToken` in `Conversation` and lint `any` in the realtime test. | `Conversation.tsx:955` destructures `accessToken` but does not use it; `UserRealtimeContext.test.tsx` declares Jest globals/`any`. | Build warning and lint failure; test typing is weak. | Remove the unused prop/import; add proper Jest typings or a narrow declaration; keep lint clean. |
| S16 | Low (accepted) | Debug/replay affordances exist in production. | `RevealOverlay` reacts to `?cap` and plays a 7.4s intro; `ChatRoomApp` persists `fh-col`. | Not a credential leak; `?cap` only changes animation/replay. | Leave for product/design review; no security action. |
| S17 | Informational | Third-party Google Fonts request. | `public/index.html` preconnects/loads Bricolage Grotesque and Figtree from fonts.googleapis.com/gstatic. | Privacy/availability dependency; not a secret. | Self-host fonts if a privacy/offline requirement exists; otherwise document. |

### What was checked and found clean
- No `dangerouslySetInnerHTML` or `innerHTML` other than the S2 sink; no `document.write`, `eval`, or `new Function`.
- Messages render as text or through `react-markdown` v10 + `remark-gfm`; raw HTML is not enabled, links get `rel="noopener noreferrer"` and react-markdown’s default URL transform applies. User/profile/room content is React-escaped when not markdown.
- Both WebSockets use short-lived tickets, not long-lived JWTs; reauth sends a ticket in a frame, not a JWT query parameter. Tickets are not persisted.
- Upload parts use presigned URLs directly to storage; presigned URLs are held in memory, not logged or persisted. Download URLs are fetched/opened with temporary credentials and are refreshed on media error. `window.open` uses `noopener`; the document has `no-referrer`.
- Logout clears both storage backends, the user object and tokens; `setSession` removes the other backend’s keys; account switches replace the session.
- No localStorage/sessionStorage/IndexedDB usage beyond tokens, theme and a collapsed-panel preference. There is no IndexedDB use.
- Build output embeds only `REACT_APP_API_URL`/`REACT_APP_WS_URL`; no secrets in the inspected bundle. Source maps are the main build-output exposure.

---

## 4. Unnecessary/duplicated files, dependencies and build concerns

### Dependencies
- `lucide-react` is declared but has no imports in `src/`; remove.
- `cross-env` is a devDependency but is not used by any script or source; remove.
- `axios` 1.16.1 is flagged by npm audit (range 1.0.0–1.19.0). Upgrade to 1.22.0 (latest) within the 1.x line.
- `react-router-dom` 6.30.4 is within the audited vulnerable range; 6.30.6 is the latest 6.x and should be used instead of a major v7 migration.
- `@ffmpeg/ffmpeg`, `@ffmpeg/util`, `hash-wasm`, `emoji-picker-element`, `react-markdown`, `remark-gfm`, `livekit-client`, `@livekit/components-react`, `axios` and `react-router-dom` are actually used (static or dynamic imports). Do not remove them.
- `react-scripts` 5.0.1 is deprecated and carries many vulnerable dev/build transitive dependencies. `npm audit fix --force` is not acceptable: it proposes `react-scripts@0.0.0`. Keep CRA for this phase and plan a build-tooling migration separately.

### Audit result (baseline)
`npm audit` and `npm audit --omit=dev`: **60 vulnerabilities — 9 low, 15 moderate, 32 high, 4 critical**. The large majority are transitive dev/build dependencies of CRA 5/Jest 27/webpack-dev-server/svgo/postcss/jsdom, plus the direct `axios` and `react-router-dom` advisories. The production runtime bundle does not include the Jest/webpack-dev-server tree, but the build toolchain is exposed to CI/supply-chain risk. After the axios/router upgrades and removal of unused packages, re-run and classify the remainder; do not force-fix CRA.

### Files/build
- `frontend/build/` is a generated, gitignored artifact containing source maps. It is not tracked and not served by the backend. Rebuild after changes with maps disabled.
- `frontend/.env.production.example` is a safe template. No real `.env` is tracked.
- `types/TYPE_NOTES.md` is stale (removed `RoomsPage.jsx`, claims an unfixed null guard that exists in `ChatRoomApp.tsx`). Update.
- `types/index.ts` has redundant comments. Clean.
- `e2e_*.js` are operational, tracked, and not imported by the app. Keep them; document the missing `puppeteer-core` and test-password handling.

---

## 5. Recommended target architecture

See `FRONTEND_ARCHITECTURE.md` for the full tree and migration plan. In summary:

```
src/
  app/                 App.tsx, RevealOverlay.tsx, entry wiring
  auth/                AuthContext.tsx, session.ts, tokenStore.ts
  features/
    auth/              AuthScreen.tsx
    calls/             CallGrid.tsx
    chat/              ChatRoomApp.tsx, Conversation.tsx,
                       AddMembersDialog.tsx + css, RoomSettings.tsx + css,
                       UserProfile.tsx + css
  realtime/            UserRealtimeContext.tsx, wsTicket.ts
  shared/
    ui/                Avatar.tsx, Brand.tsx, AiMessage.tsx
    lib/               assistantIdentity.ts, emoji.ts, time.ts
  api/                 api.ts, auth.ts, chat.ts, calls.ts, errors.ts,
                       files.ts, avatarUrls.ts (new)
  types/               auth, calls, chat, files, uploads, ws, index, TYPE_NOTES
  theme/               ThemeContext.tsx
  hooks/               useCountdown.ts
  workers/             hash.worker.ts
  index.tsx, index.css
```

Rules: no logic rewrites during moves; feature folders own their dialogs/components; `api/` and `types/` remain cross-feature boundaries; shared UI only for genuinely reusable pieces; explicit types, no `any`; preserve routes, behavior, realtime, files and calls.

---

## 6. Potentially breaking changes / migration risks

- Path moves require every relative import and test import to be updated; TypeScript will catch missed imports. No public URL/route changes.
- Production source-map disabling changes stack-trace quality in error reports (maps are no longer served). If an error tracker needs maps, upload them privately instead.
- Dependency upgrades (axios 1.22.0, react-router-dom 6.30.6) and removal of unused packages require reinstall/lockfile updates; run typecheck/tests/build. Router 6.30.6 is patch-level within the major; axios is 1.x.
- The `innerHTML` → clone change must preserve animation geometry/height for upload chips and text fly-bubbles; visual check is required.
- Object URL cleanups should not revoke a URL that is still in use; the cleanup is tied to state changes/unmount and must be verified with media playback/downloads.
- Avatar cache clearing on user-id change should not cause an infinite refetch loop; it runs only when the user identity changes/null.
- Removing `lucide-react`/`cross-env` is safe only after confirming no dynamic/reference use (done: no imports/scripts).
- E2E scripts are not changed; they remain dependent on an external `puppeteer-core` and the fixed test password.

---

## 7. Baseline verification results (before changes)

- `npm run typecheck` — pass (no output/errors).
- `npm run lint` — **fail**: 6 errors (`no-explicit-any` in `UserRealtimeContext.test.tsx`) and 2 warnings (`no-unused-vars` for `_url` and `accessToken`).
- Frontend unit tests — **pass**: 2 suites, 11 tests.
- `npm run build` — succeeds with warnings (unused `accessToken`; CRA “critical dependency” expression warnings from dynamic ffmpeg imports; browserslist data 7 months old).
- `npm audit` / `--omit=dev` — 60 vulnerabilities as described above.
- Secret scan of tracked files — no production private keys, AWS keys, credentialed DB URLs or populated secret values found; empty config placeholders and test-only E2E fixtures noted.
- Production build inspection — only `REACT_APP_API_URL`/`REACT_APP_WS_URL` embedded; source maps present; `build/` untracked and not served by the backend.

---

## 8. Post-change verification (this pass)

### Applied fixes
- Replaced the `innerHTML` fly-animation parse with `cloneNode(true)` snapshots (`Conversation.tsx`); text fly-bubbles still use `textContent`.
- Added blob URL lifecycle cleanup in `FileAttachment` (revoke on replace/unmount) and preview URL cleanup on room change/unmount (`Conversation.tsx`).
- Added SettingsDialog avatar preview cleanup on pick/remove/open/close/unmount (`ChatRoomApp.tsx`).
- Extracted the avatar presigned URL cache into `api/avatarUrls.ts` with generation-based invalidation and call `clearAvatarUrlCache()` when the auth user id changes or becomes null (`AuthContext.tsx`, `Avatar.tsx`).
- Stripped the URL hash after a successful password reset (`AuthScreen.tsx`).
- Fixed lint/test typing: removed manual `any` Jest declarations in favor of `@jest/globals` plus a local `SpyLike` type; removed unused `_url`/`accessToken`; added a `test` script.
- Disabled production source maps via `GENERATE_SOURCEMAP=false` (build script uses `cross-env`); gated WebSocket decode logging to non-production (`UserRealtimeContext.tsx`).
- Updated `types/TYPE_NOTES.md` (removed stale `RoomsPage.jsx`/Django claims, documented the existing null guard and ASP.NET Core timestamp format) and removed redundant `types/index.ts` comments.

### Verification
- `npm run typecheck` — pass.
- `npm run lint` — pass, 0 errors / 0 warnings.
- `npm test` — 2 suites / 11 tests pass.
- `npm run build` — pass with the expected ffmpeg dynamic-import warnings; no source maps emitted and no `sourceMappingURL`; `main.e2f0495c.js` 359.13 kB gzip, CSS 61.97 kB.
- `npm audit --omit=dev` — 60 vulnerabilities (9 low, 15 moderate, 32 high, 4 critical), unchanged from baseline because no dependency upgrades were applied. Full `npm audit` including dev dependencies is 62 (9 low, 14 moderate, 35 high, 4 critical). Direct axios/router advisories remain; see residual.
- Secret scan of tracked files — no real secrets. Matches are documentation placeholders (`YOUR_PW`, `YOUR_PASSWORD`, `<pw>`), backend password-hashing assignments, and `forgotPassword`/`resetPassword` identifiers.
- `git diff --check` — no whitespace errors. `build/` is gitignored; no commit/push.

### Residual / not done in this pass
- E2E scripts were not run: `puppeteer-core` is not declared and the scripts use a fixed test password; UI automation is also out of the standing constraints. Backend/API behavior is covered by the existing backend test suite, not re-run here.
- Dependency upgrades (axios 1.16.1→1.22.0, react-router-dom 6.30.4→6.30.6) and removal of unused `lucide-react` were not applied; they are low-risk recommendations requiring dependency/lockfile changes and approval. `cross-env` is retained because the build script now uses it for source maps.
- Full `src/proto` → feature-oriented relocation was not executed; `FRONTEND_ARCHITECTURE.md` defines the target tree, import map, rules and gates. Relocation is a separate large, behavior-sensitive phase.
- Backend security headers/CORS/Swagger/transport hardening remain backend/infra work (no backend changes allowed).
- Interrupted-upload persistence remains unimplemented; the misleading `types/uploads.ts`/docs contract should be resolved in a follow-up (implement with logout cleanup or remove the contract).