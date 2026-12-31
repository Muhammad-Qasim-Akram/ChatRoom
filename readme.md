# ChatRoom

### Real-time messaging, rooms, calls and files — built from the socket up.

ChatRoom is a full-stack real-time chat application. Accounts sign up with
email verification, then join public rooms, private rooms and direct
conversations; messages, reactions, read receipts, presence and calls arrive
live over WebSockets with no page reloads. The frontend is a React +
TypeScript single-page app; the backend is ASP.NET Core (.NET 10) with
EF Core over PostgreSQL, S3-compatible file storage, and LiveKit for calls.

> History: the project originally ran on Django + Channels. The backend has
> been migrated to ASP.NET Core while keeping the existing PostgreSQL schema
> (snake_case tables/JSON), so older data remains valid. Older planning
> documents (`MIGRATION_PLAN.md`, `REDESIGN_PLAN.md`, …) are kept in the repo
> root for reference.

---

## Table of contents

1. [Features](#features)
2. [Tech stack](#tech-stack)
3. [Architecture](#architecture)
4. [Repository layout](#repository-layout)
5. [Prerequisites](#prerequisites)
6. [Configuration](#configuration)
7. [Run locally](#run-locally)
8. [API reference](#api-reference)
9. [WebSocket protocol](#websocket-protocol)
10. [Database](#database)
11. [Security model](#security-model)
12. [Calls, files and usage limits](#calls-files-and-usage-limits)
13. [Testing and verification](#testing-and-verification)
14. [Scripts quick reference](#scripts-quick-reference)
15. [Troubleshooting](#troubleshooting)

---

## Features

### Accounts and security

- Email-based signup flow (`signup/start` → emailed link token → validate →
  complete) with username/email uniqueness checks and a live
  username-availability endpoint.
- Email verification is required before login (`403 email_not_verified`).
- Password reset via emailed link (30-minute, single-purpose hashed tokens),
  password change, and self-service session management (list sessions,
  revoke one session, logout, logout-all).
- JWT access tokens (15 minutes by default) with rotating refresh tokens
  (7 days by default), refresh-reuse detection, and a server-side token
  version so password changes invalidate outstanding tokens.
- Per-endpoint rate limiting (login, signup, password reset, room joins,
  reactions, message bursts, …). See
  `backend-aspnet/docs/verification/api-contract.md`.

### Chat

- Real-time messages over authenticated WebSockets, with REST history
  pagination when scrolling back.
- Sender-only message deletion (idempotent, ref-counted for shared files),
  broadcast live to the room.
- Emoji reactions (`👍 ❤️ 😂 😮 😢 🔥`), toggled live; sensible limits are
  enforced server-side.
- Read receipts: a `Seen` indicator (no ticks) appears on your latest own
  message once another member who has receipts enabled has read it, and only
  if your own receipt setting allows it.
- Message grouping by sender + day separators (`Today`, `Yesterday`, date),
  long-press selection mode with reaction/copy actions, and an emoji-only
  large-text bubble style.
- Grapheme-cluster-aware length limits (emoji like `👨‍👩‍👧‍👦` count as one):
  messages 4000, first DM request 300, report details 500 by default.
- Self-hosted emoji picker (no third-party CDN at runtime) and self-hosted
  Noto Color Emoji subsets for consistent rendering across platforms.

### Rooms and discovery

- Public and private rooms with create/edit/delete, join/leave, member list
  with roles (owner/admin/member), mute, and a per-room member cap
  (500 by default).
- Room discovery deck: swipe-style browsing of public rooms with preview,
  join/leave and search-users to start direct conversations.
- Direct messages go through **message requests**: a first message to someone
  you have no shared room with creates a request (capped per day, with
  decline cooldowns and expiry) that the other user accepts or declines.
- Online presence per room, unread counts, and a notifications feed with
  read/clear actions.

### Calls (LiveKit)

- 1:1 and group voice/video calls in direct and private rooms with ringing,
  answer/decline, mute, camera toggle, screen share, and end-for-all.
- Calls are disabled in public rooms (`403`).
- Monthly usage caps (per-user and global participant-minutes, configurable
  in backend options) protect provider quotas; new calls are blocked once a
  cap is reached.
- Microphone/camera require `localhost` or HTTPS.

### Files and media

- Attachments with image/video previews, download and save-as actions.
- Client-side optional compression before upload (images via canvas, video
  via ffmpeg.wasm loaded on demand; the original is kept if compression
  fails or does not shrink the file).
- Resumable multipart uploads for large files (≥512 KB): SHA-256 hashed in a
  Web Worker, 8 MB parts uploaded in parallel straight to S3-compatible
  storage with per-part retries, then completed server-side. Sessions expire
  after 24 hours and are cleaned up by a background service.
- Server-side content sniffing (magic bytes, head + tail) so stored files get
  correct MIME types — including distinguishing WebM video from audio and
  MP4-family brands — and deduplication by hash with MIME healing.
- Avatars are served through short-lived presigned URLs (5-minute TTL,
  cached client-side).

### Voice notes

- In-app recording with a live waveform, timer and cancel/send controls.
- Playback with waveform seek (±5 s, Home/End, Space), 1×/1.5×/2× speed,
  elapsed/remaining time, and server-recorded waveform metadata when
  available. Max duration 5 minutes.
- Streaming download with progress ring for large voice notes.

### Privacy, moderation and settings

- Block/unblock users (person-targeted) and report users
  (`spam | harassment | impersonation | other`, details ≤500 graphemes).
- Settings: profile (display name, bio, avatar), theme (system/light/dark),
  read receipts on/off, auto-download media on/off (synced to the backend,
  default on), sound/notification preferences, and account security
  (password change, active sessions).

### Interface

- Desktop three-pane layout (rooms list / conversation / members) with a
  collapsible room rail and collapsible members pane.
- Mobile layout with bottom navigation (Rooms, Discover, Chat, Members),
  swipeable discovery deck, safe-area insets and 16 px inputs (no iOS focus
  zoom).
- Light/dark themes driven by CSS variables with WCAG-AA text contrast;
  exact chat bubble colour tokens for incoming/outgoing bubbles.

---

## Tech stack

| Area | Technology |
|---|---|
| Frontend | React 18, TypeScript 5.9, react-router-dom 7, Axios, Vite 6 |
| Frontend media | `@ffmpeg/ffmpeg` + `@ffmpeg/util` (on-demand video compression), `hash-wasm` (upload hashing), `emoji-picker-element` (self-hosted data) |
| Calls | LiveKit (`livekit-client`, `@livekit/components-react`) |
| Backend | ASP.NET Core on .NET 10, EF Core, Swagger/OpenAPI (Development only) |
| Database | PostgreSQL (database `chatapp_db`), snake_case schema/JSON |
| Realtime | ASP.NET Core WebSockets (`/ws/chat/{slug}`, `/ws/user`) |
| File storage | S3-compatible object storage (Backblaze B2 / Cloudflare R2 / MinIO locally) |
| Email | SMTP (Brevo relay) when configured; console fallback for local dev |
| Local services | Docker Compose provides MinIO only; PostgreSQL runs on the host |

Default local ports: frontend `http://localhost:3000`, backend
`http://localhost:5086`, LiveKit dev server `http://127.0.0.1:7880`,
MinIO API `9000` / console `9001`.

---

## Architecture

```
Browser (React SPA, :3000)
   │  REST (Axios, JWT)              WebSocket (per-room + per-user)
   ▼                                 ▼
ASP.NET Core API (:5086)
   ├─ Auth ─────── JWT rotation, token version, email link tokens
   ├─ Chat ─────── rooms, messages, reactions, presence, read pointers
   ├─ Requests ─── blocks, reports, DM requests, notifications
   ├─ Files ────── multipart/resumable uploads, presigned URLs, dedup
   ├─ Calls ────── LiveKit tokens + webhooks, usage caps
   └─ Realtime ─── WebSocket fan-out, ping/pong, auth_expiring refresh
        │
        ├─ PostgreSQL        (users, rooms, messages, settings, …)
        ├─ S3-compatible     (file blobs, avatars)
        └─ LiveKit server    (media transport for calls)
```

Request pipeline (in order): forwarded headers → exception handling →
Swagger (Development) → CORS → rate limiter → WebSockets → authentication →
token-version check → authorization → controllers. EF Core migrations are
applied through the deliberate deployment workflow, never by API startup.

**Sending a message:** the client sends a frame over the room WebSocket; the
server validates (membership, grapheme length, burst/minute limits),
persists the message and any notifications, then broadcasts the canonical
message DTO to the room. Clients also load history over REST
(`GET /api/chat/rooms/{slug}/messages`) and reconcile by message id.

---

## Repository layout

```
ChatRoom/
├── readme.md                  # this file
├── docker-compose.yml         # local MinIO (S3-compatible storage)
├── frontend/                  # React + TypeScript SPA (Vite)
│   ├── public/                # index.html, self-hosted emoji data + fonts
│   └── src/
│       ├── api/               # REST clients (auth, chat, files, calls)
│       ├── auth/              # token store + session/refresh helpers
│       ├── context/           # user realtime (WebSocket) context
│       ├── proto/             # main UI: ChatRoomApp, Conversation,
│       │                      #        AuthScreen, Settings, CallGrid, Avatar
│       ├── types/             # shared DTO / view-model types
│       └── utils/             # emoji grapheme utilities, …
├── backend-aspnet/
│   ├── src/ChatRoom.Api/      # ASP.NET Core API (controllers, services,
│   │                          #   realtime, storage, data/EF Core, migrations)
│   ├── tests/ChatRoom.Tests/  # backend tests
│   └── docs/verification/     # API contract verification notes
├── *.md                       # historical migration/design plan documents
└── .kilo/                     # Kilo agent/command configuration
```

---

## Prerequisites

- .NET 10 SDK
- Node.js 22+ (LTS) and npm
- PostgreSQL (local instance; database `chatapp_db`)
- Docker (optional, for local MinIO file storage)
- A LiveKit server for calls (local dev server or LiveKit Cloud)
- Optional: an SMTP account (e.g. Brevo) for real email; without it, emails
  are logged to the backend console in local development

---

## Configuration

### Backend secrets (never commit these)

Provide secrets through .NET user-secrets locally, or environment variables
(`Section__Key`) in deployed environments:

| Key | Purpose |
|---|---|
| `ConnectionStrings:Default` | PostgreSQL connection string |
| `Jwt:SigningKey` | JWT signing secret |
| `Storage:ServiceUrl` (or `Storage:Endpoint`), `Storage:AccessKey`, `Storage:SecretKey` | S3-compatible storage (B2/R2/MinIO). Startup fails with a clear message if storage is required but unconfigured; see `docker-compose.yml` |
| `LiveKit:Url`, `LiveKit:ApiKey`, `LiveKit:ApiSecret` | Call media server + credentials |
| `Email:Host`, `Email:User`, `Email:Password`, `Email:From` | SMTP (Brevo: `smtp-relay.brevo.com:587` with SSL). All four must be set together — a partial set fails startup naming the missing keys; none set = console fallback |

Local user-secrets example (values are yours to fill in):

```powershell
dotnet user-secrets init --project backend-aspnet/src/ChatRoom.Api/ChatRoom.Api.csproj
dotnet user-secrets set "ConnectionStrings:Default" "Host=localhost;Port=5432;Database=chatapp_db;Username=...;Password=..." --project backend-aspnet/src/ChatRoom.Api/ChatRoom.Api.csproj
dotnet user-secrets set "Jwt:SigningKey" "<long random secret>" --project backend-aspnet/src/ChatRoom.Api/ChatRoom.Api.csproj
dotnet user-secrets set "Storage:ServiceUrl" "http://127.0.0.1:9000" --project backend-aspnet/src/ChatRoom.Api/ChatRoom.Api.csproj
dotnet user-secrets set "Storage:AccessKey" "..." --project backend-aspnet/src/ChatRoom.Api/ChatRoom.Api.csproj
dotnet user-secrets set "Storage:SecretKey" "..." --project backend-aspnet/src/ChatRoom.Api/ChatRoom.Api.csproj
dotnet user-secrets set "LiveKit:Url" "http://127.0.0.1:7880" --project backend-aspnet/src/ChatRoom.Api/ChatRoom.Api.csproj
dotnet user-secrets set "LiveKit:ApiKey" "..." --project backend-aspnet/src/ChatRoom.Api/ChatRoom.Api.csproj
dotnet user-secrets set "LiveKit:ApiSecret" "..." --project backend-aspnet/src/ChatRoom.Api/ChatRoom.Api.csproj
```

### Backend non-secret defaults (`appsettings.json`)

| Setting | Default |
|---|---|
| `Jwt:AccessMinutes` / `Jwt:RefreshDays` | 15 / 7 |
| `Messages:MaxLength` | 4000 grapheme clusters |
| `Messages:BurstPermitLimit` / `MinutePermitLimit` | 20 per 10 s / 120 per minute |
| `Reactions:Allowed` | `👍 ❤️ 😂 😮 😢 🔥` |
| `Rooms:MaxMembersPerRoom` | 500 |
| `Requests:MaxPerDay` / `DeclineCooldownDays` / `ExpiryDays` / `FirstMessageMaxLength` | 20 / 7 / 30 / 300 |
| `Reports:MaxPerDay` / `DetailsMaxLength` | 10 / 500 |
| `WebSockets:TicketTtlSeconds` | 30 |
| `WebSockets:AllowQueryToken` | `false`; set `true` only for a controlled legacy-client migration |
| Rate-limit policies (`Rooms:Join/Discover/MarkRead/Search/Profile`, …) | see `appsettings.json` |

### Frontend environment variables

| Variable | Default | Purpose |
|---|---|---|
| `REACT_APP_API_URL` | `http://localhost:5086/api` | REST base URL |
| `REACT_APP_WS_URL` | `ws://localhost:5086` | WebSocket base URL |

See `frontend/.env.production.example` for a production template.

---

## Run locally

### 1. Database

Create or select the local PostgreSQL database. The API no longer applies
schema migrations during startup; apply them explicitly before starting it:

```sql
CREATE DATABASE chatapp_db;
```

From `backend-aspnet/`, set the database connection for EF tools, restore the
local tool manifest, inspect migration state, then apply pending migrations:

```powershell
cd backend-aspnet
$env:ConnectionStrings__Default = "Host=localhost;Port=5432;Database=chatapp_db;Username=postgres;Password=YOUR_PASSWORD"
dotnet tool restore
dotnet dotnet-ef migrations list --project src/ChatRoom.Api --startup-project src/ChatRoom.Api
dotnet dotnet-ef migrations has-pending-model-changes --project src/ChatRoom.Api --startup-project src/ChatRoom.Api
dotnet dotnet-ef database update --project src/ChatRoom.Api --startup-project src/ChatRoom.Api
dotnet run --project src/ChatRoom.Api
```

Normal non-Testing startup reports pending migrations and refuses to proceed
until they are applied, then performs the idempotent Robot user/profile seed.
To run only that seed before starting API instances, use
`dotnet run --project src/ChatRoom.Api -- --seed-system`.

### 2. File storage (optional, local MinIO)

```powershell
docker compose up -d   # MinIO on :9000, console on :9001
```

Then create a bucket in the MinIO console and set the `Storage:*` secrets as
above. (Production deployments typically point `Storage:*` at Backblaze B2
or Cloudflare R2 instead.)

### 3. Backend

```powershell
$env:ASPNETCORE_URLS = "http://localhost:5086"
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --project backend-aspnet/src/ChatRoom.Api/ChatRoom.Api.csproj
```

Health/smoke check: `GET http://localhost:5086/api/auth/username-available?u=someone`
returns `200`. Swagger UI is available in Development.

### 4. Frontend

```powershell
cd frontend
npm install --legacy-peer-deps
npm start
```

Open `http://localhost:3000`, sign up (check the backend console for the
verification link if SMTP is not configured), verify your email, and log in.
After login you land on `/rooms`.

### 5. Calls (optional)

Run a local LiveKit server (dev mode) listening on `:7880`, and set the
`LiveKit:*` secrets. Two different browsers/accounts are the easiest way to
test a call locally.

---

## API reference

All JSON uses snake_case field names. Errors use a consistent shape with
machine-readable codes; the frontend surfaces them via a shared
`parseApiError` helper. Rate-limited endpoints return `429` with the
documented retry behaviour (see the verification doc).

### Auth — `/api/auth`

| Method | Endpoint | Description |
|---|---|---|
| POST | `/register` | Legacy direct registration |
| POST | `/signup/start` · `/signup/validate` · `/signup/complete` | Email-link signup flow |
| POST | `/login` | Log in (`403 email_not_verified` until verified) |
| POST | `/refresh` | Rotate refresh token (reuse detection) |
| POST | `/logout` · `/logout-all` | Revoke current / all sessions |
| GET | `/sessions` · DELETE `/sessions/{id:guid}` | List / revoke sessions |
| GET | `/profile` | Current user profile |
| GET | `/username-available?u=…` | Username availability (rate-limited) |
| POST | `/verify-email` · `/resend-verification` | Email verification |
| POST | `/forgot-password` · `/reset-password` · `/reset-password/validate` | Password reset flow |
| POST | `/change-password` | Change password (bumps token version) |

### Rooms and messages — `/api/chat/rooms`, `/api/chat/messages`

| Method | Endpoint | Description |
|---|---|---|
| GET | `/api/chat/rooms` | Rooms for the current user |
| GET | `/api/chat/rooms/preview` · `/discover` | Room preview / discovery feed |
| POST | `/api/chat/rooms` | Create room |
| GET | `/api/chat/rooms/{slug}` · PATCH · DELETE | Room detail / edit / delete |
| POST | `/api/chat/rooms/{slug}/join` · `/leave` | Join / leave |
| GET | `/api/chat/rooms/{slug}/members` | Members with roles |
| POST · DELETE | `/api/chat/rooms/{slug}/members[/ {username}]` | Add / remove member |
| GET | `/api/chat/rooms/{slug}/messages` | Paginated history |
| POST | `/api/chat/rooms/{slug}/read` (alias `/mark-read`) | Advance read pointer |
| POST · DELETE | `/api/chat/rooms/{slug}/mute` | Mute / unmute room notifications |
| GET | `/api/chat/rooms/search-users` · `/api/chat/users/search` | User search |
| DELETE | `/api/chat/messages/{id}` | Delete own message (idempotent) |
| POST | `/api/chat/messages/{messageId}/react` | Toggle a reaction |

### Files — `/api/files`

| Method | Endpoint | Description |
|---|---|---|
| POST | `/init` | Start upload (single or multipart session) |
| GET | `/{id}/parts` | List uploaded parts |
| POST | `/{id}/resume` | Resume an incomplete session (`410` if expired) |
| POST | `/{id}/complete` | Finalise upload (sniff + dedup) |
| POST | `/{id}/abort` | Abandon upload |
| POST | `/{id}/possession` | Claim an existing identical file |
| GET | `/{id}/download` · `/{id}/thumbnail` | Presigned download / thumbnail |
| GET | `/avatars/{fileId}` | Avatar file (short-lived presigned redirect) |

### Calls — `/api/calls`, `/api/rtc`

| Method | Endpoint | Description |
|---|---|---|
| POST | `/api/calls` | Create a call |
| POST | `/api/calls/{callId}/invite` · `/answer` · `/decline` · `/end` | Call signalling |
| POST | `/api/calls/{callId}/token` | LiveKit token for a participant |
| POST | `/api/calls/{callId}/participants/{userId}/mute` · `/remove` | Moderation |
| POST | `/api/calls/webhook` | LiveKit webhook |
| GET | `/api/rtc/config` | Public client config (server URL) |
| POST | `/api/rtc/connection-details` | LiveKit token + WS URL |

### Social, profile and settings

| Method | Endpoint | Description |
|---|---|---|
| GET · POST | `/api/chat/notifications` (+ `/{id}/read`, `/read`, `/clear`, `/unread-count`, DELETE `/{id}`) | Notification feed |
| GET | `/api/chat/presence` | Who is online |
| GET · POST · PUT · PATCH · DELETE | `/api/chat/profile/me`, `/api/chat/profile/{username}` | Profiles + avatar |
| GET · PUT | `/api/chat/settings` | User settings (theme-independent prefs, receipts, auto-download, …) |
| POST · DELETE · GET | `/api/chat/blocks[/{username}]` | Block / unblock / list |
| POST | `/api/chat/reports` | Report a user (`202 Accepted`) |
| GET · POST | `/api/chat/requests` (+ `/{id}/accept` · `/decline`, DELETE `/{id}`) | DM message requests |
| POST | `/api/ws/ticket` | Short-lived WebSocket ticket |

---

## WebSocket protocol

| Endpoint | Purpose |
|---|---|
| `ws://<host>/ws/chat/{slug}/?token=<access-token>` | Room chat |
| `ws://<host>/ws/user/?token=<access-token>&client_id=<id>` | Per-user events (calls, notifications, presence) |

Behaviour:

- The server sends `auth_expiring` 60 s before the access token expires and
  closes with code `4401` at expiry; clients refresh silently and reconnect.
- Clients send `{"type":"ping"}` every ~20 s; the server replies `pong`.
  Connections idle for ~70 s are reaped.
- Client → server: `message`, `reaction` (`message_id`, `emoji`), `ping`.
- Server → client: canonical message frames (including `avatar_url`),
  `reaction`, `message_deleted` (`message_id`), `messages_read`
  (`up_to_message_id`, filtered by receipt settings), `auth_expiring`,
  presence and call signalling frames.

---

## Database

EF Core models with snake_case table/column mapping over the existing
PostgreSQL schema (`chatapp_db`). Core areas:

- **Identity:** users, profiles/avatars, refresh-token sessions, token
  version, email-verification state.
- **Chat:** rooms, room members (role, last-read pointer, mute), messages
  (with attachment refs and sender avatar snapshots), reactions.
- **Files:** file records (hash, MIME, storage key, voice-note metadata),
  multipart upload sessions/parts.
- **Social:** notifications, message requests, blocks, reports.
- **Calls:** call records, participants, usage accounting.
- **Settings:** per-user settings (read receipts, auto-download media, …).

Migrations live in `backend-aspnet/src/ChatRoom.Api/Migrations` and are applied
with the deliberate EF command documented above, not by API startup.
See `backend-aspnet/docs/database-deployment.md` for SQL review, status checks,
production rollout order, and backward-compatible migration guidance.
Concurrency-sensitive paths (read pointers, counters, token rotation) are
covered by PostgreSQL concurrency tests — see below.

---

## Security model

- Access JWTs are short-lived; refresh tokens rotate on every use and reuse
  of an old refresh token is treated as theft (session family revoked).
- Password change/logout-all bump a per-user token version, invalidating
  outstanding access tokens.
- Email link tokens (verify/reset/signup) are stored hashed, single-purpose,
  and expire after 30 minutes.
- WebSocket clients request short-lived, single-use tickets over authenticated
  HTTPS. `WebSockets:AllowQueryToken` defaults to `false`, so JWTs in query
  strings are rejected. Set `WebSockets__AllowQueryToken=true` only as a
  temporary, controlled compatibility override while migrating a legacy client;
  return it to `false` after that client moves to tickets. Expired sockets
  reauthenticate with a fresh ticket.
- Uploads are content-sniffed server-side; downloads/avatars use presigned
  URLs with short TTLs. Secrets are provided via user-secrets/environment
  only — never commit them.
- Rate limiting is applied per endpoint class (auth attempts, joins,
  searches, message bursts, …) with documented `429` behaviour.

---

## Calls, files and usage limits

- **Calls** ring only while the callee's realtime connection is active (no
  push notifications). Calls are not end-to-end encrypted. Public-room calls
  are disabled. Monthly LiveKit participant-minute caps (per-user and
  global) are configurable backend options — verify your provider's current
  quota/pricing before relying on specific numbers.
- **Voice notes** are capped at 5 minutes (300 000 ms) server-side; waveform
  metadata is validated (≤64 points, values 0–255).
- **Uploads:** files ≥512 KB use resumable multipart sessions (8 MB parts);
  sessions expire after 24 hours. Message attachments are reference-counted
  so shared deduplicated files survive single-message deletion.
- **Known limitation:** files stored before the MIME-sniffing fix may keep an
  incorrect detected type until re-uploaded.

---

## Testing and verification

Frontend (from `frontend/`):

```powershell
npm run typecheck   # tsc --noEmit
npm run lint        # eslint
npm run test        # vitest
npm run build       # production build
```

Backend:

```powershell
dotnet test backend-aspnet/tests/ChatRoom.Tests/ChatRoom.Tests.csproj
```

`PostgresConcurrencyTests` require a PostgreSQL connection via the
`TestPostgres__ConnectionString` environment variable (from user-secrets);
without it they are skipped/fail with a clear message.

Useful references:

- `backend-aspnet/docs/verification/api-contract.md` — auth/rate-limit
  contract verification notes and captured examples.
- Smoke checks: `GET /` on `:3000` and
  `GET /api/auth/username-available?u=smoke` on `:5086` should return `200`.

---

## Scripts quick reference

| Task | Command |
|---|---|
| Frontend dev server | `cd frontend; npm start` (`:3000`) |
| Frontend typecheck / lint / test / build | `npm run typecheck` · `npm run lint` · `npm test` · `npm run build` |
| Backend API | `dotnet run --project backend-aspnet/src/ChatRoom.Api/ChatRoom.Api.csproj` (`:5086`) |
| Backend tests | `dotnet test backend-aspnet/tests/ChatRoom.Tests/ChatRoom.Tests.csproj` |
| Migration status / apply | `dotnet dotnet-ef migrations list` / `dotnet dotnet-ef database update` (from `backend-aspnet/`) |
| Review migration SQL | `dotnet dotnet-ef migrations script --idempotent --output migration-review.sql` (from `backend-aspnet/`) |
| Seed system records | `dotnet run --project src/ChatRoom.Api -- --seed-system` (from `backend-aspnet/`) |
| Local MinIO | `docker compose up -d` (`:9000` / console `:9001`) |
| New EF migration | `dotnet ef migrations add <Name> --project backend-aspnet/src/ChatRoom.Api/ChatRoom.Api.csproj` |

---

## Troubleshooting

- **Port already in use:** stop the process bound to `3000`/`5086`, or run the
  backend on another port with `ASPNETCORE_URLS` and point
  `REACT_APP_API_URL` / `REACT_APP_WS_URL` at it.
- **`Storage is not configured`** at startup: set `Storage:ServiceUrl`,
  `Storage:AccessKey`, `Storage:SecretKey` (user-secrets/env), or start
  MinIO with `docker compose up -d` and create a bucket.
- **Incomplete SMTP configuration:** `Email:Host/User/Password/From` must be
  set together (via user-secrets/env) or all left unset for the dev console
  fallback.
- **Login returns `email_not_verified`:** complete verification from the
  emailed link (or the backend console output in local dev) first.
- **Calls fail locally:** the LiveKit server must be reachable from the
  browser (`LiveKit:Url` is sent to clients), and mic/camera need
  `localhost`/HTTPS.
- **WebSocket disconnects every ~14 minutes:** expected when the 15-minute
  access token expires — the client refreshes on `auth_expiring`; check the
  browser console/network tab for refresh failures if it does not recover.
- **CORS errors in non-local deployments:** set the allowed frontend origins
  via the `Cors:Origins` configuration/env for your deployment.

---

<div align="center">

Built by **Muhammad Qasim Akram**

</div>
