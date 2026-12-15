namespace ChatRoom.Api.Services;

public static class EmailTemplates
{
    public static (string Subject, string HtmlBody, string TextBody) VerificationCode(string code, string frontendBaseUrl)
    {
        var subject = "Your ChatRoom verification code";
        var htmlBody = $@"
<!DOCTYPE html>
<html>
<head>
    <meta charset=""utf-8"">
    <style>
        body {{ font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif; line-height: 1.6; color: #333; }}
        .container {{ max-width: 600px; margin: 0 auto; padding: 20px; }}
        .code {{ background: #f5f5f5; border: 1px solid #ddd; border-radius: 4px; padding: 16px; text-align: center; font-size: 24px; letter-spacing: 4px; font-weight: bold; color: #2563eb; }}
        .footer {{ margin-top: 24px; font-size: 12px; color: #666; }}
    </style>
</head>
<body>
    <div class=""container"">
        <h2>Verify your email address</h2>
        <p>Welcome to ChatRoom! Use the following code to verify your email address:</p>
        <div class=""code"">{code}</div>
        <p>This code expires in 15 minutes and can only be used once.</p>
        <p>If you didn't create a ChatRoom account, you can safely ignore this email.</p>
        <div class=""footer"">
            <p>ChatRoom Team</p>
        </div>
    </div>
</body>
</html>";
        var textBody = $@"Verify your email address

Welcome to ChatRoom! Use the following code to verify your email address:

{code}

This code expires in 15 minutes and can only be used once.

If you didn't create a ChatRoom account, you can safely ignore this email.

ChatRoom Team";

        return (subject, htmlBody, textBody);
    }

    public static (string Subject, string HtmlBody, string TextBody) PasswordReset(string resetLink, string frontendBaseUrl)
    {
        var subject = "Reset your ChatRoom password";
        var htmlBody = $@"
<!DOCTYPE html>
<html>
<head>
    <meta charset=""utf-8"">
    <style>
        body {{ font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif; line-height: 1.6; color: #333; }}
        .container {{ max-width: 600px; margin: 0 auto; padding: 20px; }}
        .button {{ display: inline-block; background: #2563eb; color: white; padding: 12px 24px; border-radius: 4px; text-decoration: none; font-weight: bold; }}
        .footer {{ margin-top: 24px; font-size: 12px; color: #666; }}
    </style>
</head>
<body>
    <div class=""container"">
        <h2>Reset your password</h2>
        <p>You requested a password reset for your ChatRoom account. Click the button below to set a new password:</p>
        <p style=""text-align: center; margin: 24px 0;"">
            <a href=""{resetLink}"" class=""button"">Reset Password</a>
        </p>
        <p>Or copy this link into your browser:</p>
        <p style=""word-break: break-all; color: #2563eb;"">{resetLink}</p>
        <p>This link expires in 30 minutes and can only be used once.</p>
        <p><strong>Important:</strong> The reset token is in the URL fragment (after #). If your email provider rewrites links, the token may be lost. Please copy the full link manually if the button doesn't work.</p>
        <p>If you didn't request a password reset, you can safely ignore this email.</p>
        <div class=""footer"">
            <p>ChatRoom Team</p>
        </div>
    </div>
</body>
</html>";
        var textBody = $@"Reset your password

You requested a password reset for your ChatRoom account. Click the link below to set a new password:

{resetLink}

This link expires in 30 minutes and can only be used once.

IMPORTANT: The reset token is in the URL fragment (after #). If your email provider rewrites links, the token may be lost. Please copy the full link manually if the button doesn't work.

If you didn't request a password reset, you can safely ignore this email.

ChatRoom Team";

        return (subject, htmlBody, textBody);
    }

    public static (string Subject, string HtmlBody, string TextBody) PasswordChanged(string frontendBaseUrl)
    {
        var subject = "Your ChatRoom password has been changed";
        var htmlBody = $@"
<!DOCTYPE html>
<html>
<head>
    <meta charset=""utf-8"">
    <style>
        body {{ font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif; line-height: 1.6; color: #333; }}
        .container {{ max-width: 600px; margin: 0 auto; padding: 20px; }}
        .footer {{ margin-top: 24px; font-size: 12px; color: #666; }}
    </style>
</head>
<body>
    <div class=""container"">
        <h2>Password changed</h2>
        <p>Your ChatRoom password has been successfully changed.</p>
        <p>If you didn't make this change, please contact support immediately.</p>
        <div class=""footer"">
            <p>ChatRoom Team</p>
        </div>
    </div>
</body>
</html>";
        var textBody = $@"Password changed

Your ChatRoom password has been successfully changed.

If you didn't make this change, please contact support immediately.

ChatRoom Team";

        return (subject, htmlBody, textBody);
    }

    public static (string Subject, string HtmlBody, string TextBody) SignupLink(string signupLink, string frontendBaseUrl, int ttlMinutes)
    {
        var subject = "Complete your ChatRoom signup";
        var htmlBody = $@"
<!DOCTYPE html>
<html>
<head>
    <meta charset=""utf-8"">
    <style>
        body {{ font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif; line-height: 1.6; color: #333; }}
        .container {{ max-width: 600px; margin: 0 auto; padding: 20px; }}
        .button {{ display: inline-block; background: #2563eb; color: white; padding: 12px 24px; border-radius: 4px; text-decoration: none; font-weight: bold; }}
        .footer {{ margin-top: 24px; font-size: 12px; color: #666; }}
    </style>
</head>
<body>
    <div class=""container"">
        <h2>Complete your ChatRoom signup</h2>
        <p>Someone requested a ChatRoom account for this email address. Click the button below to choose your username and set up your account:</p>
        <p style=""text-align: center; margin: 24px 0;"">
            <a href=""{signupLink}"" class=""button"">Complete Signup</a>
        </p>
        <p>Or copy this link into your browser:</p>
        <p style=""word-break: break-all; color: #2563eb;"">{signupLink}</p>
        <p>This link expires in {ttlMinutes} minutes and can only be used once.</p>
        <p>If you didn't request a ChatRoom account, you can safely ignore this email.</p>
        <div class=""footer"">
            <p>ChatRoom Team</p>
        </div>
    </div>
</body>
</html>";
        var textBody = $@"Complete your ChatRoom signup

Someone requested a ChatRoom account for this email address. Click the link below to choose your username and set up your account:

{signupLink}

This link expires in {ttlMinutes} minutes and can only be used once.

If you didn't request a ChatRoom account, you can safely ignore this email.

ChatRoom Team";

        return (subject, htmlBody, textBody);
    }

    public static (string Subject, string HtmlBody, string TextBody) ExistingAccountNotice(string frontendBaseUrl)
    {
        var signInLink = $"{frontendBaseUrl}/login";
        var resetLink = $"{frontendBaseUrl}/forgot-password";
        var subject = "You already have a ChatRoom account";
        var htmlBody = $@"
<!DOCTYPE html>
<html>
<head>
    <meta charset=""utf-8"">
    <style>
        body {{ font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif; line-height: 1.6; color: #333; }}
        .container {{ max-width: 600px; margin: 0 auto; padding: 20px; }}
        .button {{ display: inline-block; background: #2563eb; color: white; padding: 12px 24px; border-radius: 4px; text-decoration: none; font-weight: bold; }}
        .footer {{ margin-top: 24px; font-size: 12px; color: #666; }}
    </style>
</head>
<body>
    <div class=""container"">
        <h2>You already have a ChatRoom account</h2>
        <p>An account with this email address already exists. You can sign in or reset your password:</p>
        <p style=""text-align: center; margin: 12px 0;"">
            <a href=""{signInLink}"" class=""button"">Sign In</a>
        </p>
        <p style=""text-align: center; margin: 12px 0;"">
            <a href=""{resetLink}"" style=""display: inline-block; background: #6b7280; color: white; padding: 12px 24px; border-radius: 4px; text-decoration: none; font-weight: bold;"">Reset Password</a>
        </p>
        <p>If you didn't request this, you can safely ignore this email.</p>
        <div class=""footer"">
            <p>ChatRoom Team</p>
        </div>
    </div>
</body>
</html>";
        var textBody = $@"You already have a ChatRoom account

An account with this email address already exists. You can sign in or reset your password:

Sign in: {signInLink}
Reset password: {resetLink}

If you didn't request this, you can safely ignore this email.

ChatRoom Team";

        return (subject, htmlBody, textBody);
    }
}