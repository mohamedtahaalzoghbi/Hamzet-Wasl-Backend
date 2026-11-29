using System.Text.Json.Serialization;

namespace HamzetWasl.Application.Contracts.Auth;

public sealed class RegisterRequest
{
    public string Role { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? OrganizationName { get; set; }
    public string Email { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string ConfirmPassword { get; set; } = string.Empty;
    public bool TermsAccepted { get; set; }
    public string PolicyVersion { get; set; } = "1.0";
}

public sealed class LoginRequest
{
    public string EmailOrPhone { get; set; } = string.Empty;

    /// <summary>Same as EmailOrPhone (the name the endpoints report uses); used when EmailOrPhone is empty.</summary>
    public string? Email { get; set; }

    /// <summary>Accepted for compatibility; the refresh token already keeps the session.</summary>
    public bool Remember { get; set; }

    public string Password { get; set; } = string.Empty;

    /// <summary>6-digit code from the authenticator app. Required only when the account turned on two-step verification.</summary>
    public string? TwoFactorCode { get; set; }

    /// <summary>One of the recovery codes, used instead of TwoFactorCode when the app is not at hand. Each works once.</summary>
    public string? RecoveryCode { get; set; }
}

public sealed class GoogleAuthRequest
{
    public string IdToken { get; set; } = string.Empty;
    public string? Role { get; set; }
    public string? Phone { get; set; }
    public bool TermsAccepted { get; set; }
    public string? RegistrationTicket { get; set; }
    public string PolicyVersion { get; set; } = "1.0";
    public string? TwoFactorCode { get; set; }
    public string? RecoveryCode { get; set; }
}

public sealed class RefreshRequest
{
    public string RefreshToken { get; set; } = string.Empty;
}

public sealed class LogoutRequest
{
    public string? RefreshToken { get; set; }
}

public sealed class ForgotPasswordRequest
{
    public string Email { get; set; } = string.Empty;
}

public sealed class ResetPasswordRequest
{
    public string Email { get; set; } = string.Empty;
    public string Token { get; set; } = string.Empty;
    public string NewPassword { get; set; } = string.Empty;
    public string ConfirmPassword { get; set; } = string.Empty;

    /// <summary>Alias of <c>newPassword</c> (the product report sends <c>password</c>).</summary>
    [System.Text.Json.Serialization.JsonPropertyName("password")]
    public string? Password { get => null; set { if (!string.IsNullOrEmpty(value)) NewPassword = value; } }

    /// <summary>Alias of <c>confirmPassword</c> (the product report sends <c>confirm_password</c>).</summary>
    [System.Text.Json.Serialization.JsonPropertyName("confirm_password")]
    public string? ConfirmPasswordSnake { get => null; set { if (!string.IsNullOrEmpty(value)) ConfirmPassword = value; } }
}

public sealed class ChangePasswordRequest
{
    public string CurrentPassword { get; set; } = string.Empty;
    public string NewPassword { get; set; } = string.Empty;
    public string ConfirmPassword { get; set; } = string.Empty;
}

public sealed class VerifyCodeRequest
{
    public string Code { get; set; } = string.Empty;
}

public sealed class CompleteRegistrationRequest
{
    public string RegistrationTicket { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
}

public sealed class ResendRegistrationCodeRequest
{
    public string RegistrationTicket { get; set; } = string.Empty;
}

/// <summary>
/// Returned by POST /auth/register instead of a session: no account row exists yet. The
/// ticket is an opaque id for short-lived server-side pending state; it carries no personal
/// data and no password. The account is created only by /auth/register/complete after the
/// phone OTP succeeds.
/// </summary>
public sealed record RegisterPendingResponse(
    bool RequiresPhoneVerification,
    string RegistrationTicket,
    DateTime ExpiresAt,
    string Phone);

public sealed class SendPhoneCodeRequest
{
    public string Phone { get; set; } = string.Empty;
}

public sealed record AuthResponse(
    Guid UserId,
    string Role,
    string AccountStatus,
    string Email,
    bool EmailVerified,
    string? Phone,
    bool PhoneVerified,
    string? DisplayName,
    string AccessToken,
    DateTime AccessTokenExpiresAt,
    string RefreshToken,
    DateTime RefreshTokenExpiresAt);

public sealed record UserSessionDto(
    Guid UserId,
    string Role,
    string AccountStatus,
    string Email,
    bool EmailVerified,
    string? Phone,
    bool PhoneVerified,
    string? DisplayName);

public sealed record GoogleRegistrationRequiredResponse(
    bool RequiresRegistration,
    string RegistrationTicket,
    string Email,
    string? Name,
    IReadOnlyList<string> AvailableRoles);

public sealed record GoogleAuthResponse(
    AuthResponse? Auth,
    GoogleRegistrationRequiredResponse? RegistrationRequired,
    RegisterPendingResponse? PhoneVerificationRequired)
{
    [JsonIgnore]
    public bool IsRegistrationRequired => RegistrationRequired is not null;
}

public sealed record TwoFactorStatusDto(bool Enabled, int RecoveryCodesLeft);

/// <summary>SharedKey is the secret to type into an authenticator app; AuthenticatorUri is the same secret as an otpauth:// link (for a QR code).</summary>
public sealed record TwoFactorSetupDto(string SharedKey, string AuthenticatorUri);

/// <summary>The recovery codes are shown once. Store them: they are not returned again.</summary>
public sealed record TwoFactorRecoveryCodesDto(IReadOnlyList<string> RecoveryCodes);

public sealed class TwoFactorEnableRequest
{
    public string Code { get; set; } = string.Empty;
}

/// <summary>Password is required for accounts that have one. Code is an authenticator code or a recovery code.</summary>
public sealed class TwoFactorConfirmRequest
{
    public string? Password { get; set; }
    public string Code { get; set; } = string.Empty;
}

/// <summary>Result of the onboarding OTP check: a signed token that proves the target (phone or email) was verified.</summary>
public sealed record OnboardingVerificationResponse(string VerificationToken, DateTime ExpiresAt);

/// <summary>Either the pending ticket (OTP still needed) or the finished session.</summary>
public sealed record RegisterOutcome(RegisterPendingResponse? Pending, AuthResponse? Session);
