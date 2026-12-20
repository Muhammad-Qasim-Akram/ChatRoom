using ChatRoom.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ChatRoom.Api.Data.Configurations;

// ---------------------------------------------------------------------------
// Fluent API configuration.
// In Django, model field definitions (max_length, unique, indexes, on_delete)
// live in models.py. In EF Core the equivalent is these IEntityTypeConfiguration
// classes. We map every table/column to the exact Django name so the schema is
// 1:1 with the old backend.
// ---------------------------------------------------------------------------

public class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> b)
    {
        b.ToTable("auth_user");                 // Django's built-in user table
        b.HasKey(u => u.Id);
        b.Property(u => u.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(u => u.Password).HasColumnName("password").HasMaxLength(128);
        b.Property(u => u.LastLogin).HasColumnName("last_login");
        b.Property(u => u.IsSuperuser).HasColumnName("is_superuser");
        b.Property(u => u.Username).HasColumnName("username").HasMaxLength(150);
        b.Property(u => u.FirstName).HasColumnName("first_name").HasMaxLength(150);
        b.Property(u => u.LastName).HasColumnName("last_name").HasMaxLength(150);
        b.Property(u => u.Email).HasColumnName("email").HasMaxLength(254);
        b.Property(u => u.IsStaff).HasColumnName("is_staff");
        b.Property(u => u.IsActive).HasColumnName("is_active");
        b.Property(u => u.DateJoined).HasColumnName("date_joined");
        b.Property(u => u.EmailVerifiedAt).HasColumnName("email_verified_at");
        b.Property(u => u.NormalizedUsername).HasColumnName("normalized_username").HasMaxLength(150);
        b.Property(u => u.NormalizedEmail).HasColumnName("normalized_email").HasMaxLength(254);
        b.Property(u => u.DisplayName).HasColumnName("display_name").HasMaxLength(40);
        b.Property(u => u.AvatarFileId).HasColumnName("avatar_file_id");
        b.Property(u => u.LastSeenAt).HasColumnName("last_seen_at");
        b.Property(u => u.UsernameChangedAt).HasColumnName("username_changed_at");
        b.Property(u => u.TokenVersion).HasColumnName("token_version").HasDefaultValue(1);

        b.HasIndex(u => u.Username).IsUnique();  // Django unique username
        b.HasIndex(u => u.NormalizedUsername).IsUnique().HasDatabaseName("IX_auth_user_normalized_username");
        b.HasIndex(u => u.NormalizedEmail).IsUnique().HasDatabaseName("IX_auth_user_normalized_email");

        b.HasOne(u => u.Settings)
            .WithOne(s => s.User)
            .HasForeignKey<UserSettings>(s => s.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class UserProfileConfiguration : IEntityTypeConfiguration<UserProfile>
{
    public void Configure(EntityTypeBuilder<UserProfile> b)
    {
        b.ToTable("chat_userprofile");
        b.HasKey(p => p.Id);
        b.Property(p => p.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(p => p.UserId).HasColumnName("user_id");
        b.Property(p => p.Bio).HasColumnName("bio").HasMaxLength(200);
        b.Property(p => p.AvatarUrl).HasColumnName("avatar_url").HasMaxLength(200);
        b.Property(p => p.IsOnline).HasColumnName("is_online");
        b.Property(p => p.LastSeen).HasColumnName("last_seen");

        // One-to-one: UserProfile.User <-> User.Profile (Django OneToOneField).
        b.HasOne(p => p.User)
            .WithOne(u => u.Profile)
            .HasForeignKey<UserProfile>(p => p.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        b.HasIndex(p => p.UserId).IsUnique();    // OneToOne => unique FK
    }
}

public class UserSettingsConfiguration : IEntityTypeConfiguration<UserSettings>
{
    public void Configure(EntityTypeBuilder<UserSettings> b)
    {
        b.ToTable("user_settings");
        b.HasKey(s => s.UserId);
        b.Property(s => s.UserId).HasColumnName("user_id");
        b.Property(s => s.Discoverable).HasColumnName("discoverable").HasDefaultValue(true);
        b.Property(s => s.AddToGroups).HasColumnName("add_to_groups").HasMaxLength(20).HasDefaultValue("contacts");
        b.Property(s => s.RequireMessageApproval).HasColumnName("require_message_approval").HasDefaultValue(true);
        b.Property(s => s.ShowOnline).HasColumnName("show_online").HasDefaultValue(true);
        b.Property(s => s.ReadReceipts).HasColumnName("read_receipts").HasDefaultValue(true);
        b.Property(s => s.NotifySounds).HasColumnName("notify_sounds").HasDefaultValue(true);
        b.Property(s => s.NotifyDesktop).HasColumnName("notify_desktop").HasDefaultValue(false);
        b.Property(s => s.NotifyMentionsOnly).HasColumnName("notify_mentions_only").HasDefaultValue(false);
        b.Property(s => s.AutoDownloadMedia).HasColumnName("auto_download_media").HasDefaultValue(true);
        b.Property(s => s.Theme).HasColumnName("theme").HasMaxLength(20).HasDefaultValue("system");
        b.Property(s => s.RobotEnabled).HasColumnName("robot_enabled").HasDefaultValue(true);
        b.Property(s => s.UpdatedAt).HasColumnName("updated_at");

        b.HasOne(s => s.User)
            .WithOne(u => u.Settings)
            .HasForeignKey<UserSettings>(s => s.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class RoomConfiguration : IEntityTypeConfiguration<Room>
{
    public void Configure(EntityTypeBuilder<Room> b)
    {
        b.ToTable("chat_room");
        b.HasKey(r => r.Id);
        b.Property(r => r.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(r => r.Name).HasColumnName("name").HasMaxLength(100);
        b.Property(r => r.Slug).HasColumnName("slug").HasMaxLength(50);
        b.Property(r => r.CreatedAt).HasColumnName("created_at");
        b.Property(r => r.RoomType).HasColumnName("room_type").HasMaxLength(20).HasDefaultValue("public");
        b.Property(r => r.PairKey).HasColumnName("pair_key").HasMaxLength(64);
        b.Property(r => r.CreatedBy).HasColumnName("created_by");
        
        // Step 3: Description and tags
        b.Property(r => r.Description).HasColumnName("description").HasMaxLength(200);
        b.Property(r => r.Tags).HasColumnName("tags"); // Comma-separated, unbounded but validated in app
        b.Property(r => r.AvatarFileId).HasColumnName("avatar_file_id");

        // Room avatar → stored_files (SetNull so removing the avatar clears the column).
        b.HasOne(r => r.AvatarFile)
            .WithMany()
            .HasForeignKey(r => r.AvatarFileId)
            .OnDelete(DeleteBehavior.SetNull);
        
        // Step 3: Last message tracking
        b.Property(r => r.LastMessageId).HasColumnName("last_message_id");
        b.Property(r => r.LastMessageAt).HasColumnName("last_message_at");

        b.HasIndex(r => r.Name).IsUnique();      // Django unique name
        b.HasIndex(r => r.Slug).IsUnique();      // Django unique slug
        b.HasIndex(r => r.LastMessageAt);        // Step 3: For sorting room list by recent activity

        // Only one direct room per pair: unique on pair_key, but ONLY for direct rows.
        // The filter means the many non-direct rows (pair_key = null) are ignored.
        b.HasIndex(r => r.PairKey)
            .IsUnique()
            .HasFilter("room_type = 'direct'")
            .HasDatabaseName("IX_chat_room_pair_key_direct");

        // Step 3: Explicit RoomMember join entity (replaces implicit M2M)
        b.HasMany(r => r.RoomMembers)
            .WithOne(rm => rm.Room)
            .HasForeignKey(rm => rm.RoomId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class RoomMemberConfiguration : IEntityTypeConfiguration<RoomMember>
{
    public void Configure(EntityTypeBuilder<RoomMember> b)
    {
        b.ToTable("chat_room_members");
        b.HasKey(rm => new { rm.RoomId, rm.UserId });
        
        b.Property(rm => rm.RoomId).HasColumnName("room_id");
        b.Property(rm => rm.UserId).HasColumnName("user_id");
        b.Property(rm => rm.Role).HasColumnName("role").HasMaxLength(20).HasDefaultValue("member");
        b.Property(rm => rm.JoinedAt).HasColumnName("joined_at");
        b.Property(rm => rm.LastReadMessageId).HasColumnName("last_read_message_id");
        b.Property(rm => rm.MutedUntil).HasColumnName("muted_until");

        b.HasOne(rm => rm.Room)
            .WithMany(r => r.RoomMembers)
            .HasForeignKey(rm => rm.RoomId)
            .OnDelete(DeleteBehavior.Cascade);

        b.HasOne(rm => rm.User)
            .WithMany(u => u.RoomMembers)
            .HasForeignKey(rm => rm.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // Index for user's rooms lookup
        b.HasIndex(rm => rm.UserId);
    }
}

public class MessageConfiguration : IEntityTypeConfiguration<Message>
{
    public void Configure(EntityTypeBuilder<Message> b)
    {
        b.ToTable("chat_message");
        b.HasKey(m => m.Id);
        b.Property(m => m.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(m => m.RoomId).HasColumnName("room_id");
        b.Property(m => m.SenderId).HasColumnName("sender_id");
        b.Property(m => m.Content).HasColumnName("content");   // Django TextField -> unbounded text
        b.Property(m => m.Timestamp).HasColumnName("timestamp");
        b.Property(m => m.MessageType).HasColumnName("message_type").HasMaxLength(20).HasDefaultValue("text");
        b.Property(m => m.CallId).HasColumnName("call_id");

        // Reply quoting: nullable self-FK to the parent message. On delete of the
        // parent, orphaned replies keep their text but lose the link.
        b.Property(m => m.ReplyToId).HasColumnName("reply_to_id");
        b.HasOne(m => m.ReplyTo)
            .WithMany()
            .HasForeignKey(m => m.ReplyToId)
            .OnDelete(DeleteBehavior.SetNull);

        // Step 3: Indexes for pagination and unread counts
        b.HasIndex(m => new { m.RoomId, m.Id }).HasDatabaseName("IX_chat_message_room_id_id");
        b.HasIndex(m => new { m.RoomId, m.Timestamp }).HasDatabaseName("IX_chat_message_room_id_timestamp");

        // Phase 2: idempotent sends. Partial unique index (room, sender, client_msg_id).
        b.Property(m => m.ClientMsgId).HasColumnName("client_msg_id").HasMaxLength(64);
        b.HasIndex(m => new { m.RoomId, m.SenderId, m.ClientMsgId })
            .IsUnique()
            .HasFilter("\"client_msg_id\" IS NOT NULL")
            .HasDatabaseName("uq_chat_message_room_sender_client_msg_id");

        b.HasOne(m => m.Room)
            .WithMany(r => r.Messages)
            .HasForeignKey(m => m.RoomId)
            .OnDelete(DeleteBehavior.Cascade);

        b.HasOne(m => m.Sender)
            .WithMany(u => u.Messages)
            .HasForeignKey(m => m.SenderId)
            .OnDelete(DeleteBehavior.Cascade);

        b.HasOne(m => m.Call)
            .WithMany()
            .HasForeignKey(m => m.CallId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public class CallConfiguration : IEntityTypeConfiguration<Call>
{
    public void Configure(EntityTypeBuilder<Call> b)
    {
        b.ToTable("calls");
        b.HasKey(c => c.Id);
        b.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(c => c.RoomId).HasColumnName("room_id");
        b.Property(c => c.Status).HasColumnName("status").HasMaxLength(20);
        b.Property(c => c.Type).HasColumnName("type").HasMaxLength(10);
        b.Property(c => c.StartedBy).HasColumnName("started_by");
        b.Property(c => c.StartedAt).HasColumnName("started_at");
        b.Property(c => c.AnsweredAt).HasColumnName("answered_at");
        b.Property(c => c.EndedAt).HasColumnName("ended_at");
        b.Property(c => c.EndReason).HasColumnName("end_reason").HasMaxLength(40);
        b.Property(c => c.WarningSentAt).HasColumnName("warning_sent_at");

        b.HasOne(c => c.Room).WithMany().HasForeignKey(c => c.RoomId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(c => c.Starter).WithMany().HasForeignKey(c => c.StartedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(c => new { c.RoomId, c.StartedAt });
        b.HasIndex(c => c.Status);
        b.HasIndex(c => c.RoomId)
            .IsUnique()
            .HasFilter("status IN ('ringing', 'active')")
            .HasDatabaseName("IX_calls_room_active");
    }
}

public class CallParticipantConfiguration : IEntityTypeConfiguration<CallParticipant>
{
    public void Configure(EntityTypeBuilder<CallParticipant> b)
    {
        b.ToTable("call_participants");
        b.HasKey(p => new { p.CallId, p.UserId });
        b.Property(p => p.CallId).HasColumnName("call_id");
        b.Property(p => p.UserId).HasColumnName("user_id");
        b.Property(p => p.Status).HasColumnName("status").HasMaxLength(20);
        b.Property(p => p.InvitedAt).HasColumnName("invited_at");
        b.Property(p => p.AnsweredAt).HasColumnName("answered_at");
        b.Property(p => p.ConnectedAt).HasColumnName("connected_at");
        b.Property(p => p.DisconnectedAt).HasColumnName("disconnected_at");
        b.Property(p => p.ConnectedSeconds).HasColumnName("connected_seconds");
        b.Property(p => p.RemovedAt).HasColumnName("removed_at");
        b.Property(p => p.RemovedBy).HasColumnName("removed_by");

        b.HasOne(p => p.Call).WithMany(c => c.Participants).HasForeignKey(p => p.CallId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(p => p.User).WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(p => p.UserId)
            .IsUnique()
            .HasFilter("status IN ('ringing', 'joined')")
            .HasDatabaseName("IX_call_participants_user_active");
        b.HasIndex(p => new { p.CallId, p.Status });
    }
}

public class CallUsageConfiguration : IEntityTypeConfiguration<CallUsage>
{
    public void Configure(EntityTypeBuilder<CallUsage> b)
    {
        b.ToTable("call_usage");
        b.HasKey(u => new { u.UserId, u.MonthUtc });
        b.Property(u => u.UserId).HasColumnName("user_id");
        b.Property(u => u.MonthUtc).HasColumnName("month_utc").HasColumnType("date");
        b.Property(u => u.ParticipantMinutes).HasColumnName("participant_minutes").HasPrecision(18, 3);
        b.HasOne(u => u.User).WithMany().HasForeignKey(u => u.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class MessageReactionConfiguration : IEntityTypeConfiguration<MessageReaction>
{
    public void Configure(EntityTypeBuilder<MessageReaction> b)
    {
        b.ToTable("chat_messagereaction");
        b.HasKey(r => r.Id);
        b.Property(r => r.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(r => r.MessageId).HasColumnName("message_id");
        b.Property(r => r.UserId).HasColumnName("user_id");
        b.Property(r => r.Emoji).HasColumnName("emoji").HasMaxLength(10);
        b.Property(r => r.CreatedAt).HasColumnName("created_at");

        b.HasOne(r => r.Message)
            .WithMany(m => m.Reactions)
            .HasForeignKey(r => r.MessageId)
            .OnDelete(DeleteBehavior.Cascade);

        b.HasOne(r => r.User)
            .WithMany(u => u.Reactions)
            .HasForeignKey(r => r.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // Django unique_together = (message, user, emoji)
        b.HasIndex(r => new { r.MessageId, r.UserId, r.Emoji }).IsUnique();
    }
}

public class UserHiddenMessageConfiguration : IEntityTypeConfiguration<UserHiddenMessage>
{
    public void Configure(EntityTypeBuilder<UserHiddenMessage> b)
    {
        b.ToTable("user_hidden_messages");
        b.HasKey(h => new { h.UserId, h.MessageId });
        b.Property(h => h.UserId).HasColumnName("user_id");
        b.Property(h => h.MessageId).HasColumnName("message_id");

        b.HasOne(h => h.User)
            .WithMany()
            .HasForeignKey(h => h.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        b.HasOne(h => h.Message)
            .WithMany()
            .HasForeignKey(h => h.MessageId)
            .OnDelete(DeleteBehavior.Cascade);

        b.HasIndex(h => h.MessageId).HasDatabaseName("ix_user_hidden_messages_message_id");
    }
}

public class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> b)
    {
        b.ToTable("chat_notification");
        b.HasKey(n => n.Id);
        b.Property(n => n.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(n => n.RecipientId).HasColumnName("recipient_id");
        b.Property(n => n.SenderId).HasColumnName("sender_id");
        b.Property(n => n.NotifType).HasColumnName("notif_type").HasMaxLength(30);
        // Phase 3C: canonical type + jsonb payload + actor + read_at (kept in sync
        // with is_read by NotificationsService; backfilled in the migration).
        b.Property(n => n.Type).HasColumnName("type").HasMaxLength(30).HasDefaultValue("message");
        b.Property(n => n.Payload).HasColumnName("payload").HasColumnType("jsonb");
        b.Property(n => n.ActorId).HasColumnName("actor_id");
        b.Property(n => n.ReadAt).HasColumnName("read_at");
        b.Property(n => n.Preview).HasColumnName("preview").HasMaxLength(200);
        b.Property(n => n.RoomId).HasColumnName("room_id");
        b.Property(n => n.IsRead).HasColumnName("is_read");
        b.Property(n => n.CreatedAt).HasColumnName("created_at");

        b.HasOne(n => n.Actor)
            .WithMany()
            .HasForeignKey(n => n.ActorId)
            .OnDelete(DeleteBehavior.SetNull);

        b.HasOne(n => n.Recipient)
            .WithMany(u => u.Notifications)
            .HasForeignKey(n => n.RecipientId)
            .OnDelete(DeleteBehavior.Cascade);

        b.HasOne(n => n.Sender)
            .WithMany(u => u.SentNotifications)
            .HasForeignKey(n => n.SenderId)
            .OnDelete(DeleteBehavior.Cascade);

        // Django sets room as nullable (null=True, blank=True).
        b.HasOne(n => n.Room)
            .WithMany(r => r.Notifications)
            .HasForeignKey(n => n.RoomId)
            .OnDelete(DeleteBehavior.Cascade);

        b.HasIndex(n => new { n.RecipientId, n.CreatedAt });
        b.HasIndex(n => new { n.RecipientId, n.Type, n.IsRead });
    }
}

public class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> b)
    {
        b.ToTable("refresh_tokens");             // NEW table (not in Django)
        b.HasKey(t => t.Id);
        b.Property(t => t.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(t => t.UserId).HasColumnName("user_id");
        b.Property(t => t.TokenHash).HasColumnName("token_hash").HasMaxLength(64);
        b.Property(t => t.FamilyId).HasColumnName("family_id");
        b.Property(t => t.ExpiresAt).HasColumnName("expires_at");
        b.Property(t => t.RevokedAt).HasColumnName("revoked_at");
        b.Property(t => t.ReplacedByHash).HasColumnName("replaced_by_hash").HasMaxLength(64);
        b.Property(t => t.CreatedAt).HasColumnName("created_at");
        b.Property(t => t.Ip).HasColumnName("ip").HasMaxLength(45);
        b.Property(t => t.UserAgent).HasColumnName("user_agent").HasMaxLength(512);

        b.HasOne(t => t.User)
            .WithMany(u => u.RefreshTokens)
            .HasForeignKey(t => t.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        b.HasIndex(t => t.TokenHash).IsUnique(); // fast lookup + no duplicates
        b.HasIndex(t => t.FamilyId);             // family revocation lookups
        b.HasIndex(t => new { t.UserId, t.Ip }); // for device list queries
    }
}

public class EmailTokenConfiguration : IEntityTypeConfiguration<EmailToken>
{
    public void Configure(EntityTypeBuilder<EmailToken> b)
    {
        b.ToTable("email_tokens");
        b.HasKey(t => t.Id);
        b.Property(t => t.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(t => t.UserId).HasColumnName("user_id");
        b.Property(t => t.Purpose).HasColumnName("purpose");
        b.Property(t => t.TokenHash).HasColumnName("token_hash").HasMaxLength(64);
        b.Property(t => t.ExpiresAt).HasColumnName("expires_at");
        b.Property(t => t.UsedAt).HasColumnName("used_at");
        b.Property(t => t.Attempts).HasColumnName("attempts");
        b.Property(t => t.CreatedAt).HasColumnName("created_at");

        b.HasOne(t => t.User)
            .WithMany(u => u.EmailTokens)
            .HasForeignKey(t => t.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        b.HasIndex(t => new { t.UserId, t.Purpose });
        b.HasIndex(t => t.TokenHash).IsUnique();
    }
}

public class SignupRequestConfiguration : IEntityTypeConfiguration<SignupRequest>
{
    public void Configure(EntityTypeBuilder<SignupRequest> b)
    {
        b.ToTable("signup_requests");
        b.HasKey(s => s.Id);
        b.Property(s => s.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(s => s.EmailNormalized).HasColumnName("email_normalized").HasMaxLength(254);
        b.Property(s => s.TokenHash).HasColumnName("token_hash").HasMaxLength(64);
        b.Property(s => s.ExpiresAt).HasColumnName("expires_at");
        b.Property(s => s.UsedAt).HasColumnName("used_at");
        b.Property(s => s.CreatedAt).HasColumnName("created_at");
        b.Property(s => s.Ip).HasColumnName("ip").HasMaxLength(45);
        b.Property(s => s.Outcome).HasColumnName("outcome");

        b.HasIndex(s => new { s.EmailNormalized, s.CreatedAt });
        b.HasIndex(s => s.TokenHash).IsUnique().HasFilter("token_hash IS NOT NULL");
    }
}

// ---- file sharing (new tables, not in Django) ----

public class StoredFileConfiguration : IEntityTypeConfiguration<StoredFile>
{
    public void Configure(EntityTypeBuilder<StoredFile> b)
    {
        b.ToTable("stored_files");
        b.HasKey(f => f.Id);
        b.Property(f => f.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(f => f.Sha256).HasColumnName("sha256").HasMaxLength(64);
        b.Property(f => f.Size).HasColumnName("size");
        b.Property(f => f.DetectedMime).HasColumnName("detected_mime").HasMaxLength(100);
        b.Property(f => f.StorageKey).HasColumnName("storage_key").HasMaxLength(255);
        b.Property(f => f.Status).HasColumnName("status").HasMaxLength(20).HasDefaultValue("pending");
        b.Property(f => f.RefCount).HasColumnName("ref_count").HasDefaultValue(0);
        b.Property(f => f.ZeroSince).HasColumnName("zero_since");
        b.Property(f => f.CreatedAt).HasColumnName("created_at");

        // Only ONE verified file per (sha256, size): the partial index ignores pending/rejected
        // rows, so many unverified rows may share a hash but only one verified row can exist.
        b.HasIndex(f => new { f.Sha256, f.Size })
            .IsUnique()
            .HasFilter("status = 'verified'")
            .HasDatabaseName("IX_stored_files_sha256_size_verified");
    }
}

public class MessageAttachmentConfiguration : IEntityTypeConfiguration<MessageAttachment>
{
    public void Configure(EntityTypeBuilder<MessageAttachment> b)
    {
        b.ToTable("message_attachments");
        b.HasKey(a => a.Id);
        b.Property(a => a.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(a => a.MessageId).HasColumnName("message_id");
        b.Property(a => a.FileId).HasColumnName("file_id");
        b.Property(a => a.OriginalName).HasColumnName("original_name").HasMaxLength(255);
        b.Property(a => a.Kind).HasColumnName("kind").HasMaxLength(10).HasDefaultValue("file");
        // Phase 4: voice metadata JSON (jsonb on Postgres, text on SQLite).
        b.Property(a => a.Meta).HasColumnName("meta").HasColumnType("jsonb");
        b.Property(a => a.Width).HasColumnName("width");
        b.Property(a => a.Height).HasColumnName("height");
        b.Property(a => a.ThumbnailFileId).HasColumnName("thumbnail_file_id");

        // Cascade only from the message; a stored file is removed by ref_count, not by cascade
        // (Restrict) so deleting one attachment can't wipe a file another message still uses.
        b.HasOne(a => a.Message)
            .WithMany()
            .HasForeignKey(a => a.MessageId)
            .OnDelete(DeleteBehavior.Cascade);

        b.HasOne(a => a.File)
            .WithMany(f => f.Attachments)
            .HasForeignKey(a => a.FileId)
            .OnDelete(DeleteBehavior.Restrict);

        b.HasOne(a => a.ThumbnailFile)
            .WithMany()
            .HasForeignKey(a => a.ThumbnailFileId)
            .OnDelete(DeleteBehavior.Restrict);

        b.HasIndex(a => a.MessageId);
    }
}

public class FileUploadConfiguration : IEntityTypeConfiguration<FileUpload>
{
    public void Configure(EntityTypeBuilder<FileUpload> b)
    {
        b.ToTable("file_uploads");
        b.HasKey(u => u.Id);
        b.Property(u => u.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(u => u.UserId).HasColumnName("user_id");
        b.Property(u => u.RoomId).HasColumnName("room_id");
        b.Property(u => u.StorageKey).HasColumnName("storage_key").HasMaxLength(255);
        b.Property(u => u.StorageUploadId).HasColumnName("storage_upload_id");
        b.Property(u => u.OriginalName).HasColumnName("original_name").HasMaxLength(255);
        b.Property(u => u.Sha256).HasColumnName("sha256").HasMaxLength(64);
        b.Property(u => u.Size).HasColumnName("size");
        b.Property(u => u.DetectedMime).HasColumnName("detected_mime").HasMaxLength(100);
        b.Property(u => u.Status).HasColumnName("status").HasMaxLength(20).HasDefaultValue("pending");
        b.Property(u => u.FileId).HasColumnName("file_id");
        b.Property(u => u.CreatedAt).HasColumnName("created_at");

        b.HasOne(u => u.User)
            .WithMany()
            .HasForeignKey(u => u.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        b.HasOne(u => u.Room)
            .WithMany()
            .HasForeignKey(u => u.RoomId)
            .OnDelete(DeleteBehavior.Cascade);

        // Cleanup scans by age; per-user quota sums by user.
        b.HasIndex(u => new { u.UserId, u.Status });
        b.HasIndex(u => u.CreatedAt);
    }
}

public class PasswordResetRequestConfiguration : IEntityTypeConfiguration<PasswordResetRequest>
{
    public void Configure(EntityTypeBuilder<PasswordResetRequest> b)
    {
        b.ToTable("password_reset_requests");
        b.HasKey(p => p.Id);
        b.Property(p => p.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(p => p.EmailNormalized).HasColumnName("email_normalized").HasMaxLength(254);
        b.Property(p => p.Ip).HasColumnName("ip").HasMaxLength(45);
        b.Property(p => p.CreatedAt).HasColumnName("created_at");

        b.HasIndex(p => new { p.EmailNormalized, p.CreatedAt });
        b.HasIndex(p => new { p.Ip, p.CreatedAt });
    }
}

// Phase 3A: message_requests table; one pending request per ordered pair.
public class MessageRequestConfiguration : IEntityTypeConfiguration<MessageRequest>
{
    public void Configure(EntityTypeBuilder<MessageRequest> b)
    {
        b.ToTable("message_requests");
        b.HasKey(r => r.Id);
        b.Property(r => r.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(r => r.FromUserId).HasColumnName("from_user_id");
        b.Property(r => r.ToUserId).HasColumnName("to_user_id");
        b.Property(r => r.Status).HasColumnName("status").HasMaxLength(20).HasDefaultValue("pending");
        b.Property(r => r.FirstMessage).HasColumnName("first_message").HasMaxLength(300);
        b.Property(r => r.CreatedAt).HasColumnName("created_at");
        b.Property(r => r.ExpiresAt).HasColumnName("expires_at");
        b.Property(r => r.RespondedAt).HasColumnName("responded_at");

        b.HasOne(r => r.FromUser).WithMany().HasForeignKey(r => r.FromUserId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(r => r.ToUser).WithMany().HasForeignKey(r => r.ToUserId).OnDelete(DeleteBehavior.Cascade);

        b.HasIndex(r => new { r.FromUserId, r.ToUserId })
            .IsUnique()
            .HasFilter("status = 'pending'")
            .HasDatabaseName("uq_message_requests_pending_pair");
        b.HasIndex(r => new { r.ToUserId, r.Status });
        b.HasIndex(r => r.ExpiresAt);
    }
}

// Phase 3B: user_blocks + reports tables.
public class UserBlockConfiguration : IEntityTypeConfiguration<UserBlock>
{
    public void Configure(EntityTypeBuilder<UserBlock> b)
    {
        b.ToTable("user_blocks");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(x => x.BlockerId).HasColumnName("blocker_id");
        b.Property(x => x.BlockedId).HasColumnName("blocked_id");
        b.Property(x => x.CreatedAt).HasColumnName("created_at");

        b.HasOne(x => x.Blocker).WithMany().HasForeignKey(x => x.BlockerId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Blocked).WithMany().HasForeignKey(x => x.BlockedId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.BlockerId, x.BlockedId }).IsUnique().HasDatabaseName("uq_user_blocks_pair");
    }
}

public class ReportConfiguration : IEntityTypeConfiguration<Report>
{
    public void Configure(EntityTypeBuilder<Report> b)
    {
        b.ToTable("reports");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedOnAdd();
        b.Property(x => x.ReporterId).HasColumnName("reporter_id");
        b.Property(x => x.TargetUserId).HasColumnName("target_user_id");
        b.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(30);
        b.Property(x => x.Details).HasColumnName("details").HasMaxLength(500);
        b.Property(x => x.MessageId).HasColumnName("message_id");
        b.Property(x => x.CreatedAt).HasColumnName("created_at");

        b.HasOne(x => x.Reporter).WithMany().HasForeignKey(x => x.ReporterId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.TargetUser).WithMany().HasForeignKey(x => x.TargetUserId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Message).WithMany().HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => new { x.ReporterId, x.CreatedAt });
    }
}