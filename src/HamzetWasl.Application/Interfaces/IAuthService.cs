using HamzetWasl.Application.Contracts.Auth;

namespace HamzetWasl.Application.Interfaces;

public interface IAuthService
{
    Task<RegisterPendingResponse> RegisterAsync(RegisterRequest request, CancellationToken ct = default);
    Task<AuthResponse> CompleteRegistrationAsync(CompleteRegistrationRequest request, CancellationToken ct = default);
    Task ResendRegistrationCodeAsync(ResendRegistrationCodeRequest request, CancellationToken ct = default);
    Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct = default);
    Task<AuthResponse> VerifyPendingTwoFactorAsync(string pendingToken, string code, CancellationToken ct = default);
    Task CheckPendingTwoFactorAsync(string pendingToken, CancellationToken ct = default);
    Task SendOnboardingOtpAsync(string channel, string target, CancellationToken ct = default);
    Task<OnboardingVerificationResponse> VerifyOnboardingOtpAsync(string target, string code, CancellationToken ct = default);
    /// <summary>Registers with a verification token that proves the phone: the account is created at once. Any other token falls back to the normal OTP step.</summary>
    Task<RegisterOutcome> RegisterWithVerificationAsync(RegisterRequest request, string? verificationToken, CancellationToken ct = default);
    Task<GoogleAuthResponse> GoogleAsync(GoogleAuthRequest request, CancellationToken ct = default);
    Task<AuthResponse> RefreshAsync(RefreshRequest request, CancellationToken ct = default);
    Task LogoutAsync(Guid userId, string? refreshToken, CancellationToken ct = default);
    Task ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken ct = default);
    Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct = default);
    Task ChangePasswordAsync(Guid userId, ChangePasswordRequest request, CancellationToken ct = default);
    Task SendEmailCodeAsync(Guid userId, CancellationToken ct = default);
    Task VerifyEmailAsync(Guid userId, string code, CancellationToken ct = default);
    Task SendPhoneCodeAsync(Guid userId, string phone, CancellationToken ct = default);
    Task VerifyPhoneAsync(Guid userId, string code, CancellationToken ct = default);
    Task<TwoFactorStatusDto> GetTwoFactorStatusAsync(Guid userId, CancellationToken ct = default);
    Task<TwoFactorSetupDto> BeginTwoFactorSetupAsync(Guid userId, CancellationToken ct = default);
    Task<TwoFactorRecoveryCodesDto> EnableTwoFactorAsync(Guid userId, string code, CancellationToken ct = default);
    Task DisableTwoFactorAsync(Guid userId, TwoFactorConfirmRequest request, CancellationToken ct = default);
    Task<TwoFactorRecoveryCodesDto> RegenerateRecoveryCodesAsync(Guid userId, TwoFactorConfirmRequest request, CancellationToken ct = default);
    Task<UserSessionDto> GetSessionAsync(Guid userId, CancellationToken ct = default);
}
