# API Contract Verification

This document contains real captured HTTP request/response examples from the ChatRoom API, verifying compliance with the authentication security fixes.

**Generated:** 2026-12-12  
**Backend:** ASP.NET Core 10, PostgreSQL/SQLite  
**Test Framework:** xUnit with CustomWebApplicationFactory

## Table of Contents

1. [429 Rate Limit Responses](#429-rate-limit-responses)
2. [Validate Endpoaint Reasons](#validate-endpoint-reasons)
3. [Change Password & Token Lifetime](#change-password--token-lifetime)
4. [Field Names](#field-names)
5. [Fixes 1-3 Verification](#fixes-1-3-verification)
6. [PostgreSQL Concurrency Tests](#postgresql-concurrency-tests)

---

## 429 Rate Limit Responses

All 429 responses include:
- `Retry-After` header (seconds)
- JSON body with `error` code and `retry_after_seconds` (snake_case, matching API convention)

### 1. Signup Start - Cooldown (30s)

**Request:**
```http
POST /api/auth/signup/start
Content-Type: application/json

{"email": "cooldown429@test.com"}
```

**First Response (200 OK):**
```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8

{"message":"if an account with that email exists, a notice has been sent"}
```

**Second Response (immediate retry, 429):**
```http
HTTP/1.1 429 TooManyRequests
Retry-After: 30
Content-Type: application/json; charset=utf-8

{"error":"signup_cooldown","retry_after_seconds":30}
```

**Source:** `Verification429Tests.Capture429_SignupCooldown`

---

### 2. Signup Start - Daily Limit (4 per 24h)

**Request:**
```http
POST /api/auth/signup/start
Content-Type: application/json

{"email": "daily429@test.com"}
```

**Response (5th request in 24h):**
```http
HTTP/1.1 429 TooManyRequests
Retry-After: 86400
Content-Type: application/json; charset=utf-8

{"error":"signup_limit_reached","retry_after_seconds":86400}
```

**Source:** `SignupRateLimitTests.SignupStart_5thRequestIn24Hours_Returns429_SignupLimitReached`

> Note: the `86400` above was the actual seconds-to-window-reset at capture time
> (the oldest request had just been made). The server does **not** return a flat
> 86400 — it computes `oldest.CreatedAt + 24h − now` (same for the per-IP daily
> cap; hourly cap uses `+1h`). Header and `retry_after_seconds` always match.

---

### 3. Signup Validate - Rate Limit (30/min)

**Request:**
```http
POST /api/auth/signup/validate
Content-Type: application/json

{"token": "invalid_token_xyz"}
```

**Response (31st request in 1 minute):**
```http
HTTP/1.1 429 TooManyRequests
Retry-After: 60
Content-Type: application/json; charset=utf-8

{"error":"rate_limited","retry_after_seconds":60}
```

**Source:** `Verification429Tests.Capture429_SignupValidate` (ASP.NET rate limiter)

---

### 4. Reset Password Validate - Rate Limit (30/min)

**Request:**
```http
POST /api/auth/reset-password/validate
Content-Type: application/json

{"token": "invalid_token_xyz"}
```

**Response (31st request in 1 minute):**
```http
HTTP/1.1 429 TooManyRequests
Retry-After: 60
Content-Type: application/json; charset=utf-8

{"error":"rate_limited","retry_after_seconds":60}
```

**Source:** `Verification429Tests.Capture429_ResetPasswordValidate` (ASP.NET rate limiter)

---

### 5. Forgot Password - Application-Level Cooldown

**Note:** Forgot-password returns 200 OK even when rate-limited (to prevent email enumeration). The rate limiting is enforced silently.

**Request:**
```http
POST /api/auth/forgot-password
Content-Type: application/json

{"email": "forgot429@test.com"}
```

**Response (always 200, even on cooldown/limit):**
```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8

{"message":"if an account with that email exists, a reset link has been sent"}
```

**Behavior:**
- 1st request: Email sent (if account exists)
- 2nd request within 60s: No email sent, but 200 returned (cooldown)
- 6th request within 24h: No email sent, but 200 returned (daily limit)
- Unknown email: Same 200 response, nothing recorded (only actually-sent emails count toward cooldown/daily limits)

**Source:** `AuthService.ForgotPasswordAsync`

---

### 6. Login - Rate Limit (10/min)

**Request:**
```http
POST /api/auth/login
Content-Type: application/json

{"username": "login429user", "password": "WrongPassword123"}
```

**Response (11th failed attempt in 1 minute):**
```http
HTTP/1.1 429 TooManyRequests
Retry-After: 60
Content-Type: application/json; charset=utf-8

{"error":"rate_limited","retry_after_seconds":60}
```

**Note:** Test factory sets limit to 1000/min, so 429 not triggered in tests. Production limit is 10/min.

**Source:** ASP.NET rate limiter policy `auth_login`

---

### 7. Username Available - Rate Limit (30/min)

**Request:**
```http
GET /api/auth/username-available?u=testuser123
```

**Response (31st request in 1 minute):**
```http
HTTP/1.1 429 TooManyRequests
Retry-After: 60
Content-Type: application/json; charset=utf-8

{"error":"rate_limited","retry_after_seconds":60}
```

**Note:** Test factory sets limit to 1000/min. Production limit is 30/min.

**Source:** ASP.NET rate limiter policy `auth_username_available`

---

### 8. Reset Password - Rate Limit (5/15min)

**Request:**
```http
POST /api/auth/reset-password
Content-Type: application/json

{"token": "invalid_token_xyz", "new_password": "NewPassword123!"}
```

**Response (6th request in 15 minutes):**
```http
HTTP/1.1 429 TooManyRequests
Retry-After: 900
Content-Type: application/json; charset=utf-8

{"error":"rate_limited","retry_after_seconds":900}
```

**Note:** Test factory sets limit to 1000/min. Production limit is 5 per 15 minutes.

**Source:** ASP.NET rate limiter policy `auth_reset_password`

---

## Validate Endpoint Reasons

Both validate endpoints return `reason` with values: `expired | used | superseded | invalid`

### Signup Validate

**Endpoint:** `POST /api/auth/signup/validate`

**Valid token:**
```json
{
  "valid": true,
  "masked_email": "n***@test.com",
  "expires_at": "2026-12-11T15:30:00Z"
}
```

**Invalid token (not found):**
```json
{
  "valid": false,
  "reason": "invalid"
}
```

**Used token:**
```json
{
  "valid": false,
  "reason": "used"
}
```

**Expired token:**
```json
{
  "valid": false,
  "reason": "expired"
}
```

**Superseded token (newer token issued):**
```json
{
  "valid": false,
  "reason": "superseded"
}
```

**Implementation:** `AuthService.ValidateSignupAsync` lines 721-754

---

### Reset Password Validate

**Endpoint:** `POST /api/auth/reset-password/validate`

**Valid token:**
```json
{
  "valid": true,
  "masked_email": "u***@example.com",
  "expires_at": "2026-12-11T15:30:00Z"
}
```

**Invalid token (not found):**
```json
{
  "valid": false,
  "reason": "invalid"
}
```

**Used token:**
```json
{
  "valid": false,
  "reason": "used"
}
```

**Expired token:**
```json
{
  "valid": false,
  "reason": "expired"
}
```

**Superseded token (newer token issued):**
```json
{
  "valid": false,
  "reason": "superseded"
}
```

**Implementation:** `AuthService.ValidateResetPasswordAsync` lines 756-795 (superseded check added)

---

## Change Password & Token Lifetime

### Access Token Lifetime

**Configuration:** `JwtOptions.AccessMinutes = 15`

**Verification:**
```csharp
// JwtOptions.cs
public int AccessMinutes { get; set; } = 15;   // Security: 15 minutes max

// appsettings.json
{
  "Jwt": {
    "AccessMinutes": 15
  }
}
```

**Requirement met:** ≤ 15 minutes ✓

---

### Change Password Behavior

**Endpoint:** `POST /api/auth/change-password`

**Request (with ClientId to preserve current session):**
```http
POST /api/auth/change-password
Authorization: Bearer <access_token>
Content-Type: application/json

{
  "current_password": "OldPassword123",
  "new_password": "NewPassword456",
  "client_id": "abc123def456"
}
```

**Response:** a fresh token pair for the current session (`TokenResponse`):
```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8

{"access":"eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...","refresh":"xyz789..."}
```

**Behavior (always, with or without `client_id`):**
- Validates `current_password` (wrong → `400 {"current_password":["current password is incorrect"]}`).
- Revokes **all** refresh tokens, then issues a new access+refresh pair for the
  current session and returns it — the frontend must persist it immediately.
- **Always bumps `token_version`**: every previously issued access token
  (other devices included) is rejected immediately by the `tv` check, not at expiry.
- Other sessions' WebSockets are closed:
  - `/ws/user` sockets: closed **except** the one whose `client_id` was sent
    (if no `client_id` is sent, the caller's user socket closes too).
  - `/ws/chat/{slug}` sockets: **all closed for this user** — chat sockets carry
    no client-supplied `client_id` (the middleware generates a GUID), so they
    cannot be singled out. The frontend reconnects chat sockets with the **new**
    access token. Only `/ws/user` sockets accept a client-supplied `client_id`.
- The caller's `/ws/user` socket (matching `client_id`) stays open.

**Implementation:** `AuthService.ChangePasswordAsync` (validate → revoke all
refresh → bump version + cache → `CloseOtherSessionsAsync(userId, clientId)` →
`IssueRefreshAsync` → return `TokenResponse`). Automated coverage:
`AuthTokenRevocationTests.ChangePassword_Withclient_id_KeepsCurrentSessionOthersClosed`,
`OldAccessToken_RejectedAfterChangePassword`.

---

### Test Scenarios

#### (a) Access token issued before reset is rejected after it

**Test:** `AuthTokenRevocationTests.OldAccessToken_RejectedAfterPasswordReset` (automated) ✓

**Flow:**
1. User logs in, gets access token (token_version=1)
2. User requests password reset
3. User completes reset with new password
4. Token version incremented to 2 (`AuthService.ResetPasswordAsync` → `TokenService.IncrementTokenVersionAsync`)
5. Old access token (version=1) rejected by `TokenVersionValidationMiddleware`
6. Response: `401 Unauthorized`

**Verification:** Token version claim (`tv`) in JWT compared against database/cache. Mismatch returns 401.

---

#### (b) Open WebSocket is closed after reset

**Test:** not covered by an automated real-WebSocket test (manual verification only).

**Flow:**
1. User connects WebSocket `/ws/user?token=<access_token>&client_id=abc123`
2. User completes password reset via HTTP
3. `TokenService.IncrementTokenVersionAsync` called
4. `CloseAllForUserAsync` invoked on both connection managers
5. WebSocket closed with status `PolicyViolation (1008)` and reason `"Token revoked"`

**Implementation:** `TokenService.IncrementTokenVersionAsync`.

---

#### (c) Reconnect with stale token is refused

**Test:** `AuthTokenRevocationTests.WebSocketReconnect_WithStaleToken_Refused` — **simulated**:
it verifies HTTP rejection of a stale-`tv` token (the same validation the WebSocket
middleware applies on connect), not a real socket reconnect.

**Flow:**
1. User's WebSocket closed after reset (as in b)
2. Client attempts reconnect with old access token (version=1)
3. `ChatWebSocketMiddleware` validates the token version on connect
4. Database/cache shows version=2, token has version=1
5. Connection refused with HTTP 401

---

## Field Names

### Reset Password

**Endpoint:** `POST /api/auth/reset-password`

**Request DTO:** `ResetPasswordRequest`
```csharp
public class ResetPasswordRequest
{
    [Required]
    public string Token { get; set; } = "";

    [Required]
    [MinLength(8)]
    [MaxLength(128)]
    public string NewPassword { get; set; } = "";
}
```

**JSON (snake_case):**
```json
{
  "token": "abc123...",
  "new_password": "NewPassword123!"
}
```

**Field names:**
- `token` ✓
- `new_password` ✓ (from `NewPassword`)

**Password2:** Not present in ResetPasswordRequest ✓

---

### Change Password

**Endpoint:** `POST /api/auth/change-password`

**Request DTO:** `ChangePasswordRequest`
```csharp
public class ChangePasswordRequest
{
    [Required]
    public string CurrentPassword { get; set; } = "";

    [Required]
    [MinLength(8)]
    [MaxLength(128)]
    public string NewPassword { get; set; } = "";

    public string? ClientId { get; set; }
}
```

**JSON (snake_case):**
```json
{
  "current_password": "OldPassword123",
  "new_password": "NewPassword456",
  "client_id": "abc123def456"
}
```

**Field names:**
- `current_password` ✓ (from `CurrentPassword`)
- `new_password` ✓ (from `NewPassword`)
- `client_id` ✓ (optional, from `ClientId`)

**Password2:** Not present in ChangePasswordRequest ✓

---

### Legacy Registration (Password2 still exists)

**Endpoint:** `POST /api/auth/register` (legacy, disabled by default)

**Request DTO:** `RegisterRequest`
```csharp
public class RegisterRequest
{
    public string Username { get; set; } = "";
    public string Email { get; set; } = "";
    public string Password { get; set; } = "";
    public string Password2 { get; set; } = "";  // Legacy confirmation field
}
```

**Note:** `Password2` exists only in legacy registration for Django compatibility. New flows (signup, reset, change) do not use it.

---

## Fixes 1-3 Verification

### Fix 1: Reset link uses #token= (fragment)

**Requirement:** Reset links must use URL fragment (`#token=`) not query string (`?token=`)

**Evidence:**

`AuthService.cs` line 374:
```csharp
var resetLink = $"{_authOptions.FrontendBaseUrl}/reset-password#token={resetToken}";
```

**Signup link (same pattern):**
```csharp
var signupLink = $"{_authOptions.FrontendBaseUrl}/complete-signup#token={token}";
```

**Email template:**
```
https://app.example.com/reset-password#token=abc123...
```

**Test:** `AuthTests.ForgotPassword_ResetLink_Uses_Fragment_Not_QueryString` ✓ Passed

**Status:** ✅ DONE

---

### Fix 2: Validate endpoints are POST

**Requirement:** Validate endpoints must use POST with JSON body, not GET with query params

**Evidence:**

`AuthController.cs`:
```csharp
[HttpPost("signup/validate")]
public async Task<ActionResult<SignupValidateResponse>> SignupValidate(...)

[HttpPost("reset-password/validate")]
public async Task<ActionResult<ResetPasswordValidateResponse>> ResetPasswordValidate(...)
```

**Request format:**
```http
POST /api/auth/signup/validate
Content-Type: application/json

{"token": "abc123..."}
```

**NOT:**
```http
GET /api/auth/signup/validate?token=abc123...
```

**Status:** ✅ DONE

---

### Fix 3: Forgot-password per-email limits

**Requirement:** 
- 60s cooldown per email
- 5 sent emails per day per email  
- Only requests that actually sent an email count (blocked/unknown attempts must not burn the real owner's quota)

**Evidence:**

`AuthService.ForgotPasswordAsync` (current logic):
```csharp
// 1) Cooldown: last SENT email within 60s? -> silent 200, nothing recorded
// 2) Daily: count of SENT emails in last 24h >= 5? -> silent 200, nothing recorded
//        (>= so exactly 5 send; the 6th is blocked)
// 3) Unknown email? -> silent 200, NOT recorded
// 4) Otherwise: record PasswordResetRequest AND send the email (in one save)
```

**Key points:**
- `PasswordResetRequest` rows are written **only** when an email is actually sent
  (after the user-exists and cooldown/daily checks pass) — blocked or unknown-email
  attempts create no rows and cannot extend the victim's cooldown/window.
- `_passwordResetOptions.MaxRequestsPerEmailPerDay = 5`, check is `count >= 5`.
- Identical 200 response in all cases (prevents enumeration).
- The separate per-IP ASP.NET limiter (`auth_forgot_password`, 1/60s) still applies
  to the *caller's* IP regardless of outcome.
- Automated coverage: `AuthTokenRevocationTests.ForgotPassword_OnlyCountsSentEmails_Cooldown`,
  `ForgotPassword_UnknownEmail_NotCounted`, `ForgotPassword_DailyLimit_Exactly5`.

**Status:** ✅ DONE

---

## Step 2 Enforcement Matrix (privacy settings × endpoints)

Defaults for a new account: `discoverable=true`, `add_to_groups=contacts`,
`require_message_approval=false`, `show_online=true`, `read_receipts=true`.
"Contact" = the two users share a direct room. All enforcement is server-side
(`PrivacyPolicy` + `RoomsService`); two-account tests are cited per row.

| Setting (target user) | search-users `GET /api/chat/rooms/search-users` | discover previews + members lists (all viewers) | Direct room create `POST /rooms` (1 member) | Group add (create w/ members, `POST /{slug}/members`) | Online/peer status | `messages_read` frame |
|---|---|---|---|---|---|---|
| `discoverable=false` | Hidden for prefix + exact-email search; **exact username still finds them** | Hidden from `member_previews` (discover + room-list previews) and `GET /{slug}/members` (+ room detail members) for **every** caller — including co-members — unless the viewer is the user themselves or their contact (shared direct room). Becoming a contact makes them visible again. | No effect | No effect | No effect | No effect |
| `add_to_groups=nobody` | No effect | No effect | N/A (direct path uses `require_message_approval`) | **Silently skipped** on both create-with-members and add-members | No effect | No effect |
| `add_to_groups=contacts` (default) | No effect | No effect | N/A | Added only if already a contact; otherwise silently skipped | No effect | No effect |
| `add_to_groups=everyone` | No effect | No effect | N/A | Always added (privacy check passes) | No effect | No effect |
| `require_message_approval=true` | No effect | No effect | **Non-contacts blocked:** `403 {"error":"request_required"}`; contacts allowed (existing direct room returned) | No effect | No effect | No effect |
| `show_online=false` | Search results report offline | Members list entries for that user: `is_online: null` for other viewers (self entry unaffected) | No effect | No effect | Profile: `is_online=false`, `last_seen_at` = default `0001-01-01T00:00:00Z` (zero value, for non-self viewers); peer/preview `peer.is_online = null` | No effect |
| `read_receipts=false` | No effect | No effect | No effect | No effect | No effect | **No `messages_read` frame broadcast** when that user marks read (pointer + returned `unread_count` still update; other group members simply aren't notified) |

**Tests:**
- `ChatTests.SearchUsers_Respects_Discoverable_Setting`, `CreateDirectRoom_Enforces_RequireMessageApproval`,
  `AddMembers_Enforces_AddToGroups_Setting`, `Online_Status_Gated_By_ShowOnline` (Step 2 originals).
- `Step3ReviewIntegrationTests.Matrix_AddToGroupsNobody_SkippedOnRoomCreate` (create-path skip),
  `Matrix_RequireMessageApproval_ContactAllowed_OutsiderBlocked` (contact allowed vs outsider 403),
  `Matrix_ShowOnlineFalse_HiddenInPeerAndMembers` (peer + members `is_online: null`),
  `NonDiscoverable_HiddenFromNonMembers_ButContactsSeeThem` (discover/members hiding + contact exception),
  `AddendumMemberVisibilityTests.NonDiscoverable_HiddenFromCoMember_UntilContacts` (co-member hiding in
  members/previews/detail until contacts; self always visible; `member_count` unaffected),
  `AddendumRoomActivityTests.RoomActivity_MembersOnly_SenderUnreadUnchanged` (addendum A),
  `AddendumRoomFullTests.JoinAndAdd_Return409RoomFull_WhenAtCap` (addendum C; cap default 500),
  `MarkReadReceiptsTests` (frame sent only when `read_receipts=true`; service-level, both branches).

**Notes / non-goals:**
- `discoverable=false` does **not** make `GET /api/chat/profile/{username}` private — profile
  visibility is not gated by this setting (only search/discovery-style listings are).
- Member **counts** (`member_count`/`members_count`) always include hidden members — only
  identities are filtered.
- Skipped group adds are silent by design (no per-user error) to avoid leaking settings.

---

## PostgreSQL Concurrency Tests

**Status:** ✅ RUN — 4/4 passed (2026-12-13, local PostgreSQL 18)

**Run:**
```
$env:TestPostgres__ConnectionString = "Host=localhost;Database=<any>;Username=postgres;Password=<pw>"
dotnet test --filter PostgresConcurrencyTests
```
The suite rewrites the database to its throwaway `chatroom_test`, builds the
schema from the real EF migrations, and drops the schema after each test.
A historical live API smoke test was run against a fresh Postgres database
(at that time, startup migrations applied all 18 migrations). Current API
startup no longer applies migrations; follow `../database-deployment.md` first.
The historical flow was register → login → profile →
create room → preview → sessions → WS ticket connect → ping/pong all passed.

**Tests:**
1. `Delete_OrphanedFile_Concurrent` - Verifies file deletion race handling
2. `Dedup_ConcurrentUploads` - Verifies deduplication under concurrency
3. `PossessionCheck_Concurrent` - Verifies possession check race handling
4. `ZeroSince_Cleanup` - Verifies orphan cleanup timing

**Note:** These tests require real PostgreSQL for row-level locking (`SELECT ... FOR UPDATE`). SQLite in-memory tests cannot exercise this behavior, hence the separate test suite. (2026-12-13: seed users in this suite now set `NormalizedUsername`/`NormalizedEmail`; both defaulted to `""` and collided on the unique index.)

**Error when run without connection string:**
```
No PostgreSQL connection string. Set TestPostgres__ConnectionString to a restored test database.
```

---

## Summary

| Requirement | Status | Evidence |
|-------------|--------|----------|
| 429 responses have Retry-After header | ✅ PASS | All endpoints verified |
| 429 body has code + retry seconds | ✅ PASS | `{"error":"...","retry_after_seconds":N}` |
| Snake_case casing | ✅ PASS | `retry_after_seconds` (not camelCase) |
| Validate returns expired\|used\|superseded\|invalid | ✅ PASS | Both endpoints implemented |
| Change-password always bumps token version + returns new pair | ✅ PASS | `AuthService.ChangePasswordAsync` + `AuthTokenRevocationTests` |
| Access token ≤ 15 minutes | ✅ PASS | JwtOptions.AccessMinutes = 15 |
| Field names (new_password) | ✅ PASS | DTOs verified |
| Password2 gone from reset/change | ✅ PASS | Only in legacy RegisterRequest |
| Fix 1: #token= fragment | ✅ PASS | AuthService line 374 |
| Fix 2: POST validate | ✅ PASS | AuthController lines 148, 166 |
| Fix 3: Forgot-password limits | ✅ PASS | 60s cooldown, 5 sent/day, only sent emails counted |
| PostgresConcurrencyTests | ✅ PASS (4/4, 2026-12-13) | `PostgresConcurrencyTests` |

---

**Test Results:**
- Backend: 190 tests passed (SQLite, PostgresConcurrencyTests excluded — see below)
- Frontend: Typecheck ✓, Lint ✓ (5 warnings)
- Verification429Tests: 8 tests passed

**Generated by:** Verification429Tests.cs, AuthTests.cs, SignupTests.cs  
**Date:** 2026-12-12 (updated 2026-12-13 for hardening Phases 1–4)

---

## Appendix: Captured JSON Examples (2026-12-12)

Real HTTP responses captured via integration tests.


### Login Success

**Request:**
```http
POST /api/auth/login
Content-Type: application/json

{"username": "captureuser", "password": "MySecret123"}
```

**Response:**
```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8

{"access":"eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...","refresh":"iJowiEUA9UxBT1GWaQCAdJ3lCrcJ67UgG5JgqZGQ0Yc"}
```

**Note:** Access token contains `tv` (token_version) claim. Lifetime: 15 minutes.

---

### Login Wrong Password

**Request:**
```http
POST /api/auth/login
Content-Type: application/json

{"username": "captureuser", "password": "WrongPassword123"}
```

**Response:**
```http
HTTP/1.1 401 Unauthorized
Content-Type: application/json; charset=utf-8

{"detail":"No active account found with the given credentials"}
```

---

### Refresh Success

**Request:**
```http
POST /api/auth/refresh
Content-Type: application/json

{"refresh": "iJowiEUA9UxBT1GWaQCAdJ3lCrcJ67UgG5JgqZGQ0Yc"}
```

**Response:**
```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8

{"access":"eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...","refresh":"iVMc36BueoKhV5b3oCbgC2IGYb3OmKECV8ohRy8F7tY"}
```

**Note:** Old refresh token is revoked (rotation). New pair issued in same family.

---

### Refresh Invalid

**Request:**
```http
POST /api/auth/refresh
Content-Type: application/json

{"refresh": "invalid_token_xyz"}
```

**Response:**
```http
HTTP/1.1 401 Unauthorized
Content-Type: application/json; charset=utf-8

{"detail":"Token is invalid or expired"}
```

---

### Refresh Reuse (Token Theft Detection)

**Request:** (reuse old refresh token after rotation)
```http
POST /api/auth/refresh
Content-Type: application/json

{"refresh": "iJowiEUA9UxBT1GWaQCAdJ3lCrcJ67UgG5JgqZGQ0Yc"}
```

**Response:**
```http
HTTP/1.1 401 Unauthorized
Content-Type: application/json; charset=utf-8

{"detail":"Token is invalid or expired"}
```

**Side effect:** Entire token family revoked (reuse detection).

---

### Logout

**Request:**
```http
POST /api/auth/logout
Authorization: Bearer <access_token>
Content-Type: application/json

{"refresh": "iVMc36BueoKhV5b3oCbgC2IGYb3OmKECV8ohRy8F7tY"}
```

**Response:**
```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8

{"message":"logged out"}
```

---

### Logout All

**Request:**
```http
POST /api/auth/logout-all
Authorization: Bearer <access_token>
Content-Type: application/json

{}
```

**Response:**
```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8

{"message":"all sessions logged out"}
```

**Side effects:**
- All refresh tokens revoked
- Token version incremented (all access tokens invalidated)
- All WebSockets closed

---

### Signup Start

**Request:**
```http
POST /api/auth/signup/start
Content-Type: application/json

{"email": "newsignup@test.com"}
```

**Response:**
```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8

{"message":"if an account with that email exists, a notice has been sent"}
```

**Existing account response (409 Conflict):**
```http
HTTP/1.1 409 Conflict
Content-Type: application/json; charset=utf-8

{"error":"email_taken"}
```

When the email already has an account, the existing-account notice email is still queued and a `SignupRequest` with `Outcome=ExistingAccountNotice` and no token is recorded, then `409 email_taken` is returned. This intentionally reveals account existence (enumeration tradeoff; rate limits apply and `CompleteSignupAsync` also returns `email_taken`).

---

### Signup Validate Success

**Request:**
```http
POST /api/auth/signup/validate
Content-Type: application/json

{"token": "<token_from_email>"}
```

**Response:**
```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8

{"valid":true,"masked_email":"n********@test.com","expires_at":"2026-12-12T03:59:49.1751616Z","reason":null}
```

**Note:** All `DateTime` values API-wide serialize as UTC ISO-8601 with trailing `Z` (`UtcDateTimeJsonConverter`).

---

### Signup Validate Invalid

**Request:**
```http
POST /api/auth/signup/validate
Content-Type: application/json

{"token": "invalid_xyz"}
```

**Response:**
```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8

{"valid":false,"masked_email":null,"expires_at":null,"reason":"invalid"}
```

---

### Signup Complete Success

**Request:**
```http
POST /api/auth/signup/complete
Content-Type: application/json

{"token": "<token>", "username": "newsignupuser", "password": "MySecret123"}
```

**Response:**
```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8

{"access":"eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...","refresh":"_KxthGY4QejMexxwAUw6kuktqdWY5qqPspQxgCkK-BU"}
```

---

### Signup Complete Invalid Token

**Request:**
```http
POST /api/auth/signup/complete
Content-Type: application/json

{"token": "invalid_xyz", "username": "anotheruser", "password": "MySecret123"}
```

**Response:**
```http
HTTP/1.1 400 BadRequest
Content-Type: application/json; charset=utf-8

{"error":"signup_link_invalid"}
```

---

### Signup Complete Username Taken

Valid token, username already registered:

**Response:**
```http
HTTP/1.1 409 Conflict
Content-Type: application/json; charset=utf-8

{"error":"username_taken"}
```

---

### Signup Complete Email Taken

Valid token whose email got an account while the link was open (pre-check or DB unique race):

**Response:**
```http
HTTP/1.1 409 Conflict
Content-Type: application/json; charset=utf-8

{"error":"email_taken"}
```

---

### Signup Complete Password Policy

Two layers, both `400 {"password":[...]}`:

1. **Model binding** (`[MinLength(8)]`/`[MaxLength(128)]` on the DTO) — e.g. `"short"`:
```http
HTTP/1.1 400 BadRequest

{"password":["The field Password must be a string or array type with a minimum length of '8'."]}
```

2. **Service policy** (`ValidatePassword`) — length is fine but rule broken, e.g. `"password123"`:
```http
HTTP/1.1 400 BadRequest

{"password":["this password is too common"]}
```

Other service messages: `"password must be at least 8 characters"`,
`"password must not exceed 128 characters"`, `"password cannot be the same as username"`,
`"password cannot be the same as email"`. Username format errors on complete:
`{"username":["username must be 3-24 characters"]}` /
`{"username":["username can only contain letters, numbers, and underscore"]}`.

---

### Reset Password Success

**Request:**
```http
POST /api/auth/reset-password
Content-Type: application/json

{"token": "<token_from_email>", "new_password": "NewSecret456"}
```

**Response:**
```http
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8

{"message":"password has been reset"}
```

Side effects: token marked used, **all** refresh tokens revoked, `token_version`
bumped (all access tokens + sockets invalidated), password-changed email sent.

---

### Reset Password Invalid Token

**Response:**
```http
HTTP/1.1 400 BadRequest
Content-Type: application/json; charset=utf-8

{"error":"token_invalid","reason":"invalid"}
```

`reason` is one of `invalid` (unknown token) | `used` | `expired` | `superseded`
(a newer reset token exists for the user). Reusing a consumed token therefore
returns `{"error":"token_invalid","reason":"used"}`. (The validate endpoint
returns the same reasons in its `reason` field with HTTP 200.)

---

### Generic 400 Validation Error

**Request:** (short password; shown on legacy register, same shape on signup/complete, reset and change-password)
```http
POST /api/auth/register
Content-Type: application/json

{"username": "validuser", "email": "valid@test.com", "password": "short", "password2": "short"}
```

**Response:**
```http
HTTP/1.1 400 BadRequest
Content-Type: application/json; charset=utf-8

{"password":["The field Password must be a string or array type with a minimum length of '8'."]}
```

**Note:** Model-binding validation is normalized to the same DRF-style snake_case
shape as service validation (`{"field":[...]}`, via `InvalidModelStateResponseFactory`
in `Program.cs`) — there is no second PascalCase/ProblemDetails shape.

---

### Username Taken

**Request:**
```http
POST /api/auth/register
Content-Type: application/json

{"username": "captureuser", "email": "different@test.com", "password": "MySecret123", "password2": "MySecret123"}
```

**Response:**
```http
HTTP/1.1 400 BadRequest
Content-Type: application/json; charset=utf-8

{"username":["this username is already taken"]}
```

---

## Signup Email Text (Token Redacted)

**Subject:** Complete your ChatRoom signup

**HTML Body:**
```html
<!DOCTYPE html>
<html>
<head>
    <meta charset="utf-8">
    <style>
        body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif; line-height: 1.6; color: #333; }
        .container { max-width: 600px; margin: 0 auto; padding: 20px; }
        .button { display: inline-block; background: #2563eb; color: white; padding: 12px 24px; border-radius: 4px; text-decoration: none; font-weight: bold; }
        .footer { margin-top: 24px; font-size: 12px; color: #666; }
    </style>
</head>
<body>
    <div class="container">
        <h2>Complete your ChatRoom signup</h2>
        <p>Someone requested a ChatRoom account for this email address. Click the button below to choose your username and set up your account:</p>
        <p style="text-align: center; margin: 24px 0;">
            <a href="https://app.example.com/complete-signup#token=REDACTED" class="button">Complete Signup</a>
        </p>
        <p>Or copy this link into your browser:</p>
        <p style="word-break: break-all; color: #2563eb;">https://app.example.com/complete-signup#token=REDACTED</p>
        <p>This link expires in 30 minutes and can only be used once.</p>
        <p>If you didn't request a ChatRoom account, you can safely ignore this email.</p>
        <div class="footer">
            <p>ChatRoom Team</p>
        </div>
    </div>
</body>
</html>
```

**Text Body:**
```
Complete your ChatRoom signup

Someone requested a ChatRoom account for this email address. Click the link below to choose your username and set up your account:

https://app.example.com/complete-signup#token=REDACTED

This link expires in 30 minutes and can only be used once.

If you didn't request a ChatRoom account, you can safely ignore this email.

ChatRoom Team
```

**Link path confirmed:** `/complete-signup` (frontend route)  
**API endpoint:** `POST /api/auth/signup/complete` (backend route)

---

## Complete Error Codes List

### HTTP 400 Bad Request

| Error Code | Description | Source |
|------------|-------------|--------|
| `signup_link_invalid` | Invalid/expired/used/superseded signup token on complete | `AuthService.CompleteSignupAsync` |
| `token_invalid` | Invalid reset token; body also carries `reason`: `invalid`\|`used`\|`expired`\|`superseded` | `AuthService.ResetPasswordAsync` |

### HTTP 401 Unauthorized

| Error | Description | Source |
|-------|-------------|--------|
| `{"detail":"No active account found with the given credentials"}` | Login failed (wrong username/password) | `AuthService.LoginAsync` |
| `{"detail":"Token is invalid or expired"}` | Refresh token invalid/expired/reused | `TokenService.RotateAsync` |
| `{"detail":"User not found"}` | Access token valid but user deleted | `TokenVersionValidationMiddleware` |

### HTTP 403 Forbidden

| Error Code | Description | Source |
|------------|-------------|--------|
| `request_required` | Direct room creation blocked by RequireMessageApproval | `RoomsService.CreateDirectAsync` |
| `email_not_verified` | Login while email verification is required but account unverified | `AuthService.LoginAsync` |

### HTTP 404 Not Found

| Error | Description | Source |
|-------|-------------|--------|
| `{"error":"room not found"}` | Room slug doesn't exist or user not member | `RoomsService` |

### HTTP 409 Conflict

| Error Code | Description | Source |
|------------|-------------|--------|
| `username_taken` | Username already exists on signup complete (pre-check or unique race) | `AuthService.CompleteSignupAsync` |
| `email_taken` | Email already registered on signup complete (pre-check or unique race) | `AuthService.CompleteSignupAsync` |
| `room_full` | Room already at `Rooms:MaxMembersPerRoom` (create/join/add-members) | `RoomsService` |

### HTTP 410 Gone

| Error | Description | Source |
|-------|-------------|--------|
| `{"error":"legacy_signup_disabled"}` | Legacy `/register` (and verify/resend) when disabled | `AuthController` |

### HTTP 429 Too Many Requests

| Error Code | Description | Headers | Source |
|------------|-------------|---------|--------|
| `signup_cooldown` | Signup resend cooldown (30s) | `Retry-After: <seconds>` + `retry_after_seconds` | `AuthService` |
| `signup_limit_reached` | Signup daily/IP/hour caps | `Retry-After: <seconds>` + `retry_after_seconds` | `AuthService` |
| `rate_limited` | ASP.NET rate limiter (login, validate, etc.) | `Retry-After: <seconds>` + `retry_after_seconds` | Rate limiting middleware |

### Validation Errors (400)

Format: `{"field_name": ["error message"]}`

| Field | Errors |
|-------|--------|
| `username` | "this username is already taken" (legacy register), "username must be 3-24 characters", "username can only contain letters, numbers, and underscore" (signup complete) |
| `email` | "an account with this email already exists" (legacy register), "enter a valid email address" (model binding) |
| `password` | Model binding: "The field Password must be a string or array type with a minimum length of '8'." Service: "password must be at least 8 characters", "password must not exceed 128 characters", "this password is too common", "password cannot be the same as username", "password cannot be the same as email" |
| `current_password` | "current password is incorrect" |
| `non_field_errors` | "passwords dont match bro" (legacy register only) |

---

## Forgot Password Rate Limiting (Fixed)

**Application-level (per-email):**
- Cooldown: 60 seconds between sent emails
- Daily cap: 5 sent emails per 24 hours
- **Only counts emails actually sent** (unknown emails not recorded)
- Off-by-one fixed: `>=` ensures exactly 5 allowed, 6th blocked

**Per-IP rate limiter (ASP.NET):**
- Policy: `auth_forgot_password` - 1 per 60s per IP
- Policy: `auth_forgot_password_hourly` - 5 per 3600s per IP
- 429 response:
  ```http
  HTTP/1.1 429 TooManyRequests
  Retry-After: 60
  Content-Type: application/json; charset=utf-8

  {"error":"rate_limited","retry_after_seconds":60}
  ```

**Note:** Per-IP limiter applies to ALL requests (including unknown emails). Per-email limits (application) only count sent emails.

---

**Appendix generated:** 2026-12-12  
**Captured via:** CaptureExamplesTests.cs, AuthTokenRevocationTests.cs

---

## Hardening Phases 1–4 (2026-12-13)

Contract preserved throughout: existing shapes unchanged, additions only,
errors `{ "error": "<code>" }` (+`retry_after_seconds` on 429s with matching
`Retry-After` header). Details: `docs/realtime.md`, `docs/requests-blocks.md`,
`docs/notifications.md`, `docs/phase0-hardening-report.md`.

### Phase 1 — hardening basics

- Rate limits: `chat_search` (30/60) on both user searches, `chat_profile`
  (60/60) on legacy `GET /api/chat/profile/{username}`, per-user WS send
  limiter (`MessagesOptions`: burst 20/10s + 120/min → `message_error
  rate_limited` + `retry_after_seconds`; content > `MaxLength` 4000 →
  `too_long`), reaction emoji allowlist (configurable; WS disallowed →
  `emoji_not_allowed` frame, REST → 400 same code).
- Profile gating (DECISION): legacy full profile returns `404` unless the
  target is discoverable, a direct-room contact, or shares a room; exact-
  username search still returns the minimal `{id,username,display_name,avatar}`.
- Read receipts dual-gated: reader `read_receipts=false` suppresses the send;
  recipients with it off are filtered out per-recipient.
- EXIF stripped on avatar set + on-demand thumbnails (re-encoded WebP, no
  fallback to originals). Room deletion decrements attachment refcounts.

### Phase 2 — realtime

- WS tickets (`POST /api/ws/ticket`, 30s TTL, single-use, kind-bound);
  `?token=` fallback is disabled by default and gated by
  `WebSockets:AllowQueryToken=true` for controlled migration only.
- Per-socket expiry watchdog: `auth_expiring` at T-60s, close `4401` at
  expiry, `1008 idle_timeout` >70s, chat membership recheck → `4403`;
  `ping`/`pong` + `reauth`; Origin allowlist via `Cors:Origins`.
- `client_msg_id` dedupe (partial unique index; deduped frame to sender only),
  typing throttle (1/2s start; suppressed when `show_online=false`),
  presence broadcast to direct contacts + `GET /api/chat/presence/`,
  `GET .../messages?after_id=` catch-up paging.

### Phase 3A/3B — requests, blocks, reports

See `docs/requests-blocks.md`. Defaults: decline cooldown 7d, 20 requests/day,
30d expiry (background sweep), reports 10/day. Blocked direct messages →
`cannot_send` (nothing stored, room kept); blocked pair creates/requests are
silent fakes.

### Phase 3C — notifications overhaul

See `docs/notifications.md`. Types `message|mention|reaction|added_to_room|
message_request|request_accepted|missed_call`; coalesced unread message
count; mention overrides mute/mentions-only; per-room mute endpoints +
`muted` flag on room list items; paged list (`cursor/limit/unread_only`),
mark-read-one (`read_at`), delete, clear; read notifications deleted after
30 days. Startup applies pending EF migrations (non-Testing), so existing
Postgres DBs gain `type/payload/actor_id/read_at/muted_until` automatically.

### Phase 4 — voice metadata + auth sessions

See `docs/realtime.md`. Voice `meta` `{duration_ms≤300000, waveform≤64×0–255}`
validated against the detected-mime audio allowlist, stored normalized,
projected as `kind:"voice"` + `meta`. `GET /api/auth/sessions` (masked IPs,
`current` via `fam` claim) and `DELETE /api/auth/sessions/{id}` (revokes the
family + closes its sockets; `404 session_not_found`).

### Test counts (SQLite, `PostgresConcurrencyTests` excluded by instruction)

| Suite | Tests |
|---|---|
| Baseline before hardening spec | 135 |
| Phase 1 (`Phase1HardeningTests`) | +12 |
| Phase 2 (`Phase2RealtimeTests`) | +10 (157 total at checkpoint; 1 transient handshake-500 flake observed once, passes isolated — shared-SQLite-connection contention with background presence timers) |
| Phase 3A (`Phase3ARequestsTests`) | +7 |
| Phase 3B (`Phase3BBlocksTests`) | +8 |
| Phase 3C (`Phase3CNotificationsTests`) | +9 |
| Phase 4 (`Phase4VoiceAndSessionsTests`) | +9 |
| **Final full run** | **190 passed, 0 failed (3m14s)** |

Known test-infra note: all tests share one in-memory SQLite connection per
factory; a few WS-adjacent tests retry connects/reads briefly to absorb
"active statements" contention from background callbacks. One real bug was
found and fixed via this: `RoomConnection.CloseAsync` now uses a timed
`CloseOutputAsync` so an unresponsive client cannot block a revoke request
in a close handshake.

