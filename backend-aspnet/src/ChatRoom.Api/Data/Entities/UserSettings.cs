namespace ChatRoom.Api.Data.Entities;

public class UserSettings
{
    public long UserId { get; set; }        // "user_id" (PK, FK to auth_user)
    public bool Discoverable { get; set; } = true;
    public string AddToGroups { get; set; } = "contacts";   // everyone | contacts | nobody
    public bool RequireMessageApproval { get; set; } = false;
    public bool ShowOnline { get; set; } = true;
    public bool ReadReceipts { get; set; } = true;
    public bool NotifySounds { get; set; } = true;
    public bool NotifyDesktop { get; set; } = false;
    public bool NotifyMentionsOnly { get; set; } = false;
    public bool AutoDownloadMedia { get; set; } = true;
    public string Theme { get; set; } = "system";   // system | light | dark
    public bool RobotEnabled { get; set; } = true;   // show the Robot direct room in the room list
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public User User { get; set; } = null!; // navigation
}

public static class AddToGroupsOptions
{
    public const string Everyone = "everyone";
    public const string Contacts = "contacts";
    public const string Nobody = "nobody";
}

public static class ThemeOptions
{
    public const string System = "system";
    public const string Light = "light";
    public const string Dark = "dark";
}