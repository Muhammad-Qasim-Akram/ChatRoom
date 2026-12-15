using System.ComponentModel.DataAnnotations;

namespace ChatRoom.Api.Dtos;

public class RegisterRequest
{
    [Required]
    public string Username { get; set; } = "";

    [Required]
    [EmailAddress]
    public string Email { get; set; } = "";

    [Required]
    [MinLength(8)]
    [MaxLength(128)]
    public string Password { get; set; } = "";

    [Required]
    public string Password2 { get; set; } = "";
}

public class LoginRequest
{
    [Required]
    public string Username { get; set; } = "";

    [Required]
    public string Password { get; set; } = "";
}

public class RefreshRequest
{
    [Required]
    public string Refresh { get; set; } = "";
}

public class LogoutRequest
{
    public string? Refresh { get; set; }
}

public class VerifyEmailRequest
{
    [Required]
    [EmailAddress]
    public string Email { get; set; } = "";

    [Required]
    [RegularExpression(@"^\d{6}$", ErrorMessage = "Code must be a 6-digit number")]
    public string Code { get; set; } = "";
}

public class ResendVerificationRequest
{
    [Required]
    [EmailAddress]
    public string Email { get; set; } = "";
}

public class ForgotPasswordRequest
{
    [Required]
    [EmailAddress]
    public string Email { get; set; } = "";
}

public class ResetPasswordRequest
{
    [Required]
    public string Token { get; set; } = "";

    [Required]
    [MinLength(8)]
    [MaxLength(128)]
    public string NewPassword { get; set; } = "";
}

public class ChangePasswordRequest
{
    [Required]
    public string CurrentPassword { get; set; } = "";

    [Required]
    [MinLength(8)]
    [MaxLength(128)]
    public string NewPassword { get; set; } = "";

    /// <summary>
    /// Optional client ID of the current session's WebSocket connection.
    /// If provided, that connection stays open; all other sessions are logged out.
    /// If not provided, all sessions including current are logged out (secure fallback).
    /// </summary>
    public string? ClientId { get; set; }
}

public class LogoutAllRequest
{
}

public class SignupStartRequest
{
    [Required]
    [EmailAddress]
    public string Email { get; set; } = "";
}

public class SignupValidateRequest
{
    [Required]
    public string Token { get; set; } = "";
}

public class SignupValidateResponse
{
    public bool Valid { get; set; }
    public string? MaskedEmail { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public string? Reason { get; set; }
}

public class ResetPasswordValidateRequest
{
    [Required]
    public string Token { get; set; } = "";
}

public class ResetPasswordValidateResponse
{
    public bool Valid { get; set; }
    public string? MaskedEmail { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public string? Reason { get; set; }
}

public class SignupCompleteRequest
{
    [Required]
    public string Token { get; set; } = "";

    [Required]
    public string Username { get; set; } = "";

    [Required]
    [MinLength(8)]
    [MaxLength(128)]
    public string Password { get; set; } = "";
}

public class SignupStartResponse
{
    public string Message { get; set; } = "";
}

public class UsernameAvailableResponse
{
    public bool Available { get; set; }
}

public class TokenResponse
{
    public string Access { get; set; } = "";
    public string Refresh { get; set; } = "";
}

// Phase 4: one login session (a refresh-token family).
// Id is the family id; Ip is masked (IPv4 /24, IPv6 first 4 hextets).
public class SessionDto
{
    public Guid Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime LastUsedAt { get; set; }
    public string? UserAgent { get; set; }
    public string? Ip { get; set; }
    public bool Current { get; set; }
}

public class UserResponse
{
    public long Id { get; set; }
    public string Username { get; set; } = "";
    public string Email { get; set; } = "";
    public DateTime DateJoined { get; set; }
    public DateTime? EmailVerifiedAt { get; set; }
}