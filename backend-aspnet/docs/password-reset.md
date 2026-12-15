# Password Reset Flow

## Overview

The password reset flow allows users to securely reset their password via email. It uses high-entropy tokens delivered via URL fragments for security.

## Flow

```
1. User requests reset at /forgot-password (email + IP)
   ↓
2. Server validates rate limits (per-email cooldown, daily limit)
   ↓
3. If valid, generates 32-byte token, stores SHA-256 hash
   ↓
4. Sends email with link: https://app.example.com/reset-password#token=<token>
   ↓
5. User clicks link, frontend calls POST /reset-password/validate
   ↓
6. Frontend shows reset form, user submits new password
   ↓
7. Frontend calls POST /reset-password with token + new password
   ↓
8. Server validates token, updates password, revokes all sessions
   ↓
9. Sends "Password Changed" notification email
```

## Endpoints

### POST /api/auth/forgot-password
Request: `{ "email": "user@example.com" }`
Response: `200 { "message": "if an account with that email exists, a reset link has been sent" }`

**Rate limits:**
- Per-email cooldown: 60 seconds
- Per-email daily: 5 requests per 24 hours
- Identical response regardless of account existence

### POST /api/auth/reset-password/validate
Request: `{ "token": "..." }`
Response: 
- Valid: `200 { "valid": true, "maskedEmail": "u***@example.com", "expiresAt": "..." }`
- Invalid: `200 { "valid": false, "reason": "invalid|used|expired" }`

### POST /api/auth/reset-password
Request: `{ "token": "...", "newPassword": "..." }`
Response: `200 { "message": "password has been reset" }`

**Error responses:**
- `400 { "error": "token_invalid", "reason": "invalid|used|expired" }`
- `400 { "fieldErrors": { "newPassword": ["..."] } }` (validation)

## Token Security

- **Entropy**: 32 random bytes (256 bits)
- **Storage**: SHA-256 hash only
- **Expiry**: 30 minutes
- **Single-use**: Marked used on validation
- **Fragment delivery**: `#token=` prevents server logging
- **Revokes all sessions**: All refresh tokens revoked, token version incremented

## Password Policy

- Min 8 chars, max 128 chars
- Not in common password list (1000+ entries)
- Not equal to username or email local part
- Enforced on reset and change-password

## Email Template

See `EmailTemplates.PasswordReset()` in `EmailTemplates.cs`.

Key features:
- Link uses fragment (`#token=`)
- Fallback: "copy full link manually" instruction
- 30-minute expiry notice
- Security warning if not requested

## Post-Reset Actions

1. Password updated with Django-compatible PBKDF2 hash
2. All refresh tokens revoked (force re-login on all devices)
3. Token version incremented (invalidates all access tokens)
4. Email marked verified (proves inbox access)
5. "Password Changed" notification email sent
6. WebSocket connections closed (via token version increment)

## Rate Limit Headers

429 responses include:
```
Retry-After: 60
Content-Type: application/json
{ "error": "rate_limited", "retryAfterSeconds": 60 }
```

## Testing

```bash
# Request reset
curl -X POST http://localhost:5000/api/auth/forgot-password \
  -H "Content-Type: application/json" \
  -d '{"email":"test@example.com"}'

# Validate token (from email)
curl -X POST http://localhost:5000/api/auth/reset-password/validate \
  -H "Content-Type: application/json" \
  -d '{"token":"<token-from-email>"}'

# Complete reset
curl -X POST http://localhost:5000/api/auth/reset-password \
  -H "Content-Type: application/json" \
  -d '{"token":"<token>","newPassword":"NewPass123"}'
```