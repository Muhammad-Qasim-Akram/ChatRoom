# Email Deliverability Guide

## Overview

ChatRoom sends transactional emails for authentication flows. This document covers configuration, templates, and best practices for maximizing deliverability.

## Email Types

| Email | Trigger | Template | From |
|-------|---------|----------|------|
| Verification Code | Legacy registration | `VerificationCode` | `noreply@chatroom.example.com` |
| Password Reset | Forgot password | `PasswordReset` | `noreply@chatroom.example.com` |
| Password Changed | Reset/change password success | `PasswordChanged` | `security@chatroom.example.com` |
| Signup Link | New email-first signup | `SignupLink` | `welcome@chatroom.example.com` |
| Existing Account Notice | Signup for existing email | `ExistingAccountNotice` | `welcome@chatroom.example.com` |

## Configuration

### Frontend Base URL

Set `AuthOptions.FrontendBaseUrl` to your frontend origin (e.g., `https://app.chatroom.example.com`). This is used to construct links in emails.

```json
{
  "Auth": {
    "FrontendBaseUrl": "https://app.chatroom.example.com"
  }
}
```

### SMTP Settings

Configure via `EmailOptions` in `appsettings.json` or user secrets:

```json
{
  "Email": {
    "SmtpHost": "smtp.sendgrid.net",
    "SmtpPort": 587,
    "SmtpUsername": "apikey",
    "SmtpPassword": "your-api-key",
    "FromEmail": "noreply@chatroom.example.com",
    "FromName": "ChatRoom"
  }
}
```

**Production recommendations:**
- Use a dedicated transactional email service (SendGrid, Mailgun, Postmark, Amazon SES)
- Use a subdomain for email (e.g., `mail.chatroom.example.com`) to protect main domain reputation
- Warm up new IPs/domains gradually

## Authentication & Domain Reputation

### SPF
Add to your domain's DNS:
```
v=spf1 include:sendgrid.net ~all
```
(Replace with your provider's SPF mechanism)

### DKIM
Enable DKIM signing in your email provider dashboard. Add the provided CNAME records to your DNS.

### DMARC
Start with monitoring mode:
```
v=DMARC1; p=none; rua=mailto:dmarc@chatroom.example.com; ruf=mailto:dmarc@chatroom.example.com; fo=1
```

After verifying alignment, move to quarantine/reject:
```
v=DMARC1; p=quarantine; rua=mailto:dmarc@chatroom.example.com; fo=1
```

### BIMI (Optional)
For brand recognition in supported clients:
1. Register trademarked logo
2. Obtain VMC (Verified Mark Certificate)
3. Add BIMI DNS record pointing to SVG logo

## Email Templates

### Design Principles

- **Plain text + HTML multipart**: All templates include both formats
- **Responsive**: Mobile-first, max 600px width
- **Accessible**: Semantic HTML, alt text, sufficient contrast
- **Minimal tracking**: No open/click tracking pixels (privacy-first)
- **Clear branding**: Consistent colors, logo, sender identity

### Template Variables

| Template | Variables |
|----------|-----------|
| `VerificationCode` | `{code}`, `{frontendBaseUrl}` |
| `PasswordReset` | `{resetLink}`, `{frontendBaseUrl}` |
| `PasswordChanged` | `{frontendBaseUrl}` |
| `SignupLink` | `{signupLink}`, `{frontendBaseUrl}`, `{ttlMinutes}` |

| `ExistingAccountNotice` | `{frontendBaseUrl}` |

### Fragment-Based Links

**Critical**: Password reset and signup links use URL fragments (`#token=`) not query strings (`?token=`).

```
https://app.chatroom.example.com/reset-password#token=abc123
https://app.chatroom.example.com/complete-signup#token=abc123
```

**Why**: Fragments are never sent to servers, preventing token leakage in:
- Server access logs
- Referer headers when clicking links
- Browser history sync

**Email client caveat**: Some email providers rewrite links. Templates include fallback instructions to copy the full link manually.

## Rate Limiting & Abuse Prevention

### Per-Email Limits
- Verification codes: 5 per 15 min, 5 per hour
- Password reset: 1 per 60 sec, 5 per 24 hours
- Signup links: 4 per 24 hours, 30 sec cooldown

### Per-IP Limits
- Signup: 40 per 24 hours
- Distinct emails per IP per hour: 10

### Enforcement
- All limits enforced before email send
- Identical responses returned regardless of account existence (prevents enumeration)
- 429 responses include `retryAfterSeconds` for client-side backoff

## Testing

### Local Development
Use a local SMTP catcher (MailHog, smtp4dev) or provider sandbox mode.

```json
{
  "Email": {
    "SmtpHost": "localhost",
    "SmtpPort": 1025,
    "SmtpUsername": "",
    "SmtpPassword": "",
    "FromEmail": "test@local"
  }
}
```

### Deliverability Testing
1. **Spam score**: Use mail-tester.com or GlockApps
2. **Inbox placement**: Test with seed lists across providers (Gmail, Outlook, Yahoo, Apple Mail)
3. **Rendering**: Test with Litmus or Email on Acid
4. **Authentication**: Verify SPF/DKIM/DMARC with `dig` or online tools

### Test Checklist
- [ ] Verification code email renders correctly
- [ ] Reset link works (fragment preserved)
- [ ] Signup link works (fragment preserved)
- [ ] Password changed notification received
- [ ] Existing account notice doesn't leak info
- [ ] Rate limits return 429 with retryAfterSeconds
- [ ] Unsubscribe not required (transactional)

## Monitoring

### Key Metrics
- **Delivery rate**: > 99%
- **Bounce rate**: < 1% (hard bounces should trigger suppression)
- **Complaint rate**: < 0.1%
- **Open rate**: N/A (no tracking)
- **Click rate**: N/A (no tracking)

### Alerts
- Spike in bounces/complaints
- Delivery rate drop
- SMTP connection failures
- Queue backlog growth

## Troubleshooting

### Emails not arriving
1. Check SMTP logs for rejections
2. Verify SPF/DKIM alignment
3. Check recipient spam/junk folders
4. Test with mail-tester.com

### Links not working
1. Verify `FrontendBaseUrl` is correct (no trailing slash)
2. Check fragment preservation in email client
3. Test with multiple providers (Gmail, Outlook, Apple Mail)

### High spam complaints
1. Ensure transactional-only (no marketing)
2. Add List-Unsubscribe header (optional for transactional)
3. Review template content for spam triggers
4. Check IP/domain reputation

## Security Considerations

- **No sensitive data in emails**: Tokens are high-entropy, single-use, short-lived
- **Token storage**: Only SHA-256 hashes stored in database
- **Token invalidation**: On use, expiry, or superseded by newer token
- **No enumeration**: Identical responses for existing/non-existing accounts
- **Rate limiting**: Multiple layers (per-email, per-IP, global)

## Provider-Specific Notes

### SendGrid
- Enable "Transactional Email" template engine or use raw HTML
- Disable click tracking: Settings > Tracking > Click Tracking = OFF
- Use dedicated IP for high volume

### Mailgun
- Configure route for bounce/complaint webhooks
- Use "Sending Domain" for DKIM/SPF management
- Enable "Track Opens" = NO

### Postmark
- Transactional-only by default (ideal)
- Message streams for separation
- Built-in bounce/complaint handling

### Amazon SES
- Move out of sandbox for production
- Configure configuration sets for event publishing
- Use dedicated configuration set for transactional emails

## Signup link exposure response

Signup completion links contain a 32-byte random token. The API stores only its
SHA-256 hash, accepts it for 30 minutes by default, and marks it used when
signup completes. Starting another signup request for the same normalized
email marks earlier unused signup tokens as used. Email validation alone does
not consume a token.

If a pending signup link is exposed, identify its recipient through approved
account-support records without copying the token into tickets or logs. Ask
that recipient to start signup again; the new request invalidates the earlier
unused link. If the recipient cannot be identified, do not guess or invalidate
another person's request. The link expires automatically after its configured
TTL. There is no targeted administrative invalidation endpoint documented for
an unknown request.

The development console email sender logs delivery metadata only. Email bodies
and completion URLs must not be sent to application logs or tracked debug
files. If a link was committed, deleting the working-tree artifact does not
remove the historical copies; coordinate repository-history cleanup with all
repository owners and hosting administrators. This repository does not rewrite
history or contact remotes as part of ordinary remediation.
