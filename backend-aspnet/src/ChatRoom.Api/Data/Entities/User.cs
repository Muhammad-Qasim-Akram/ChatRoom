namespace ChatRoom.Api.Data.Entities;
 
 // EF Core entity mapped to Django's built-in "auth_user" table.
 // In Django the user model lives in the app table "auth_user"; we keep the same
 // table + column names so the schema stays familiar and side-by-side comparable.
 // Column-to-property mapping is done in the Fluent API config (UserConfiguration).
 public class User
 {
     public long Id { get; set; }                  // "id"  (Django BigAutoField)
     public string Password { get; set; } = "";    // "password" (Django PBKDF2 hash)
     public DateTime? LastLogin { get; set; }      // "last_login"
     public bool IsSuperuser { get; set; }         // "is_superuser"
     public string Username { get; set; } = "";    // "username" (unique)
     public string FirstName { get; set; } = "";   // "first_name"
     public string LastName { get; set; } = "";    // "last_name"
     public string Email { get; set; } = "";       // "email"
     public bool IsStaff { get; set; }             // "is_staff"
     public bool IsActive { get; set; } = true;    // "is_active"
     public DateTime DateJoined { get; set; }      // "date_joined"
     public DateTime? EmailVerifiedAt { get; set; }
     public string NormalizedUsername { get; set; } = "";
     public string NormalizedEmail { get; set; } = "";
     public string DisplayName { get; set; } = "";  // "display_name"
     public long? AvatarFileId { get; set; }        // "avatar_file_id" FK to stored_files
public DateTime? LastSeenAt { get; set; }      // "last_seen_at"
      public DateTime? UsernameChangedAt { get; set; } // "username_changed_at"
      public int TokenVersion { get; set; } = 1;       // "token_version" for access token revocation

      // Navigation properties mirror Django's related_name values.
     public UserProfile? Profile { get; set; }                                       // related_name='profile'
     public ICollection<RoomMember> RoomMembers { get; set; } = new List<RoomMember>(); // Step 3: explicit join entity
     public ICollection<Message> Messages { get; set; } = new List<Message>();        // related_name='messages'
     public ICollection<MessageReaction> Reactions { get; set; } = new List<MessageReaction>(); // related_name='reactions'
     public ICollection<Notification> Notifications { get; set; } = new List<Notification>();       // recipient, related_name='notifications'
     public ICollection<Notification> SentNotifications { get; set; } = new List<Notification>();  // sender, related_name='sent_notifications'
     public ICollection<RefreshToken> RefreshTokens { get; set; } = new List<RefreshToken>();
     public ICollection<EmailToken> EmailTokens { get; set; } = new List<EmailToken>();
     public UserSettings? Settings { get; set; }  // one-to-one
 }