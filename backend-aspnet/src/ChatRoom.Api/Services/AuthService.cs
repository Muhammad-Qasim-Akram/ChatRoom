using ChatRoom.Api.BackgroundServices;
using ChatRoom.Api.Data;
using ChatRoom.Api.Data.Entities;
using ChatRoom.Api.Dtos;
using ChatRoom.Api.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Npgsql;
using System.Security.Cryptography;

namespace ChatRoom.Api.Services;

public interface IAuthService
{
    Task<UserResponse> RegisterAsync(RegisterRequest request, string? clientIp, string? userAgent, CancellationToken ct);
    Task<TokenResponse> LoginAsync(LoginRequest request, string? clientIp, string? userAgent, CancellationToken ct);
    Task<TokenResponse> RefreshAsync(RefreshRequest request, string? clientIp, string? userAgent, CancellationToken ct);
    Task LogoutAsync(LogoutRequest request, CancellationToken ct);
    Task LogoutAllAsync(long userId, CancellationToken ct);
    Task<UserResponse> GetProfileAsync(long userId, CancellationToken ct);
    Task VerifyEmailAsync(VerifyEmailRequest request, CancellationToken ct);
    Task ResendVerificationAsync(ResendVerificationRequest request, CancellationToken ct);
    Task ForgotPasswordAsync(ForgotPasswordRequest request, string? clientIp, CancellationToken ct);
    Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct);
    Task<TokenResponse> ChangePasswordAsync(long userId, ChangePasswordRequest request, string? clientIp, string? userAgent, CancellationToken ct);
    Task<UsernameAvailableResponse> CheckUsernameAvailableAsync(string username, CancellationToken ct);
    
    // New signup flow
    Task<SignupStartResponse> StartSignupAsync(SignupStartRequest request, string? clientIp, CancellationToken ct);
    Task<SignupValidateResponse> ValidateSignupAsync(SignupValidateRequest request, CancellationToken ct);
    Task<TokenResponse> CompleteSignupAsync(SignupCompleteRequest request, string? clientIp, string? userAgent, CancellationToken ct);
    
    // Reset password validation
    Task<ResetPasswordValidateResponse> ValidateResetPasswordAsync(ResetPasswordValidateRequest request, CancellationToken ct);
}

public class AuthService : IAuthService
{
    private readonly AppDbContext _db;
    private readonly IPasswordHasher<User> _hasher;
    private readonly ITokenService _tokens;
    private readonly IEmailQueue _emailQueue;
    private readonly AuthOptions _authOptions;
    private readonly SignupOptions _signupOptions;
    private readonly PasswordResetOptions _passwordResetOptions;
    private readonly ILogger<AuthService> _logger;
    private readonly ITokenVersionCache _tokenVersionCache;
    private readonly LoginFailureTracker _loginFailures;

    // Top 1000 common passwords (truncated for brevity - in production use full list)
    private static readonly HashSet<string> CommonPasswords = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "123456", "12345678", "123456789", "1234567890",
        "qwerty", "abc123", "password1", "admin", "welcome",
        "letmein", "monkey", "dragon", "sunshine", "master",
        "hello", "freedom", "whatever", "qazwsx", "trustno1",
        "password123", "welcome1", "admin123", "passw0rd", "p@ssw0rd",
        "123123", "111111", "000000", "123321", "654321",
        "superman", "batman", "starwars", "iloveyou", "football",
        "baseball", "mustang", "shadow", "ashley", "michael",
        "charlie", "andrew", "jennifer", "jessica", "michelle",
        // ... add more from common password lists
    };

    public AuthService(
        AppDbContext db,
        IPasswordHasher<User> hasher,
        ITokenService tokens,
        IEmailQueue emailQueue,
        IOptions<AuthOptions> authOptions,
        IOptions<SignupOptions> signupOptions,
        IOptions<PasswordResetOptions> passwordResetOptions,
        ILogger<AuthService> logger,
        ITokenVersionCache tokenVersionCache,
        LoginFailureTracker loginFailures)
    {
        _db = db;
        _hasher = hasher;
        _tokens = tokens;
        _emailQueue = emailQueue;
        _authOptions = authOptions.Value;
        _signupOptions = signupOptions.Value;
        _passwordResetOptions = passwordResetOptions.Value;
        _logger = logger;
        _tokenVersionCache = tokenVersionCache;
        _loginFailures = loginFailures;
    }

    public async Task<UserResponse> RegisterAsync(RegisterRequest request, string? clientIp, string? userAgent, CancellationToken ct)
    {
        // Validate password match
        if (request.Password != request.Password2)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["non_field_errors"] = new[] { "passwords dont match bro" }
            });

        // Validate password policy
        ValidatePassword(request.Password, request.Username, request.Email);

        // Normalize for case-insensitive checks
        var normUsername = request.Username.Trim().ToLowerInvariant();
        var normEmail = request.Email.Trim().ToLowerInvariant();

        // Check username uniqueness (case-insensitive)
        var usernameTaken = await _db.Users.AnyAsync(u => u.NormalizedUsername == normUsername, ct);
        if (usernameTaken)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["username"] = new[] { "this username is already taken" }
            });

        // Check email uniqueness (case-insensitive)
        var emailTaken = await _db.Users.AnyAsync(u => u.NormalizedEmail == normEmail, ct);
        if (emailTaken)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["email"] = new[] { "an account with this email already exists" }
            });

        var user = new User
        {
            Username = request.Username.Trim(),
            Email = request.Email.Trim(),
            NormalizedUsername = normUsername,
            NormalizedEmail = normEmail,
            Password = _hasher.HashPassword(null!, request.Password),
            IsActive = true,
            DateJoined = DateTime.UtcNow,
            EmailVerifiedAt = null,
        };

        _db.Users.Add(user);
        await _db.SaveChangesAsync(ct);

        // Create UserProfile
        _db.UserProfiles.Add(new UserProfile { UserId = user.Id, LastSeen = DateTime.UtcNow, IsOnline = true });

        // Create UserSettings with defaults
        _db.UserSettings.Add(new UserSettings
        {
            UserId = user.Id,
            Discoverable = true,
            AddToGroups = "contacts",
            RequireMessageApproval = false,
            ShowOnline = true,
            ReadReceipts = true,
            NotifySounds = true,
            NotifyDesktop = false,
            NotifyMentionsOnly = false,
            Theme = "system",
            RobotEnabled = true,
            UpdatedAt = DateTime.UtcNow
        });

        await _db.SaveChangesAsync(ct);

        // Generate verification code and send email
        await CreateAndSendVerificationCodeAsync(user, ct);

        // If email verification not required, verify immediately
        if (!_authOptions.RequireVerifiedEmail)
        {
            user.EmailVerifiedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }

        return ToResponse(user);
    }

    public async Task<TokenResponse> LoginAsync(LoginRequest request, string? clientIp, string? userAgent, CancellationToken ct)
    {
        var normIdentifier = request.Username.Trim().ToLowerInvariant();

        // Try to find by username or email (case-insensitive)
        var user = await _db.Users.FirstOrDefaultAsync(u =>
            u.NormalizedUsername == normIdentifier || u.NormalizedEmail == normIdentifier, ct);

        // Same message SimpleJWT returns for bad credentials / inactive user.
        var passwordValid = user is not null && user.IsActive &&
            _hasher.VerifyHashedPassword(user, user.Password, request.Password) != PasswordVerificationResult.Failed;

        if (!passwordValid)
        {
            // Count failures only after authentication has failed. A successful
            // password is never rejected because of previous failures.
            var canonicalKey = user is null
                ? $"identifier:{normIdentifier}"
                : $"user:{user.Id}";

            var failureWindowSeconds = Math.Max(1, _authOptions.LoginAccountFailureWindowSeconds);
            var failedCount = _loginFailures.RecordFailure(
                canonicalKey,
                TimeSpan.FromSeconds(failureWindowSeconds));
            if (failedCount > _authOptions.LoginAccountFailureThreshold)
            {
                throw new ApiErrorException(StatusCodes.Status429TooManyRequests, "rate_limited");
            }

            throw new UnauthorizedException("No active account found with the given credentials");
        }

        // Success: reset failed attempt counter for this canonical account.
        var successKey = $"user:{user!.Id}";
        _loginFailures.Reset(successKey);

        // Upgrade legacy Django hashes to the new format on successful login.
        if (_hasher is DjangoPasswordHasher dh && dh.NeedsRehash(user.Password))
        {
            user.Password = _hasher.HashPassword(user, request.Password);
        }

        // Check email verification
        if (_authOptions.RequireVerifiedEmail && user.EmailVerifiedAt == null)
        {
            // Resend verification email (rate limited by the endpoint)
            await CreateAndSendVerificationCodeAsync(user, ct);

            throw new ApiErrorException(StatusCodes.Status403Forbidden, "email_not_verified");
        }

        user.LastLogin = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        return await _tokens.IssueRefreshAsync(user, clientIp, userAgent, ct);
    }

    public Task<TokenResponse> RefreshAsync(RefreshRequest request, string? clientIp, string? userAgent, CancellationToken ct)
        => _tokens.RotateAsync(request.Refresh, clientIp, userAgent, ct);

    public Task LogoutAsync(LogoutRequest request, CancellationToken ct)
    {
        return string.IsNullOrWhiteSpace(request.Refresh)
            ? Task.CompletedTask
            : _tokens.RevokeAsync(request.Refresh!, ct);
    }

    public async Task LogoutAllAsync(long userId, CancellationToken ct)
    {
        var tokens = await _db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ToListAsync(ct);

        foreach (var t in tokens)
            t.RevokedAt = DateTime.UtcNow;

        if (tokens.Count > 0)
            await _db.SaveChangesAsync(ct);

        // Increment token version to invalidate all access tokens (Fix 4)
        await _tokens.IncrementTokenVersionAsync(userId, ct);
    }

    public async Task<UserResponse> GetProfileAsync(long userId, CancellationToken ct)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct)
            ?? throw new UnauthorizedException("User not found");
        return ToResponse(user);
    }

    public async Task VerifyEmailAsync(VerifyEmailRequest request, CancellationToken ct)
    {
        var normEmail = request.Email.Trim().ToLowerInvariant();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.NormalizedEmail == normEmail, ct);

        // Generic error to avoid enumeration
        if (user is null)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["non_field_errors"] = new[] { "invalid or expired code" }
            });

        var token = await _db.EmailTokens
            .Where(t => t.UserId == user.Id && t.Purpose == EmailTokenPurpose.VerifyEmail && t.UsedAt == null)
            .OrderByDescending(t => t.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (token is null)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["non_field_errors"] = new[] { "invalid or expired code" }
            });

        if (token.ExpiresAt <= DateTime.UtcNow)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["non_field_errors"] = new[] { "invalid or expired code" }
            });

        // Check attempts
        if (token.Attempts >= 5)
        {
            token.UsedAt = DateTime.UtcNow; // invalidate
            await _db.SaveChangesAsync(ct);
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["non_field_errors"] = new[] { "invalid or expired code" }
            });
        }

        var codeHash = HashCode(request.Code);
        if (token.TokenHash != codeHash)
        {
            token.Attempts++;
            await _db.SaveChangesAsync(ct);
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["non_field_errors"] = new[] { "invalid or expired code" }
            });
        }

        // Success - mark token used and verify email
        token.UsedAt = DateTime.UtcNow;
        user.EmailVerifiedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
    }

    public async Task ResendVerificationAsync(ResendVerificationRequest request, CancellationToken ct)
    {
        var normEmail = request.Email.Trim().ToLowerInvariant();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.NormalizedEmail == normEmail, ct);

        // Always return 200 with same response regardless of account existence
        if (user is null)
            return;

        // If already verified, just return success (no email sent)
        if (user.EmailVerifiedAt != null)
            return;

        await CreateAndSendVerificationCodeAsync(user, ct);
    }

    public async Task ForgotPasswordAsync(ForgotPasswordRequest request, string? clientIp, CancellationToken ct)
    {
        var normEmail = request.Email.Trim().ToLowerInvariant();
        var ip = clientIp ?? "unknown";
        var user = await _db.Users.FirstOrDefaultAsync(u => u.NormalizedEmail == normEmail, ct);

        // Check per-email cooldown (60 seconds) - only counts requests that actually sent email
        var cooldownCutoff = DateTime.UtcNow.AddSeconds(-_passwordResetOptions.CooldownSeconds);
        var recentSentRequest = await _db.PasswordResetRequests
            .Where(r => r.EmailNormalized == normEmail && r.CreatedAt >= cooldownCutoff)
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (recentSentRequest is not null)
        {
            // Within cooldown - don't send email, but still return identical 200
            return;
        }

        // Check per-email daily limit (5 per 24 hours) - only counts sent emails
        // Fix off-by-one: >= means 5th request is allowed, 6th is blocked
        var dayAgo = DateTime.UtcNow.AddHours(-24);
        var dailySentCount = await _db.PasswordResetRequests
            .Where(r => r.EmailNormalized == normEmail && r.CreatedAt >= dayAgo)
            .CountAsync(ct);

        if (dailySentCount >= _passwordResetOptions.MaxRequestsPerEmailPerDay)
        {
            // Over daily limit - don't send email, but still return identical 200
            return;
        }

        // No user found - don't send email but still return identical 200
        // Note: Unknown emails are NOT recorded, so they don't count toward limits
        if (user is null)
        {
            return;
        }

        // Generate high-entropy reset token (32 bytes)
        var resetToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var tokenHash = HashToken(resetToken);

        var token = new EmailToken
        {
            UserId = user.Id,
            Purpose = EmailTokenPurpose.ResetPassword,
            TokenHash = tokenHash,
            ExpiresAt = DateTime.UtcNow.AddMinutes(30),
            CreatedAt = DateTime.UtcNow,
        };

        _db.EmailTokens.Add(token);

        // Record this request (email will be sent, so it counts toward limits)
        var resetRequest = new PasswordResetRequest
        {
            EmailNormalized = normEmail,
            Ip = ip,
            CreatedAt = DateTime.UtcNow,
        };
        _db.PasswordResetRequests.Add(resetRequest);

        await _db.SaveChangesAsync(ct);

        // Send reset email - use fragment format like signup
        var resetLink = $"{_authOptions.FrontendBaseUrl}/reset-password#token={resetToken}";
        var (subject, htmlBody, textBody) = EmailTemplates.PasswordReset(resetLink, _authOptions.FrontendBaseUrl);

        await _emailQueue.EnqueueAsync(new EmailQueueItem
        {
            ToEmail = user.Email,
            Subject = subject,
            HtmlBody = htmlBody,
            TextBody = textBody,
        }, ct);
    }

    public async Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct)
    {
        ValidatePassword(request.NewPassword, "", "");

        var tokenHash = HashToken(request.Token);
        var token = await _db.EmailTokens
            .Include(t => t.User)
            .Where(t => t.TokenHash == tokenHash && t.Purpose == EmailTokenPurpose.ResetPassword)
            .FirstOrDefaultAsync(ct);

        if (token is null)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "token_invalid")
            {
                Data = { ["reason"] = "invalid" }
            };

        if (token.UsedAt != null)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "token_invalid")
            {
                Data = { ["reason"] = "used" }
            };

        if (token.ExpiresAt <= DateTime.UtcNow)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "token_invalid")
            {
                Data = { ["reason"] = "expired" }
            };

        // Check if superseded by newer token for same user
        var newerToken = await _db.EmailTokens
            .AnyAsync(t => t.UserId == token.UserId && 
                          t.Purpose == EmailTokenPurpose.ResetPassword && 
                          t.CreatedAt > token.CreatedAt && 
                          t.UsedAt == null, ct);
        if (newerToken)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "token_invalid")
            {
                Data = { ["reason"] = "superseded" }
            };

        // Mark token used
        token.UsedAt = DateTime.UtcNow;

        // Update password
        token.User.Password = _hasher.HashPassword(token.User, request.NewPassword);

        // Revoke ALL refresh tokens for this user (security: force re-login)
        var refreshTokens = await _db.RefreshTokens
            .Where(t => t.UserId == token.User.Id && t.RevokedAt == null)
            .ToListAsync(ct);
        foreach (var rt in refreshTokens)
            rt.RevokedAt = DateTime.UtcNow;

        // Also mark email as verified (they proved inbox access)
        if (token.User.EmailVerifiedAt == null)
            token.User.EmailVerifiedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        // Increment token version to invalidate all access tokens (Fix 4)
        await _tokens.IncrementTokenVersionAsync(token.User.Id, ct);

        // Send password changed notification
        var (subject, htmlBody, textBody) = EmailTemplates.PasswordChanged(_authOptions.FrontendBaseUrl);
        await _emailQueue.EnqueueAsync(new EmailQueueItem
        {
            ToEmail = token.User.Email,
            Subject = subject,
            HtmlBody = htmlBody,
            TextBody = textBody,
        }, ct);
    }

    public async Task<TokenResponse> ChangePasswordAsync(long userId, ChangePasswordRequest request, string? clientIp, string? userAgent, CancellationToken ct)
    {
        ValidatePassword(request.NewPassword, "", "");

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct)
            ?? throw new UnauthorizedException("User not found");

        if (_hasher.VerifyHashedPassword(user, user.Password, request.CurrentPassword) == PasswordVerificationResult.Failed)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["current_password"] = new[] { "current password is incorrect" }
            });

        // Update password
        user.Password = _hasher.HashPassword(user, request.NewPassword);

        // Revoke ALL refresh tokens (including current session's old token)
        var refreshTokens = await _db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ToListAsync(ct);
        foreach (var rt in refreshTokens)
            rt.RevokedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        // ALWAYS increment token version to invalidate all access tokens
        // This ensures old access tokens (including from other devices) are rejected
        user.TokenVersion++;
        await _db.SaveChangesAsync(ct);
        
        // Update cache so middleware sees new version immediately
        await _tokenVersionCache.SetTokenVersionAsync(userId, user.TokenVersion, ct);

        // Close all WebSocket connections except caller's /ws/user socket
        // Chat-room sockets (/ws/chat/{slug}) have no client_id (only /ws/user does),
        // so we close ALL chat sockets for this user. The client will reconnect to
        // active rooms with the new access token. The caller's /ws/user socket stays
        // open because we exclude it by client_id.
        await _tokens.CloseOtherSessionsAsync(userId, request.ClientId, ct);

        // Issue new access+refresh pair for current session
        var tokenResponse = await _tokens.IssueRefreshAsync(user, clientIp, userAgent, ct);

        // Send password changed notification
        var (subject, htmlBody, textBody) = EmailTemplates.PasswordChanged(_authOptions.FrontendBaseUrl);
        await _emailQueue.EnqueueAsync(new EmailQueueItem
        {
            ToEmail = user.Email,
            Subject = subject,
            HtmlBody = htmlBody,
            TextBody = textBody,
        }, ct);

        return tokenResponse;
    }

    public async Task<UsernameAvailableResponse> CheckUsernameAvailableAsync(string username, CancellationToken ct)
    {
        var normUsername = username.Trim().ToLowerInvariant();

        // Apply same rules as registration
        if (string.IsNullOrWhiteSpace(normUsername) || normUsername.Length < 3 || normUsername.Length > 24)
            return new UsernameAvailableResponse { Available = false };

        if (!System.Text.RegularExpressions.Regex.IsMatch(normUsername, @"^[a-z0-9_]+$"))
            return new UsernameAvailableResponse { Available = false };

        var taken = await _db.Users.AnyAsync(u => u.NormalizedUsername == normUsername, ct);
        return new UsernameAvailableResponse { Available = !taken };
    }

    private void ValidatePassword(string password, string username, string email)
    {
        if (password.Length < 8)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["password"] = new[] { "password must be at least 8 characters" }
            });

        if (password.Length > 128)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["password"] = new[] { "password must not exceed 128 characters" }
            });

        if (CommonPasswords.Contains(password))
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["password"] = new[] { "this password is too common" }
            });

        if (!string.IsNullOrWhiteSpace(username) && password.Equals(username, StringComparison.OrdinalIgnoreCase))
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["password"] = new[] { "password cannot be the same as username" }
            });

        if (!string.IsNullOrWhiteSpace(email))
        {
            var emailLocalPart = email.Split('@')[0];
            if (password.Equals(emailLocalPart, StringComparison.OrdinalIgnoreCase))
                throw new ValidationException(new Dictionary<string, string[]>
                {
                    ["password"] = new[] { "password cannot be the same as email" }
                });
        }
    }

    private async Task CreateAndSendVerificationCodeAsync(User user, CancellationToken ct)
    {
        // Generate 6-digit code
        var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString("D6");
        var codeHash = HashCode(code);

        // Invalidate any existing unused verification codes for this user
        var existingTokens = await _db.EmailTokens
            .Where(t => t.UserId == user.Id && t.Purpose == EmailTokenPurpose.VerifyEmail && t.UsedAt == null)
            .ToListAsync(ct);
        foreach (var t in existingTokens)
            t.UsedAt = DateTime.UtcNow;

        var token = new EmailToken
        {
            UserId = user.Id,
            Purpose = EmailTokenPurpose.VerifyEmail,
            TokenHash = codeHash,
            ExpiresAt = DateTime.UtcNow.AddMinutes(15),
            CreatedAt = DateTime.UtcNow,
        };

        _db.EmailTokens.Add(token);
        await _db.SaveChangesAsync(ct);

        // Send verification email
        var (subject, htmlBody, textBody) = EmailTemplates.VerificationCode(code, _authOptions.FrontendBaseUrl);
        await _emailQueue.EnqueueAsync(new EmailQueueItem
        {
            ToEmail = user.Email,
            Subject = subject,
            HtmlBody = htmlBody,
            TextBody = textBody,
        }, ct);
    }

    // ===== NEW SIGNUP FLOW =====

    public async Task<SignupStartResponse> StartSignupAsync(SignupStartRequest request, string? clientIp, CancellationToken ct)
    {
        var normEmail = request.Email.Trim().ToLowerInvariant();
        var ip = clientIp ?? "unknown";

        // Validate email format (already done by [EmailAddress] attribute, but double-check)
        if (!normEmail.Contains("@") || normEmail.Length > 254)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["email"] = new[] { "invalid email format" }
            });

        // Check cooldown: last request for this email under 30 seconds ago
        var lastRequest = await _db.SignupRequests
            .Where(s => s.EmailNormalized == normEmail)
            .OrderByDescending(s => s.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (lastRequest is not null)
        {
            var elapsed = DateTime.UtcNow - lastRequest.CreatedAt;
            if (elapsed.TotalSeconds < _signupOptions.ResendCooldownSeconds)
            {
                var retryAfter = (int)Math.Ceiling(_signupOptions.ResendCooldownSeconds - elapsed.TotalSeconds);
                throw new ApiErrorException(StatusCodes.Status429TooManyRequests, "signup_cooldown", retryAfter);
            }
        }

        // Daily cap per email: 4 requests in last 24 hours
        var dayAgo = DateTime.UtcNow.AddHours(-24);
        var dailyCount = await _db.SignupRequests
            .Where(s => s.EmailNormalized == normEmail && s.CreatedAt >= dayAgo)
            .CountAsync(ct);

        if (dailyCount >= _signupOptions.MaxRequestsPerEmailPerDay)
        {
            var oldestInWindow = await _db.SignupRequests
                .Where(s => s.EmailNormalized == normEmail && s.CreatedAt >= dayAgo)
                .OrderBy(s => s.CreatedAt)
                .FirstOrDefaultAsync(ct);

            int retryAfter = 60;
            if (oldestInWindow is not null)
            {
                var expiresAtOldest = oldestInWindow.CreatedAt.AddHours(24);
                retryAfter = (int)Math.Max(1, (expiresAtOldest - DateTime.UtcNow).TotalSeconds);
            }

            throw new ApiErrorException(StatusCodes.Status429TooManyRequests, "signup_limit_reached", retryAfter);
        }

        // Per-IP safety cap: 40 requests per IP per 24 hours across all emails
        var ipDailyCount = await _db.SignupRequests
            .Where(s => s.Ip == ip && s.CreatedAt >= dayAgo)
            .CountAsync(ct);

        if (ipDailyCount >= _signupOptions.MaxRequestsPerIpPerDay)
        {
            var oldestIpRequest = await _db.SignupRequests
                .Where(s => s.Ip == ip && s.CreatedAt >= dayAgo)
                .OrderBy(s => s.CreatedAt)
                .FirstOrDefaultAsync(ct);

            int retryAfter = 3600;
            if (oldestIpRequest is not null)
            {
                var expiresAtOldest = oldestIpRequest.CreatedAt.AddHours(24);
                retryAfter = (int)Math.Max(1, (expiresAtOldest - DateTime.UtcNow).TotalSeconds);
            }

            throw new ApiErrorException(StatusCodes.Status429TooManyRequests, "signup_limit_reached", retryAfter);
        }

        // Distinct emails per IP per hour: max 10 distinct emails from same IP in last hour (Fix 5)
        var hourAgo = DateTime.UtcNow.AddHours(-1);
        var distinctEmailsPerIp = await _db.SignupRequests
            .Where(s => s.Ip == ip && s.CreatedAt >= hourAgo)
            .Select(s => s.EmailNormalized)
            .Distinct()
            .CountAsync(ct);

        if (distinctEmailsPerIp >= _signupOptions.MaxDistinctEmailsPerIpPerHour)
        {
            // Calculate seconds until oldest request in the hour window leaves
            var oldestInHour = await _db.SignupRequests
                .Where(s => s.Ip == ip && s.CreatedAt >= hourAgo)
                .OrderBy(s => s.CreatedAt)
                .FirstOrDefaultAsync(ct);

            int retryAfter = 3600;
            if (oldestInHour is not null)
            {
                var expiresAtOldest = oldestInHour.CreatedAt.AddHours(1);
                retryAfter = (int)Math.Max(1, (expiresAtOldest - DateTime.UtcNow).TotalSeconds);
            }

            throw new ApiErrorException(StatusCodes.Status429TooManyRequests, "signup_limit_reached", retryAfter);
        }

        // Check if account already exists
        var existingUser = await _db.Users.FirstOrDefaultAsync(u => u.NormalizedEmail == normEmail, ct);

        if (existingUser is not null)
        {
            // Account exists - send existing account notice email
            var (subject, htmlBody, textBody) = EmailTemplates.ExistingAccountNotice(_authOptions.FrontendBaseUrl);
            await _emailQueue.EnqueueAsync(new EmailQueueItem
            {
                ToEmail = existingUser.Email,
                Subject = subject,
                HtmlBody = htmlBody,
                TextBody = textBody,
            }, ct);

            // Record the request with outcome ExistingAccountNotice (no token)
            var requestRecord = new SignupRequest
            {
                EmailNormalized = normEmail,
                TokenHash = null,
                ExpiresAt = DateTime.UtcNow.AddMinutes(_signupOptions.LinkTtlMinutes),
                CreatedAt = DateTime.UtcNow,
                Ip = ip,
                Outcome = SignupOutcome.ExistingAccountNotice,
            };
            _db.SignupRequests.Add(requestRecord);
            await _db.SaveChangesAsync(ct);

            return new SignupStartResponse { Message = "if an account with that email exists, a notice has been sent" };
        }

        // No account exists - invalidate any earlier unused tokens for this email
        var existingTokens = await _db.SignupRequests
            .Where(s => s.EmailNormalized == normEmail && s.UsedAt == null && s.TokenHash != null)
            .ToListAsync(ct);
        foreach (var t in existingTokens)
            t.UsedAt = DateTime.UtcNow;

        // Generate new token: 32 random bytes, URL-safe
        var rawToken = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var tokenHash = HashToken(rawToken);
        var expiresAt = DateTime.UtcNow.AddMinutes(_signupOptions.LinkTtlMinutes);

        var signupRequest = new SignupRequest
        {
            EmailNormalized = normEmail,
            TokenHash = tokenHash,
            ExpiresAt = expiresAt,
            CreatedAt = DateTime.UtcNow,
            Ip = ip,
            Outcome = SignupOutcome.LinkSent,
        };
        _db.SignupRequests.Add(signupRequest);
        await _db.SaveChangesAsync(ct);

        // Queue signup email with link in fragment
        var signupLink = $"{_authOptions.FrontendBaseUrl}/complete-signup#token={rawToken}";
        var (emailSubject, emailHtmlBody, emailTextBody) = EmailTemplates.SignupLink(signupLink, _authOptions.FrontendBaseUrl, _signupOptions.LinkTtlMinutes);
        await _emailQueue.EnqueueAsync(new EmailQueueItem
        {
            ToEmail = normEmail,
            Subject = emailSubject,
            HtmlBody = emailHtmlBody,
            TextBody = emailTextBody,
        }, ct);

        return new SignupStartResponse { Message = "if an account with that email exists, a notice has been sent" };
    }

    public async Task<SignupValidateResponse> ValidateSignupAsync(SignupValidateRequest request, CancellationToken ct)
    {
        var token = request.Token;
        if (string.IsNullOrWhiteSpace(token))
            return new SignupValidateResponse { Valid = false, Reason = "invalid" };

        var tokenHash = HashToken(token);
        var signupRequest = await _db.SignupRequests
            .FirstOrDefaultAsync(s => s.TokenHash == tokenHash, ct);

        if (signupRequest is null)
            return new SignupValidateResponse { Valid = false, Reason = "invalid" };

        if (signupRequest.UsedAt != null)
            return new SignupValidateResponse { Valid = false, Reason = "used" };

        if (signupRequest.ExpiresAt <= DateTime.UtcNow)
            return new SignupValidateResponse { Valid = false, Reason = "expired" };

        // Check if superseded by newer token
        var newerToken = await _db.SignupRequests
            .AnyAsync(s => s.EmailNormalized == signupRequest.EmailNormalized && s.CreatedAt > signupRequest.CreatedAt && s.TokenHash != null, ct);
        if (newerToken)
            return new SignupValidateResponse { Valid = false, Reason = "superseded" };

        // Mask email for response
        var maskedEmail = MaskEmail(signupRequest.EmailNormalized);
        return new SignupValidateResponse
        {
            Valid = true,
            MaskedEmail = maskedEmail,
            ExpiresAt = signupRequest.ExpiresAt,
        };
    }

    public async Task<ResetPasswordValidateResponse> ValidateResetPasswordAsync(ResetPasswordValidateRequest request, CancellationToken ct)
    {
        var token = request.Token;
        if (string.IsNullOrWhiteSpace(token))
            return new ResetPasswordValidateResponse { Valid = false, Reason = "invalid" };

        var tokenHash = HashToken(token);
        var emailToken = await _db.EmailTokens
            .FirstOrDefaultAsync(t => t.TokenHash == tokenHash && t.Purpose == EmailTokenPurpose.ResetPassword, ct);

        if (emailToken is null)
            return new ResetPasswordValidateResponse { Valid = false, Reason = "invalid" };

        if (emailToken.UsedAt != null)
            return new ResetPasswordValidateResponse { Valid = false, Reason = "used" };

        if (emailToken.ExpiresAt <= DateTime.UtcNow)
            return new ResetPasswordValidateResponse { Valid = false, Reason = "expired" };

        // Check if superseded by newer token for same user
        var newerToken = await _db.EmailTokens
            .AnyAsync(t => t.UserId == emailToken.UserId && 
                          t.Purpose == EmailTokenPurpose.ResetPassword && 
                          t.CreatedAt > emailToken.CreatedAt && 
                          t.UsedAt == null, ct);
        if (newerToken)
            return new ResetPasswordValidateResponse { Valid = false, Reason = "superseded" };

        // Mask email for response - need to fetch user
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == emailToken.UserId, ct);
        var maskedEmail = user is not null ? MaskEmail(user.Email) : null;
        
        return new ResetPasswordValidateResponse
        {
            Valid = true,
            MaskedEmail = maskedEmail,
            ExpiresAt = emailToken.ExpiresAt,
        };
    }

    public async Task<TokenResponse> CompleteSignupAsync(SignupCompleteRequest request, string? clientIp, string? userAgent, CancellationToken ct)
    {
        var tokenHash = HashToken(request.Token);

        // Look up token - must exist, be unused, not expired, and be newest for that email
        var signupRequest = await _db.SignupRequests
            .FirstOrDefaultAsync(s => s.TokenHash == tokenHash, ct);

        if (signupRequest is null || signupRequest.UsedAt != null || signupRequest.ExpiresAt <= DateTime.UtcNow)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "signup_link_invalid");

        // Ensure this is the newest token for this email
        var newerToken = await _db.SignupRequests
            .AnyAsync(s => s.EmailNormalized == signupRequest.EmailNormalized && s.CreatedAt > signupRequest.CreatedAt && s.TokenHash != null, ct);
        if (newerToken)
            throw new ApiErrorException(StatusCodes.Status400BadRequest, "signup_link_invalid");

        // Validate username
        var normUsername = request.Username.Trim().ToLowerInvariant();
        if (normUsername.Length < 3 || normUsername.Length > 24)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["username"] = new[] { "username must be 3-24 characters" }
            });
        if (!System.Text.RegularExpressions.Regex.IsMatch(normUsername, @"^[a-z0-9_]+$"))
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["username"] = new[] { "username can only contain letters, numbers, and underscore" }
            });

        // Validate password using existing policy
        ValidatePassword(request.Password, normUsername, signupRequest.EmailNormalized);

        // Check username uniqueness
        var usernameTaken = await _db.Users.AnyAsync(u => u.NormalizedUsername == normUsername, ct);
        if (usernameTaken)
            throw new ApiErrorException(StatusCodes.Status409Conflict, "username_taken");

        // Check email uniqueness (race condition: account created while link was open)
        var emailTaken = await _db.Users.AnyAsync(u => u.NormalizedEmail == signupRequest.EmailNormalized, ct);
        if (emailTaken)
            throw new ApiErrorException(StatusCodes.Status409Conflict, "email_taken");

        // Create user in transaction
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            var user = new User
            {
                Username = request.Username.Trim(),
                Email = signupRequest.EmailNormalized,
                NormalizedUsername = normUsername,
                NormalizedEmail = signupRequest.EmailNormalized,
                Password = _hasher.HashPassword(null!, request.Password),
                IsActive = true,
                DateJoined = DateTime.UtcNow,
                EmailVerifiedAt = DateTime.UtcNow,
            };

            _db.Users.Add(user);
            await _db.SaveChangesAsync(ct);

            // Create UserProfile
            _db.UserProfiles.Add(new UserProfile { UserId = user.Id, LastSeen = DateTime.UtcNow, IsOnline = true });

            // Create UserSettings with defaults
            _db.UserSettings.Add(new UserSettings
            {
                UserId = user.Id,
                Discoverable = true,
                AddToGroups = "contacts",
                RequireMessageApproval = false,
                ShowOnline = true,
                ReadReceipts = true,
                NotifySounds = true,
                NotifyDesktop = false,
                NotifyMentionsOnly = false,
            Theme = "system",
            RobotEnabled = true,
            UpdatedAt = DateTime.UtcNow
            });

            // Mark token as used
            signupRequest.UsedAt = DateTime.UtcNow;

            await _db.SaveChangesAsync(ct);

            // Issue first refresh token (new family)
            var tokenResponse = await _tokens.IssueRefreshAsync(user, clientIp, userAgent, ct);

            await transaction.CommitAsync(ct);
            return tokenResponse;
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException pg && pg.SqlState == "23505")
        {
            await transaction.RollbackAsync(ct);
            // Unique constraint violation - check which one
            var constraint = pg.ConstraintName;
            if (constraint?.Contains("username") == true)
                throw new ApiErrorException(StatusCodes.Status409Conflict, "username_taken");
            if (constraint?.Contains("email") == true)
                throw new ApiErrorException(StatusCodes.Status409Conflict, "email_taken");
            throw;
        }
    }

    private static string MaskEmail(string email)
    {
        var atIndex = email.IndexOf('@');
        if (atIndex <= 0) return "***";
        var localPart = email.Substring(0, atIndex);
        var maskedLocal = localPart.Length <= 1 ? "*" : localPart[0] + new string('*', localPart.Length - 1);
        return maskedLocal + email.Substring(atIndex);
    }

    private static string HashCode(string code)
    {
        var bytes = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(code));
        return Convert.ToHexString(bytes);
    }

    private static string HashToken(string token)
    {
        var bytes = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes);
    }

    private static UserResponse ToResponse(User u) => new()
    {
        Id = u.Id,
        Username = u.Username,
        Email = u.Email,
        DateJoined = u.DateJoined,
        EmailVerifiedAt = u.EmailVerifiedAt,
    };
}