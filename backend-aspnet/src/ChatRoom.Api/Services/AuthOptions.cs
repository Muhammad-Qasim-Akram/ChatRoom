namespace ChatRoom.Api.Services;

public class AuthOptions
{
    public bool RequireVerifiedEmail { get; set; } = true;
    public string FrontendBaseUrl { get; set; } = "http://localhost:3000";
    public bool LegacyRegistrationEnabled { get; set; } = false;

    // Rate limits (per IP/account per time window)
    public RateLimitPolicy Login { get; set; } = new() { PermitLimit = 10, WindowSeconds = 60 };
    public RateLimitPolicy Register { get; set; } = new() { PermitLimit = 5, WindowSeconds = 3600 };
    public RateLimitPolicy VerifyEmail { get; set; } = new() { PermitLimit = 5, WindowSeconds = 900 };
    public RateLimitPolicy ResendVerification { get; set; } = new() { PermitLimit = 1, WindowSeconds = 30 };
    public RateLimitPolicy ResendVerificationHourly { get; set; } = new() { PermitLimit = 5, WindowSeconds = 3600 };
    public RateLimitPolicy ForgotPassword { get; set; } = new() { PermitLimit = 1, WindowSeconds = 60 };
    public RateLimitPolicy ForgotPasswordHourly { get; set; } = new() { PermitLimit = 5, WindowSeconds = 3600 };
    public RateLimitPolicy ResetPassword { get; set; } = new() { PermitLimit = 5, WindowSeconds = 900 };
    public RateLimitPolicy UsernameAvailable { get; set; } = new() { PermitLimit = 30, WindowSeconds = 60 };
    public RateLimitPolicy ChangePassword { get; set; } = new() { PermitLimit = 5, WindowSeconds = 900 };

    // Per-account failed login attempt threshold before temporary rejection.
    // Resets on successful login. Set high to avoid trivial account lockout.
    public int LoginAccountFailureThreshold { get; set; } = 5;

    // Sliding window (seconds) for the per-account failure counter.
    public int LoginAccountFailureWindowSeconds { get; set; } = 900;

    // Global emergency safety limit (shared across all clients per instance).
    public int GlobalEmergencyPermitLimit { get; set; } = 1000;
    public int GlobalEmergencyWindowSeconds { get; set; } = 60;
}

public class SignupOptions
{
    public int LinkTtlMinutes { get; set; } = 30;
    public int MaxRequestsPerEmailPerDay { get; set; } = 4;
    public int ResendCooldownSeconds { get; set; } = 30;
    public int MaxRequestsPerIpPerDay { get; set; } = 40;
    public int MaxDistinctEmailsPerIpPerHour { get; set; } = 10;
}

public class PasswordResetOptions
{
    public int CooldownSeconds { get; set; } = 60;
    public int MaxRequestsPerEmailPerDay { get; set; } = 5;
}

// Step 3 review: room capacity + per-user rate limits for join/discover/mark-read.
// Phase 1 hardening adds Search/Profile (user search + profile lookup).
public class RoomsOptions
{
    public int MaxMembersPerRoom { get; set; } = 500;
    public RateLimitPolicy Join { get; set; } = new() { PermitLimit = 10, WindowSeconds = 60 };
    public RateLimitPolicy Discover { get; set; } = new() { PermitLimit = 30, WindowSeconds = 60 };
    public RateLimitPolicy MarkRead { get; set; } = new() { PermitLimit = 120, WindowSeconds = 60 };
    public RateLimitPolicy Search { get; set; } = new() { PermitLimit = 30, WindowSeconds = 60 };
    public RateLimitPolicy Profile { get; set; } = new() { PermitLimit = 60, WindowSeconds = 60 };
}

// Phase 1 hardening item 6: message length + per-user send rate limits (WebSocket sends).
public class MessagesOptions
{
    public int MaxLength { get; set; } = 4000;
    public int BurstPermitLimit { get; set; } = 20;
    public int BurstWindowSeconds { get; set; } = 10;
    public int MinutePermitLimit { get; set; } = 120;
}

// Phase 1 hardening item 7: reaction emoji allowlist (configurable; default set).
public class ReactionsOptions
{
    public List<string> Allowed { get; set; } = new() { "👍", "❤️", "😂", "😮", "😢", "🔥" };
}

// Phase 3A: message-request limits. DECISION defaults: 20/day per sender,
// 7-day decline cooldown, 30-day expiry, first message max 300 chars.
public class RequestsOptions
{
    public int MaxPerDay { get; set; } = 20;
    public int DeclineCooldownDays { get; set; } = 7;
    public int ExpiryDays { get; set; } = 30;
    public int FirstMessageMaxLength { get; set; } = 300;
}

// Phase 3B: report limits (10/day per reporter; details max 500 chars).
public class ReportsOptions
{
    public int MaxPerDay { get; set; } = 10;
    public int DetailsMaxLength { get; set; } = 500;
}

public class RateLimitPolicy
{
    public int PermitLimit { get; set; } = 10;
    public int WindowSeconds { get; set; } = 60;
}