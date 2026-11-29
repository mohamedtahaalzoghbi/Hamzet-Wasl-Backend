using System.Text.Json.Serialization;
using FluentValidation;
using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Auth;
using HamzetWasl.Application.Interfaces;
using HamzetWasl.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace HamzetWasl.Api.Controllers.ReportContract;

public sealed class GoogleOAuthBody
{
    [JsonPropertyName("id_token")] public string IdToken { get; set; } = string.Empty;
    public string? Role { get; set; }
    public string? Phone { get; set; }
    [JsonPropertyName("agreed_terms")] public bool AgreedTerms { get; set; }
    [JsonPropertyName("registration_ticket")] public string? RegistrationTicket { get; set; }
}

public sealed class Pending2faBody
{
    [JsonPropertyName("pending_2fa_token")] public string PendingToken { get; set; } = string.Empty;
    [JsonPropertyName("otp_code")] public string? OtpCode { get; set; }
}

public sealed class OnboardingSendBody
{
    public string Channel { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
}

public sealed class OnboardingVerifyBody
{
    public string Target { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
}

public sealed record OnboardingVerificationBody(
    [property: JsonPropertyName("verification_token")] string VerificationToken,
    [property: JsonPropertyName("expires_at")] DateTime ExpiresAt);

public sealed class PendingRegistrationBody
{
    [JsonPropertyName("pending")] public bool Pending { get; set; } = true;
    [JsonPropertyName("registration_ticket")] public string RegistrationTicket { get; set; } = string.Empty;
    [JsonPropertyName("expires_at")] public DateTime ExpiresAt { get; set; }
    public string Phone { get; set; } = string.Empty;
}

/// <summary>Registration bodies of the four role-specific sign-up endpoints (snake_case, as in the report).</summary>
public class RoleRegisterBodyBase
{
    public string Email { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string Password { get; set; } = string.Empty;
    [JsonPropertyName("confirm_password")] public string ConfirmPassword { get; set; } = string.Empty;
    [JsonPropertyName("agreed_terms")] public bool AgreedTerms { get; set; }
    public string? Field { get; set; }
    public string? About { get; set; }
    [JsonPropertyName("logo_url")] public string? LogoUrl { get; set; }
}

public sealed class DisabledUserRegisterBody : RoleRegisterBodyBase
{
    [JsonPropertyName("display_name")] public string DisplayName { get; set; } = string.Empty;
    public string? City { get; set; }
    [JsonPropertyName("need_types")] public List<string>? NeedTypes { get; set; }
    [JsonPropertyName("manual_mode")] public bool? ManualMode { get; set; }
    [JsonPropertyName("work_arrangements")] public List<string>? WorkArrangements { get; set; }
    [JsonPropertyName("employment_types")] public List<string>? EmploymentTypes { get; set; }
    [JsonPropertyName("extra_accommodations")] public List<string>? ExtraAccommodations { get; set; }
    [JsonPropertyName("consent_needs")] public bool? ConsentNeeds { get; set; }
}

public sealed class CompanyRegisterBody : RoleRegisterBodyBase
{
    [JsonPropertyName("company_name")] public string CompanyName { get; set; } = string.Empty;
    [JsonPropertyName("hq_city")] public string? HqCity { get; set; }
    [JsonPropertyName("employee_count")] public string? EmployeeCount { get; set; }
    [JsonPropertyName("cover_url")] public string? CoverUrl { get; set; }
    [JsonPropertyName("commercial_register_url")] public string? CommercialRegisterUrl { get; set; }
    [JsonPropertyName("tax_card_url")] public string? TaxCardUrl { get; set; }
    [JsonPropertyName("address_proof_url")] public string? AddressProofUrl { get; set; }
}

public sealed class AssociationRegisterBody : RoleRegisterBodyBase
{
    [JsonPropertyName("association_name")] public string AssociationName { get; set; } = string.Empty;
    public string? City { get; set; }
    [JsonPropertyName("license_doc_url")] public string? LicenseDocUrl { get; set; }
}

public sealed class VolunteerRegisterBody : RoleRegisterBodyBase
{
    [JsonPropertyName("full_name")] public string FullName { get; set; } = string.Empty;
    [JsonPropertyName("help_mode")] public string? HelpMode { get; set; }
    public string? Governorate { get; set; }
    public string? City { get; set; }
    [JsonPropertyName("distance_km")] public double? DistanceKm { get; set; }
    public PinBody? Pin { get; set; }
    [JsonPropertyName("otp_verification_token")] public string? OtpVerificationToken { get; set; }
    [JsonPropertyName("id_front_url")] public string? IdFrontUrl { get; set; }
    [JsonPropertyName("id_back_url")] public string? IdBackUrl { get; set; }
    public Dictionary<string, string>? Socials { get; set; }
    [JsonPropertyName("selfie_url")] public string? SelfieUrl { get; set; }
    [JsonPropertyName("interview_day")] public string? InterviewDay { get; set; }
    [JsonPropertyName("interview_time")] public string? InterviewTime { get; set; }
}

public sealed class PinBody
{
    public double Lat { get; set; }
    public double Lng { get; set; }
}

/// <summary>
/// Endpoints of module 1 of the product report that differ from the first-generation routes:
/// OAuth, pending two-step token, onboarding OTP and the four role-specific sign-ups.
/// They call the same services as <c>AuthController</c>.
/// </summary>
[Route("api/v1/auth")]
public sealed class AuthContractController(IAuthService auth, IValidator<RegisterRequest> registerValidator, IValidator<GoogleAuthRequest> googleValidator, IVolunteerService volunteers) : ApiControllerBase
{
    /// <summary>[Public] Google sign-in with the report's field names ({ id_token, role?, phone?, agreed_terms?, registration_ticket? }). Same behaviour as POST /auth/google.</summary>
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("oauth/google")]
    [ProducesResponseType(typeof(ApiResponse<GoogleAuthResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GoogleAuthResponse>>> Google([FromBody] GoogleOAuthBody body, CancellationToken ct)
    {
        var request = new GoogleAuthRequest
        {
            IdToken = body.IdToken, Role = body.Role, Phone = body.Phone, TermsAccepted = body.AgreedTerms,
            RegistrationTicket = body.RegistrationTicket
        };
        await Support.EnsureValidAsync(googleValidator, request, ct);
        return Ok(Envelope(await auth.GoogleAsync(request, ct)));
    }

    /// <summary>[Pending 2FA] Exchanges { pending_2fa_token, otp_code } for the session tokens. The pending token comes in the 403 TWO_FACTOR_REQUIRED details of POST /auth/login. otp_code is the authenticator (TOTP) code or a recovery code.</summary>
    [AllowAnonymous]
    [EnableRateLimiting("otp")]
    [HttpPost("2fa/verify")]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AuthResponse>>> VerifyTwoFactor([FromBody] Pending2faBody body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.OtpCode)) throw Support.Invalid("otp_code", "أدخل رمز التحقق.");
        return Ok(Envelope(await auth.VerifyPendingTwoFactorAsync(body.PendingToken, body.OtpCode, ct)));
    }

    /// <summary>[Pending 2FA] The two-step code comes from the authenticator app, so nothing is sent: the call only confirms the pending token is still valid (204).</summary>
    [AllowAnonymous]
    [EnableRateLimiting("otp")]
    [HttpPost("2fa/resend")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ResendTwoFactor([FromBody] Pending2faBody body, CancellationToken ct)
    {
        await auth.CheckPendingTwoFactorAsync(body.PendingToken, ct);
        return NoContent();
    }

    /// <summary>[Public] Sends a verification code before an account exists ({ channel: phone|email, target }).</summary>
    [AllowAnonymous]
    [EnableRateLimiting("otp")]
    [HttpPost("onboarding/otp/send")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> OnboardingSend([FromBody] OnboardingSendBody body, CancellationToken ct)
    {
        await auth.SendOnboardingOtpAsync(body.Channel, body.Target, ct);
        return NoContent();
    }

    /// <summary>[Public] Confirms the code ({ target, code }) and returns a signed verification_token (valid 30 minutes) that proves the phone or email.</summary>
    [AllowAnonymous]
    [EnableRateLimiting("otp")]
    [HttpPost("onboarding/otp/verify")]
    [ProducesResponseType(typeof(ApiResponse<OnboardingVerificationBody>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OnboardingVerificationBody>>> OnboardingVerify([FromBody] OnboardingVerifyBody body, CancellationToken ct)
    {
        var r = await auth.VerifyOnboardingOtpAsync(body.Target, body.Code, ct);
        return Ok(Envelope(new OnboardingVerificationBody(r.VerificationToken, r.ExpiresAt)));
    }

    /// <summary>[Public] Disabled-user sign-up. Same two-step flow as POST /auth/register: returns the pending ticket and the phone code must be confirmed with POST /auth/register/complete. phone is required here (it is the verification channel). Needs, preferences and consent are saved afterwards with the /me endpoints.</summary>
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("register/disabled-user")]
    [ProducesResponseType(typeof(ApiResponse<PendingRegistrationBody>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PendingRegistrationBody>>> RegisterDisabledUser([FromBody] DisabledUserRegisterBody b, CancellationToken ct) =>
        await StartAsync(RoleNames.DisabledUser, b.DisplayName, null, b, ct);

    /// <summary>[Public] Company sign-up (starts pending admin approval). Pending ticket flow like POST /auth/register. Company details and documents are uploaded with POST /uploads and attached with PUT /me/organization once the account exists.</summary>
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("register/company")]
    [ProducesResponseType(typeof(ApiResponse<PendingRegistrationBody>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PendingRegistrationBody>>> RegisterCompany([FromBody] CompanyRegisterBody b, CancellationToken ct) =>
        await StartAsync(RoleNames.Company, b.CompanyName, b.CompanyName, b, ct);

    /// <summary>[Public] Association sign-up (starts pending admin approval). Same flow as the company endpoint.</summary>
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("register/association")]
    [ProducesResponseType(typeof(ApiResponse<PendingRegistrationBody>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PendingRegistrationBody>>> RegisterAssociation([FromBody] AssociationRegisterBody b, CancellationToken ct) =>
        await StartAsync(RoleNames.Association, b.AssociationName, b.AssociationName, b, ct);

    /// <summary>[Public] Volunteer sign-up. When otp_verification_token (from POST /auth/onboarding/otp/verify for the same phone) is sent, the account is created at once and the session is returned (201); otherwise the pending ticket is returned like POST /auth/register.</summary>
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [HttpPost("register/volunteer")]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<PendingRegistrationBody>), StatusCodes.Status200OK)]
    public async Task<IActionResult> RegisterVolunteer([FromBody] VolunteerRegisterBody b, CancellationToken ct)
    {
        var request = ToRequest(RoleNames.Volunteer, b.FullName, null, b);
        await Support.EnsureValidAsync(registerValidator, request, ct);
        var outcome = await auth.RegisterWithVerificationAsync(request, b.OtpVerificationToken, ct);
        if (outcome.Session is not null)
        {
            await SaveVolunteerExtrasAsync(outcome.Session.UserId, b, ct);
            return CreatedEnvelope(outcome.Session);
        }
        return Ok(Envelope(ToBody(outcome.Pending!)));
    }

    /// <summary>Stores the extra sign-up fields once the account exists (help mode, location, pin, radius, socials). A bad optional value never undoes the sign-up.</summary>
    private async Task SaveVolunteerExtrasAsync(Guid userId, VolunteerRegisterBody b, CancellationToken ct)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(b.HelpMode))
            {
                var p = await volunteers.GetProfileAsync(userId, ct);
                await volunteers.UpdateProfileAsync(userId, new Application.Contracts.Volunteer.UpdateVolunteerProfileRequest
                {
                    Introduction = p.Introduction, HelpMode = b.HelpMode!, SkillLevel = p.SkillLevel, ExperienceNotes = p.ExperienceNotes,
                    WeeklyHours = p.WeeklyHours, SkillIds = p.Skills.Select(x => x.Id).ToList()
                }, ct);
            }

            if (!string.IsNullOrWhiteSpace(b.Governorate) || b.Pin is not null || b.DistanceKm is not null)
            {
                await volunteers.UpdateLocationAsync(userId, new Application.Contracts.Volunteer.VolunteerLocationRequest
                {
                    Governorate = b.Governorate ?? string.Empty,
                    ServiceArea = string.IsNullOrWhiteSpace(b.City) ? (b.Governorate ?? string.Empty) : b.City!,
                    Latitude = b.Pin is null ? null : (decimal)b.Pin.Lat,
                    Longitude = b.Pin is null ? null : (decimal)b.Pin.Lng,
                    ServiceRadiusKm = b.DistanceKm is null ? null : (int)Math.Round(b.DistanceKm.Value)
                }, ct);
            }

            if (b.Socials is { Count: > 0 })
            {
                await volunteers.SetSocialLinksAsync(userId,
                    b.Socials.Where(x => !string.IsNullOrWhiteSpace(x.Value))
                        .Select(x => new Application.Contracts.Volunteer.SocialLinkInput { Platform = x.Key, Url = x.Value }).ToList(), ct);
            }
        }
        catch (AppException)
        {
            // Optional details: the volunteer can fix them later with PUT /me/... endpoints.
        }
    }

    private async Task<ActionResult<ApiResponse<PendingRegistrationBody>>> StartAsync(string role, string name, string? orgName, RoleRegisterBodyBase b, CancellationToken ct)
    {
        var request = ToRequest(role, name, orgName, b);
        await Support.EnsureValidAsync(registerValidator, request, ct);
        return Ok(Envelope(ToBody(await auth.RegisterAsync(request, ct))));
    }

    private static RegisterRequest ToRequest(string role, string name, string? orgName, RoleRegisterBodyBase b) => new()
    {
        Role = role, Name = name, OrganizationName = orgName, Email = b.Email, Phone = b.Phone ?? string.Empty,
        Password = b.Password, ConfirmPassword = b.ConfirmPassword, TermsAccepted = b.AgreedTerms
    };

    private static PendingRegistrationBody ToBody(RegisterPendingResponse r) =>
        new() { RegistrationTicket = r.RegistrationTicket, ExpiresAt = r.ExpiresAt, Phone = r.Phone };
}
