# Profile & Settings API

## Overview

The Profile & Settings system provides user profile management, privacy controls, and notification preferences. All settings are enforced server-side via the `IPrivacyPolicy` service.

## User Profile

### User Entity Fields (auth_user table)

| Field | Type | Description |
|-------|------|-------------|
| `display_name` | string(40) | Display name (falls back to username) |
| `avatar_file_id` | bigint | FK to `stored_files` for avatar |
| `last_seen_at` | timestamp | Last activity timestamp |
| `username_changed_at` | timestamp | Last username change (30-day limit) |

### UserSettings Entity (user_settings table)

| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `discoverable` | boolean | true | Appear in user search |
| `add_to_groups` | string | "contacts" | Who can add to groups: `everyone`, `contacts`, `nobody` |
| `require_message_approval` | boolean | false | Require approval for direct messages |
| `show_online` | boolean | true | Show online status to others |
| `read_receipts` | boolean | true | Send read receipts |
| `notify_sounds` | boolean | true | Play notification sounds |
| `notify_desktop` | boolean | false | Show desktop notifications |
| `notify_mentions_only` | boolean | false | Only notify for mentions |
| `theme` | string | "system" | UI theme: `system`, `light`, `dark` |
| `updated_at` | timestamp | now | Last settings update |

## API Endpoints

### Profile

| Method | Endpoint | Description |
|--------|----------|-------------|
| GET | `/api/chat/profile/me` | Get current user's profile |
| PATCH | `/api/chat/profile/me` | Update current user's profile |
| DELETE | `/api/chat/profile/me/avatar` | Delete current user's avatar |
| GET | `/api/chat/profile/{username}` | Get user profile (legacy) |
| PUT/PATCH | `/api/chat/profile/{username}` | Update profile (legacy, own only) |

#### GET /api/chat/profile/me
Returns `UserProfileDto`:
```json
{
  "username": "alice",
  "email": "alice@example.com",  // only for self
  "display_name": "Alice",
  "bio": "Hello world",
  "avatar_url": "thumb_abc123",
  "is_online": true,
  "last_seen": "2026-12-10T12:00:00Z"
}
```

#### PATCH /api/chat/profile/me
Request (`UpdateProfileRequest`):
```json
{
  "display_name": "Alice",      // 1-40 chars, no control chars
  "username": "alice_new",      // 3-24 chars, alphanumeric + underscore
  "bio": "New bio",             // max 90 chars
  "avatar_file_id": 123,        // must be owned image < 5MB
  "avatar_url": "http://..."    // legacy, stored in UserProfile
}
```
- Username change limited to once per 30 days
- Returns 409 if username taken
- Returns 400 for validation errors

#### DELETE /api/chat/profile/me/avatar
Removes avatar, decrements ref count on old file.

### Settings

| Method | Endpoint | Description |
|--------|----------|-------------|
| GET | `/api/chat/settings` | Get current user's settings |
| PUT | `/api/chat/settings` | Update current user's settings |

#### GET /api/chat/settings
Returns `UserSettingsDto`:
```json
{
  "discoverable": true,
  "add_to_groups": "contacts",
  "require_message_approval": false,
  "show_online": true,
  "read_receipts": true,
  "notify_sounds": true,
  "notify_desktop": false,
  "notify_mentions_only": false,
  "theme": "system"
}
```

#### PUT /api/chat/settings
Request (`UpdateSettingsRequest`): all fields optional
```json
{
  "discoverable": false,
  "add_to_groups": "nobody",
  "require_message_approval": true,
  "show_online": false,
  "theme": "dark"
}
```
- Validates `add_to_groups` ∈ {everyone, contacts, nobody}
- Validates `theme` ∈ {system, light, dark}

### Avatar Download

| Method | Endpoint | Description |
|--------|----------|-------------|
| GET | `/api/files/avatars/{fileId}` | Download avatar file |

Accessible by any authenticated user if the file is referenced as someone's avatar.

### User Search

| Method | Endpoint | Description |
|--------|----------|-------------|
| GET | `/api/chat/rooms/search?query={prefix}` | Search users by username prefix |

Returns `UserSearchResultDto[]` (max 10):
```json
[
  { "id": 1, "username": "alice", "display_name": "Alice", "avatar_url": "thumb_abc123" }
]
```
- Minimum 2 characters
- Respects target's `discoverable` setting
- Exact username match always works
- Exact email match works for discoverable users
- Never returns email addresses

## Privacy Enforcement (IPrivacyPolicy)

Centralized in `PrivacyPolicy` class, used by:
- `RoomsService.CreateAsync` - direct room creation
- `RoomsService.AddMembersAsync` - group invites
- `RoomsService.SearchUsersAsync` - user search

### Rules

| Action | Check | Logic |
|--------|-------|-------|
| Find in search | `CanFindInSearchAsync` | If `discoverable=false`: only exact username match. Email exact match only if discoverable. |
| Add to group | `CanAddToGroupAsync` | `everyone` = allow; `contacts` = shared direct room; `nobody` = deny |
| Create direct room | `CanCreateDirectRoomAsync` | If `require_message_approval=true`: only contacts; else allow |
| See online status | `CanSeeOnlineAsync` | Self always sees; others only if `show_online=true` |

### Contacts Definition
Two users are "contacts" if they share a direct room (`RoomTypes.Direct`).

## Integration with Other Features

### Room Creation
- Direct rooms: enforces `require_message_approval` (403 `request_required` if not allowed)
- Group rooms: silently skips users who don't allow being added (`add_to_groups`)

### Room Members
- Member search uses `SearchUsersAsync` (privacy-aware)
- Online status in member lists gated by `show_online`

### Notifications
- Respects `notify_sounds`, `notify_desktop`, `notify_mentions_only`
- Read receipts respect `read_receipts`

## Database Migration

Migration: `20261210113241_AddProfileAndSettings` (initial)
Migration: `20261210133006_AddUsernameChangedAt` (added username_changed_at)

```sql
-- Added to auth_user
ALTER TABLE auth_user ADD COLUMN display_name VARCHAR(40) DEFAULT '';
ALTER TABLE auth_user ADD COLUMN avatar_file_id BIGINT;
ALTER TABLE auth_user ADD COLUMN last_seen_at TIMESTAMP;
ALTER TABLE auth_user ADD COLUMN username_changed_at TIMESTAMP;

-- Created user_settings table
CREATE TABLE user_settings (
  user_id BIGINT PRIMARY KEY REFERENCES auth_user(id) ON DELETE CASCADE,
  discoverable BOOLEAN DEFAULT true,
  add_to_groups VARCHAR(20) DEFAULT 'contacts',
  require_message_approval BOOLEAN DEFAULT false,
  show_online BOOLEAN DEFAULT true,
  read_receipts BOOLEAN DEFAULT true,
  notify_sounds BOOLEAN DEFAULT true,
  notify_desktop BOOLEAN DEFAULT false,
  notify_mentions_only BOOLEAN DEFAULT false,
  theme VARCHAR(20) DEFAULT 'system',
  updated_at TIMESTAMP DEFAULT NOW()
);
```

## Avatar Thumbnails

- Generated server-side via `IThumbnailService` (SkiaSharp)
- Triggered when setting `avatar_file_id` on profile
- 320px max dimension, WebP format, 80% quality
- Stored as separate `StoredFile` (verified, ref_count=1)
- `UserProfile.avatar_url` updated to thumbnail storage key
- Non-blocking (fire-and-forget background task)

## Testing

All integration tests pass (79/83, 4 PostgresConcurrencyTests skipped - require real PostgreSQL).

Key test scenarios:
- Profile update: own allowed, other user forbidden
- Settings update: all fields validated
- User search: respects discoverable, never returns email
- Direct room creation: enforces require_message_approval
- Group invites: enforces add_to_groups with silent skip
- Online status: gated by show_online