using System.Security.Claims;
using System.Text.Json;
using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Auth;
using HamzetWasl.Application.Interfaces;
using HamzetWasl.Domain.Constants;
using HamzetWasl.Domain.Entities;
using HamzetWasl.Domain.Rules;
using HamzetWasl.Infrastructure.Identity;
using HamzetWasl.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HamzetWasl.Infrastructure.Services;

public sealed class AuthService : IAuthService
{
    private const string RefreshProvider = "HamzetWasl";
    private const string EmailPurpose = "email";
    private const string PhonePurpose = "phone";

    private readonly HamzetWaslDbContext _db;
    private readonly UserManager<AppUser> _users;
    private readonly ITokenService _tokens;
    private readonly OtpService _otp;
    private readonly IEmailSender _email;
    private readonly ISmsSender _sms;
    private readonly IGoogleTokenValidator _google;
    private readonly IDistributedCache _cache;
    private readonly IPendingRegistrationStore _pendingStore;
    private readonly IClock _clock;
    private readonly ILogger<AuthService> _logger;

    /// <summary>
    /// A throwaway account used to hash a password when the requested account does not
    /// exist, so that the response time does not reveal whether an account is registered.
    /// </summary>
    private static readonly AppUser _lockoutProbe = new()
    {
        Id = Guid.Empty,
        UserName = "probe",
        NormalizedUserName = "PROBE",
        SecurityStamp = Guid.NewGuid().ToString()
    };

    private readonly IEmailQueue? _emailQueue;

    public AuthService(
        HamzetWaslDbContext db,
        UserManager<AppUser> users,
        ITokenService tokens,
        OtpService otp,
        IEmailSender email,
        ISmsSender sms,
        IGoogleTokenValidator google,
        IDistributedCache cache,
        IPendingRegistrationStore pendingStore,
        IClock clock,
        ILogger<AuthService> logger,
        IEmailQueue? emailQueue = null)
    {
        _emailQueue = emailQueue;
        _db = db;
        _users = users;
        _tokens = tokens;
        _otp = otp;
        _email = email;
        _sms = sms;
        _google = google;
        _cache = cache;
        _pendingStore = pendingStore;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Step 1 of registration: validates the input and sends the phone OTP. Nothing is
    /// written to the database here - the account is created only by
    /// <see cref="CompleteRegistrationAsync"/> after the phone ownership is proven, per the
    /// product requirement (data -> OTP -> verify -> create). The pending state is a
    /// short-lived server-side cache record; the ticket returned to the client is an opaque
    /// id that carries no personal data and no password.
    /// </summary>
    public async Task<RegisterPendingResponse> RegisterAsync(RegisterRequest request, CancellationToken ct = default) =>
        await StartPendingRegistrationAsync(await BuildPendingAsync(request, ct), ct);

    private async Task<PendingRegistration> BuildPendingAsync(RegisterRequest request, CancellationToken ct)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        var phone = PhoneNumberNormalizer.TryNormalize(request.Phone)
                    ?? throw AppException.Validation(new Dictionary<string, string[]> { ["phone"] = ["رقم الهاتف غير صحيح."] });

        if (!RoleNames.PublicRegistration.Contains(request.Role))
        {
            throw AppException.Validation(new Dictionary<string, string[]> { ["role"] = ["نوع الحساب غير صحيح."] });
        }

        if (await _db.UserAccounts.AnyAsync(a => a.Email == email, ct))
        {
            throw AppException.Conflict(ErrorCodes.EmailAlreadyExists);
        }

        if (await _db.UserAccounts.AnyAsync(a => a.Phone == phone, ct))
        {
            throw AppException.Conflict(ErrorCodes.PhoneAlreadyExists);
        }

        var isOrganization = RoleNames.IsOrganization(request.Role);
        var displayName = isOrganization
            ? request.OrganizationName?.Trim()
            : request.Name?.Trim();

        if (string.IsNullOrWhiteSpace(displayName))
        {
            throw AppException.Validation(new Dictionary<string, string[]>
            {
                [isOrganization ? "organizationName" : "name"] = ["الاسم مطلوب."]
            });
        }

        // The password policy runs now, while the plaintext is still available; only the
        // Identity hash is kept in the pending record, never the plaintext.
        var probe = new AppUser
        {
            Id = Guid.NewGuid(),
            UserName = email,
            Email = email,
            SecurityStamp = Guid.NewGuid().ToString()
        };
        foreach (var validator in _users.PasswordValidators)
        {
            var passwordResult = await validator.ValidateAsync(_users, probe, request.Password);
            if (!passwordResult.Succeeded)
            {
                throw ToValidationException(passwordResult);
            }
        }

        var pending = new PendingRegistration(
            Provider: PendingRegistrationProviders.Password,
            Role: request.Role,
            DisplayName: displayName,
            Email: email,
            Phone: phone,
            PasswordHash: _users.PasswordHasher.HashPassword(probe, request.Password),
            GoogleSubject: null,
            PolicyVersion: string.IsNullOrWhiteSpace(request.PolicyVersion) ? "1.0" : request.PolicyVersion.Trim());

        return pending;
    }

    /// <summary>
    /// Step 2 of registration: atomically verifies the phone OTP against the pending state
    /// and consumes the ticket (per-ticket lock in the store), then creates the account,
    /// its profile/consent rows and the session.
    /// </summary>
    public async Task<AuthResponse> CompleteRegistrationAsync(CompleteRegistrationRequest request, CancellationToken ct = default)
    {
        if (!Guid.TryParse(request.RegistrationTicket, out var pendingId))
        {
            throw new AppException(422, ErrorCodes.RegistrationExpired);
        }

        // The presented code is hashed under the ticket's purpose; the store then decides
        // atomically under a per-ticket lock: unknown ticket / expired code / too many
        // attempts / wrong code (incrementing) / success (deleting the pending state).
        var probe = await _pendingStore.GetAsync(pendingId, ct);
        if (probe is null)
        {
            throw new AppException(422, ErrorCodes.RegistrationExpired);
        }

        var purpose = RegisterPurpose(probe.Pending.Phone);
        var presentedHash = _otp.Hash(pendingId, purpose, request.Code);
        var result = await _pendingStore.ConsumeAsync(pendingId, presentedHash, _otp.MaxAttempts, _clock.UtcNow, ct);

        switch (result.Status)
        {
            case PendingConsumeStatus.TicketUnknown:
                throw new AppException(422, ErrorCodes.RegistrationExpired);
            case PendingConsumeStatus.CodeExpired:
                throw new AppException(422, ErrorCodes.OtpExpired);
            case PendingConsumeStatus.TooManyAttempts:
                throw new AppException(422, ErrorCodes.OtpTooManyAttempts);
            case PendingConsumeStatus.Invalid:
                throw new AppException(422, ErrorCodes.OtpInvalid,
                    $"{ArabicMessages.For(ErrorCodes.OtpInvalid)} المحاولات المتبقية: {result.AttemptsLeft}");
        }

        var record = result.Record!;

        // Uniqueness is re-checked at creation time: another account may have taken the
        // email or the number while the code was on its way.
        if (await _db.UserAccounts.AnyAsync(a => a.Email == record.Pending.Email, ct))
        {
            throw AppException.Conflict(ErrorCodes.EmailAlreadyExists);
        }

        if (await _db.UserAccounts.AnyAsync(a => a.Phone == record.Pending.Phone, ct))
        {
            throw AppException.Conflict(ErrorCodes.PhoneAlreadyExists);
        }

        try
        {
            return await CreateAccountFromPendingAsync(record.Pending, ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // The race the re-check cannot close: the email or phone was taken between
            // the check and the insert - including a concurrent complete of the same
            // ticket. The unique constraints make one winner; the loser gets a clean 409.
            throw AppException.Conflict(ErrorCodes.Conflict);
        }
    }

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.ToString().Contains("UQ_USER_ACCOUNT", StringComparison.OrdinalIgnoreCase) ||
        ex.ToString().Contains("UX_USER_ACCOUNT", StringComparison.OrdinalIgnoreCase) ||
        ex.ToString().Contains("UNIQUE constraint", StringComparison.OrdinalIgnoreCase);

    /// <summary>Issues a fresh code for an existing pending registration.</summary>
    public async Task ResendRegistrationCodeAsync(ResendRegistrationCodeRequest request, CancellationToken ct = default)
    {
        if (!Guid.TryParse(request.RegistrationTicket, out var pendingId))
        {
            throw new AppException(422, ErrorCodes.RegistrationExpired);
        }

        var record = await _pendingStore.GetAsync(pendingId, ct);
        if (record is null)
        {
            throw new AppException(422, ErrorCodes.RegistrationExpired);
        }

        var purpose = RegisterPurpose(record.Pending.Phone);
        var now = _clock.UtcNow;

        // Resends renew the code but cannot keep a pending registration alive forever:
        // the whole flow is bounded to three code lifetimes from the first issue.
        var maxLifetime = TimeSpan.FromMinutes(_otp.ExpiryMinutes * 3);
        if (now - record.FirstIssuedAt >= maxLifetime)
        {
            throw new AppException(422, ErrorCodes.RegistrationExpired);
        }

        await EnsureTargetCooldownAsync(record.Pending.Phone, ct);
        await _otp.EnsureCanSendAsync(pendingId, purpose, ct);

        var code = _otp.GenerateCode();
        var renewedUntil = now.AddMinutes(_otp.ExpiryMinutes);
        var lifetimeEnd = record.FirstIssuedAt.Add(maxLifetime);
        var renewed = record with
        {
            CodeHash = _otp.Hash(pendingId, purpose, code),
            ExpiresAt = renewedUntil < lifetimeEnd ? renewedUntil : lifetimeEnd
        };
        await _pendingStore.SaveAsync(pendingId, renewed, renewed.ExpiresAt - now, ct);

        await _sms.SendAsync(record.Pending.Phone, $"رمز التحقق الخاص بك في همزة وصل: {code}", ct);
        await _otp.MarkSentAsync(pendingId, purpose, ct);
        await MarkTargetCooldownAsync(record.Pending.Phone, ct);
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.EmailOrPhone)) request.EmailOrPhone = request.Email ?? string.Empty;
        AppUser? appUser;
        if (request.EmailOrPhone.Contains('@', StringComparison.Ordinal))
        {
            appUser = await _users.FindByEmailAsync(request.EmailOrPhone.Trim().ToLowerInvariant());
        }
        else
        {
            var phone = PhoneNumberNormalizer.TryNormalize(request.EmailOrPhone);
            if (phone is null) throw new AppException(401, ErrorCodes.InvalidCredentials);
            appUser = await _db.Users.FirstOrDefaultAsync(u => u.PhoneNumber == phone, ct);
        }

        if (appUser is null)
        {
            // Hash the password against a probe account so the response time does not
            // reveal whether the account exists.
            _ = _users.PasswordHasher.HashPassword(_lockoutProbe, request.Password);
            throw new AppException(401, ErrorCodes.InvalidCredentials);
        }

        if (await _users.IsLockedOutAsync(appUser))
        {
            throw new AppException(401, ErrorCodes.InvalidCredentials);
        }

        if (!await _users.CheckPasswordAsync(appUser, request.Password))
        {
            // The failed attempt is counted so the account is locked after the configured
            // number of tries (Identity lockout).
            await _users.AccessFailedAsync(appUser);
            throw new AppException(401, ErrorCodes.InvalidCredentials);
        }

        var account = await GetAccountAsync(appUser.Id, ct);
        EnsureNotSuspended(account);
        await RequireSecondFactorAsync(appUser, request.TwoFactorCode, request.RecoveryCode);
        await _users.ResetAccessFailedCountAsync(appUser);

        var displayName = await GetDisplayNameAsync(appUser.Id, ct);
        return await CreateSessionAsync(account, account.Role.RoleName, displayName, null, ct);
    }

    // ---- pending two-step token: handed out with the 403 TWO_FACTOR_REQUIRED, exchanged at POST /auth/2fa/verify ----
    private const string Pending2faPurpose = "pending-2fa";

    private string IssuePending2faToken(Guid userId)
    {
        var exp = new DateTimeOffset(_clock.UtcNow.AddMinutes(5)).ToUnixTimeSeconds();
        return $"{userId:N}.{exp}.{Uri.EscapeDataString(_otp.Hash(userId, Pending2faPurpose, exp.ToString()))}";
    }

    private Guid ParsePending2faToken(string? token)
    {
        var parts = (token ?? string.Empty).Split('.');
        if (parts.Length == 3 && Guid.TryParseExact(parts[0], "N", out var userId) && long.TryParse(parts[1], out var exp)
            && exp >= new DateTimeOffset(_clock.UtcNow).ToUnixTimeSeconds()
            && _otp.Verify(userId, Pending2faPurpose, exp.ToString(), Uri.UnescapeDataString(parts[2])))
        {
            return userId;
        }

        throw new AppException(401, ErrorCodes.TwoFactorInvalid, "رمز الجلسة المعلّقة غير صالح أو منتهي. سجّل الدخول من جديد.");
    }

    public Task CheckPendingTwoFactorAsync(string pendingToken, CancellationToken ct = default)
    {
        ParsePending2faToken(pendingToken);
        return Task.CompletedTask;
    }

    public async Task<AuthResponse> VerifyPendingTwoFactorAsync(string pendingToken, string code, CancellationToken ct = default)
    {
        var userId = ParsePending2faToken(pendingToken);
        var appUser = await GetAppUserAsync(userId);
        if (!appUser.TwoFactorEnabled || await _users.IsLockedOutAsync(appUser)) throw new AppException(401, ErrorCodes.TwoFactorInvalid);
        var account = await GetAccountAsync(userId, ct);
        EnsureNotSuspended(account);
        if (!await CheckSecondFactorAsync(appUser, code, null))
        {
            await _users.AccessFailedAsync(appUser);
            throw new AppException(401, ErrorCodes.TwoFactorInvalid);
        }

        await _users.ResetAccessFailedCountAsync(appUser);
        return await CreateSessionAsync(account, account.Role.RoleName, await GetDisplayNameAsync(userId, ct), null, ct);
    }

    // ---- onboarding OTP (before an account exists): send a code, verify it, get a signed verification token ----
    private sealed record OnboardingOtp(string Hash, int Attempts);

    private static Guid OnboardingId(string channel, string target) =>
        new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes($"{channel}:{target}")));

    private string NormalizeOnboardingTarget(string channel, string target)
    {
        if (channel == "phone")
            return PhoneNumberNormalizer.TryNormalize(target) ?? throw AppException.Validation(new Dictionary<string, string[]> { ["target"] = ["رقم الهاتف غير صحيح."] });
        if (channel == "email")
        {
            var email = (target ?? string.Empty).Trim().ToLowerInvariant();
            if (!email.Contains('@', StringComparison.Ordinal) || email.Length > 256)
                throw AppException.Validation(new Dictionary<string, string[]> { ["target"] = ["البريد الإلكتروني غير صحيح."] });
            return email;
        }

        throw AppException.Validation(new Dictionary<string, string[]> { ["channel"] = ["القناة لازم تكون phone أو email."] });
    }

    public async Task SendOnboardingOtpAsync(string channel, string target, CancellationToken ct = default)
    {
        target = NormalizeOnboardingTarget(channel, target);
        var id = OnboardingId(channel, target);
        var purpose = $"onboarding:{channel}";
        await EnsureTargetCooldownAsync(target, ct);
        await _otp.EnsureCanSendAsync(id, purpose, ct);
        var code = _otp.GenerateCode();
        await _cache.SetStringAsync($"onb:{channel}:{target}", JsonSerializer.Serialize(new OnboardingOtp(_otp.Hash(id, purpose, code), 0)),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(_otp.ExpiryMinutes) }, ct);
        if (channel == "phone") await _sms.SendAsync(target, $"رمز التحقق الخاص بك في همزة وصل: {code}", ct);
        else await _email.SendAsync(target, "رمز التحقق - همزة وصل", $"<p>رمز التحقق الخاص بك:</p><p dir=\"ltr\"><strong>{code}</strong></p>", ct);
        await _otp.MarkSentAsync(id, purpose, ct);
        await MarkTargetCooldownAsync(target, ct);
    }

    public async Task<OnboardingVerificationResponse> VerifyOnboardingOtpAsync(string target, string code, CancellationToken ct = default)
    {
        string? channel = null, normalized = null;
        foreach (var c in new[] { "phone", "email" })
        {
            if (c == "phone" && PhoneNumberNormalizer.TryNormalize(target) is { } p && await _cache.GetStringAsync($"onb:phone:{p}", ct) is not null) { channel = c; normalized = p; break; }
            if (c == "email" && target.Contains('@', StringComparison.Ordinal) && await _cache.GetStringAsync($"onb:email:{target.Trim().ToLowerInvariant()}", ct) is not null) { channel = c; normalized = target.Trim().ToLowerInvariant(); break; }
        }

        if (channel is null || normalized is null) throw new AppException(422, ErrorCodes.OtpExpired);
        var key = $"onb:{channel}:{normalized}";
        var gate = OtpGates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var entry = JsonSerializer.Deserialize<OnboardingOtp>((await _cache.GetStringAsync(key, ct))!)!;
            if (entry.Attempts >= _otp.MaxAttempts) throw new AppException(422, ErrorCodes.OtpTooManyAttempts);
            var id = OnboardingId(channel, normalized);
            if (!_otp.Verify(id, $"onboarding:{channel}", (code ?? string.Empty).Trim(), entry.Hash))
            {
                await _cache.SetStringAsync(key, JsonSerializer.Serialize(entry with { Attempts = entry.Attempts + 1 }),
                    new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(_otp.ExpiryMinutes) }, ct);
                throw new AppException(422, ErrorCodes.OtpInvalid);
            }

        }
        finally
        {
            gate.Release();
        }

        await _cache.RemoveAsync(key, ct);
        var expires = _clock.UtcNow.AddMinutes(30);
        var exp = new DateTimeOffset(expires).ToUnixTimeSeconds();
        var payload = $"{channel}|{normalized}|{exp}";
        var token = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(payload)).Replace('+', '-').Replace('/', '_').TrimEnd('=') + "." +
                    Uri.EscapeDataString(_otp.Hash(OnboardingId(channel, normalized), "onboarding-token", exp.ToString()));
        return new OnboardingVerificationResponse(token, expires);
    }

    /// <summary>Returns channel and target when the token is genuine and not expired; otherwise null.</summary>
    private (string Channel, string Target)? ReadVerificationToken(string? token)
    {
        try
        {
            var parts = (token ?? string.Empty).Split('.');
            if (parts.Length != 2) return null;
            var b64 = parts[0].Replace('-', '+').Replace('_', '/');
            b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
            var payload = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(b64)).Split('|');
            if (payload.Length != 3 || !long.TryParse(payload[2], out var exp) || exp < new DateTimeOffset(_clock.UtcNow).ToUnixTimeSeconds()) return null;
            return _otp.Verify(OnboardingId(payload[0], payload[1]), "onboarding-token", payload[2], Uri.UnescapeDataString(parts[1])) ? (payload[0], payload[1]) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public async Task<RegisterOutcome> RegisterWithVerificationAsync(RegisterRequest request, string? verificationToken, CancellationToken ct = default)
    {
        var proof = ReadVerificationToken(verificationToken);
        var phone = PhoneNumberNormalizer.TryNormalize(request.Phone);
        if (proof is { Channel: "phone" } p && phone is not null && p.Target == phone)
        {
            // The phone was already proven with a code: run every check of step 1, then create the account directly.
            var pending = await BuildPendingAsync(request, ct);
            return new RegisterOutcome(null, await CreateAccountFromPendingAsync(pending, ct));
        }

        return new RegisterOutcome(await RegisterAsync(request, ct), null);
    }

    public async Task<GoogleAuthResponse> GoogleAsync(GoogleAuthRequest request, CancellationToken ct = default)
    {
        var googleUser = await _google.ValidateAsync(request.IdToken, ct);
        if (googleUser is null || !googleUser.EmailVerified)
        {
            throw new AppException(401, ErrorCodes.GoogleTokenInvalid);
        }

        var email = googleUser.Email.Trim().ToLowerInvariant();
        var existing = await _db.UserAccounts.Include(a => a.Role)
            .FirstOrDefaultAsync(a => a.Email == email, ct);

        if (existing is not null)
        {
            EnsureNotSuspended(existing);
            var existingAppUser = await _users.FindByIdAsync(existing.UserId.ToString());
            if (existingAppUser is null) throw new AppException(401, ErrorCodes.GoogleTokenInvalid);
            await RequireSecondFactorAsync(existingAppUser, request.TwoFactorCode, request.RecoveryCode);

            if (!existing.EmailVerified)
            {
                existing.EmailVerified = true;
                existingAppUser.EmailConfirmed = true;
                await _db.SaveChangesAsync(ct);
            }

            var existingDisplayName = await GetDisplayNameAsync(existing.UserId, ct);
            var existingAuth = await CreateSessionAsync(existing, existing.Role.RoleName, existingDisplayName, null, ct);
            return new GoogleAuthResponse(existingAuth, null, null);
        }

        if (string.IsNullOrWhiteSpace(request.Role) || string.IsNullOrWhiteSpace(request.Phone) || !request.TermsAccepted)
        {
            var ticket = _tokens.CreateGoogleRegistrationTicket(email, googleUser.Name, googleUser.Subject);
            return new GoogleAuthResponse(null, new GoogleRegistrationRequiredResponse(
                true, ticket, email, googleUser.Name, RoleNames.PublicRegistration.ToArray()), null);
        }

        // The registration ticket issued by the first pass is verified when the client
        // sends it back: it must be valid and bound to the same Google identity as the
        // ID token in this request. Clients that re-send only the ID token keep working.
        if (!string.IsNullOrWhiteSpace(request.RegistrationTicket))
        {
            var ticket = _tokens.ValidateGoogleRegistrationTicket(request.RegistrationTicket);
            if (ticket is null
                || !string.Equals(ticket.Email, email, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(ticket.GoogleSubject, googleUser.Subject, StringComparison.Ordinal))
            {
                throw new AppException(401, ErrorCodes.GoogleTokenInvalid);
            }
        }

        if (!RoleNames.PublicRegistration.Contains(request.Role))
        {
            throw AppException.Validation(new Dictionary<string, string[]> { ["role"] = ["نوع الحساب غير صحيح."] });
        }

        var phone = PhoneNumberNormalizer.TryNormalize(request.Phone)
                    ?? throw AppException.Validation(new Dictionary<string, string[]> { ["phone"] = ["رقم الهاتف غير صحيح."] });

        if (await _db.UserAccounts.AnyAsync(a => a.Phone == phone && a.Email != email, ct))
        {
            throw AppException.Conflict(ErrorCodes.PhoneAlreadyExists);
        }

        var displayName = string.IsNullOrWhiteSpace(googleUser.Name) ? email : googleUser.Name!;

        // New Google accounts follow the same rule as password registration: no account
        // row exists until phone ownership is proven by OTP. The email is already verified
        // by Google, so the completed account starts with EmailVerified = true.
        var pending = new PendingRegistration(
            Provider: PendingRegistrationProviders.Google,
            Role: request.Role,
            DisplayName: displayName,
            Email: email,
            Phone: phone,
            PasswordHash: null,
            GoogleSubject: googleUser.Subject,
            PolicyVersion: string.IsNullOrWhiteSpace(request.PolicyVersion) ? "1.0" : request.PolicyVersion.Trim());

        var pendingResponse = await StartPendingRegistrationAsync(pending, ct);
        return new GoogleAuthResponse(null, null, pendingResponse);
    }

    public async Task<AuthResponse> RefreshAsync(RefreshRequest request, CancellationToken ct = default)
    {
        var payload = _tokens.ValidateRefreshToken(request.RefreshToken);
        if (payload is null) throw AppException.Unauthorized();

        var row = await _db.UserTokens.FirstOrDefaultAsync(t =>
            t.UserId == payload.UserId &&
            t.LoginProvider == RefreshProvider &&
            t.Name == $"refresh:{payload.TokenId}", ct);

        if (row is null || !FixedTimeEquals(row.Value, _tokens.HashRefreshToken(request.RefreshToken)))
        {
            // F-16: a validly signed token with no matching stored row was already rotated (or logged out).
            // Someone is replaying a stolen or old token, so every session of the user ends here.
            await RevokeAllRefreshTokensAsync(payload.UserId, ct);

            throw AppException.Unauthorized();
        }

        var account = await GetAccountAsync(payload.UserId, ct);
        EnsureNotSuspended(account);
        var displayName = await GetDisplayNameAsync(payload.UserId, ct);
        return await CreateSessionAsync(account, account.Role.RoleName, displayName, row, ct);
    }

    public async Task LogoutAsync(Guid userId, string? refreshToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            await RevokeAllRefreshTokensAsync(userId, ct);
            return;
        }

        var payload = _tokens.ValidateRefreshToken(refreshToken);
        if (payload is null || payload.UserId != userId)
        {
            await RevokeAllRefreshTokensAsync(userId, ct);
            return;
        }

        await _db.UserTokens
            .Where(t => t.UserId == userId && t.LoginProvider == RefreshProvider && t.Name == $"refresh:{payload.TokenId}")
            .ExecuteDeleteAsync(ct);
    }

    public async Task ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken ct = default)
    {
        // F-15: known and unknown addresses take the same time, and the email goes out in the
        // background, so response timing does not reveal which addresses are registered.
        var started = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var appUser = await _users.FindByEmailAsync(request.Email.Trim().ToLowerInvariant());
            if (appUser is null) return;

            // The email address travels inside the code, so the reset call needs only the code.
            var token = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(appUser.Email!))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_')
                + "." + await _users.GeneratePasswordResetTokenAsync(appUser);
            var body = $"""
                <p>لإعادة تعيين كلمة المرور، استخدم الرمز التالي:</p>
                <p dir="ltr"><strong>{System.Net.WebUtility.HtmlEncode(token)}</strong></p>
                <p>إذا لم تطلب ذلك، تجاهل هذه الرسالة.</p>
                """;
            const string subject = "إعادة تعيين كلمة المرور - همزة وصل";
            if (_emailQueue is not null) _emailQueue.Enqueue(appUser.Email!, subject, body);
            else await _email.SendAsync(appUser.Email!, subject, body, ct);
        }
        finally
        {
            var floor = TimeSpan.FromMilliseconds(ForgotPasswordMinimumMilliseconds);
            if (started.Elapsed < floor) await Task.Delay(floor - started.Elapsed, ct);
        }
    }

    internal const int ForgotPasswordMinimumMilliseconds = 400;

    public async Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct = default)
    {
        var email = request.Email?.Trim() ?? string.Empty;
        var resetToken = request.Token;
        var dot = resetToken.IndexOf('.', StringComparison.Ordinal);
        if (dot > 0)
        {
            try
            {
                var b64 = resetToken[..dot].Replace('-', '+').Replace('_', '/');
                b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
                if (email.Length == 0) email = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(b64));
                resetToken = resetToken[(dot + 1)..];
            }
            catch (FormatException)
            {
                throw new AppException(400, ErrorCodes.OtpInvalid, "رمز إعادة التعيين غير صحيح.");
            }
        }

        var appUser = email.Length == 0 ? null : await _users.FindByEmailAsync(email.ToLowerInvariant());

        // The same answer for an unknown address and for a wrong token: the endpoint must
        // not reveal which addresses are registered.
        if (appUser is null)
        {
            throw new AppException(400, ErrorCodes.OtpInvalid, "رمز إعادة التعيين غير صحيح.");
        }

        var result = await _users.ResetPasswordAsync(appUser, resetToken, request.NewPassword);
        if (!result.Succeeded)
        {
            throw new AppException(400, ErrorCodes.OtpInvalid, "رمز إعادة التعيين غير صحيح.");
        }

        await RevokeAllRefreshTokensAsync(appUser.Id, ct);
    }

    // ---- two-step verification (authenticator app + recovery codes, stored by ASP.NET Identity) ----
    private const string AuthenticatorIssuer = "HamzetWasl";
    private const string IdentityTokenProvider = "[AspNetUserStore]";

    private static string CleanCode(string? code) =>
        (code ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal).Trim();

    /// <summary>True when the code is a valid authenticator code; otherwise tries it as a one-time recovery code.</summary>
    private async Task<bool> CheckSecondFactorAsync(AppUser appUser, string? totp, string? recovery)
    {
        var app = CleanCode(totp);
        if (app.Length > 0
            && await _users.VerifyTwoFactorTokenAsync(appUser, _users.Options.Tokens.AuthenticatorTokenProvider, app))
        {
            return true;
        }

        var rec = CleanCode(recovery);
        if (rec.Length == 0 && app.Length > 0 && app.Length != 6) rec = app; // a recovery code typed in the code field
        if (rec.Length > 0)
        {
            var redeemed = await _users.RedeemTwoFactorRecoveryCodeAsync(appUser, rec);
            return redeemed.Succeeded;
        }

        return false;
    }

    /// <summary>Login step after the password (or Google identity) was accepted.</summary>
    private async Task RequireSecondFactorAsync(AppUser appUser, string? totp, string? recovery)
    {
        if (!appUser.TwoFactorEnabled) return;
        if (CleanCode(totp).Length == 0 && CleanCode(recovery).Length == 0)
            throw new AppException(403, ErrorCodes.TwoFactorRequired, null,
                new Dictionary<string, string[]> { ["pending_2fa_token"] = [IssuePending2faToken(appUser.Id)] });
        if (!await CheckSecondFactorAsync(appUser, totp, recovery))
        {
            await _users.AccessFailedAsync(appUser);
            throw new AppException(401, ErrorCodes.TwoFactorInvalid);
        }
    }

    private async Task<AppUser> GetAppUserAsync(Guid userId) =>
        await _users.FindByIdAsync(userId.ToString()) ?? throw AppException.NotFound();

    public async Task<TwoFactorStatusDto> GetTwoFactorStatusAsync(Guid userId, CancellationToken ct = default)
    {
        var appUser = await GetAppUserAsync(userId);
        return new TwoFactorStatusDto(appUser.TwoFactorEnabled, appUser.TwoFactorEnabled ? await _users.CountRecoveryCodesAsync(appUser) : 0);
    }

    public async Task<TwoFactorSetupDto> BeginTwoFactorSetupAsync(Guid userId, CancellationToken ct = default)
    {
        var appUser = await GetAppUserAsync(userId);
        if (appUser.TwoFactorEnabled) throw AppException.Conflict(ErrorCodes.TwoFactorAlreadyEnabled);
        await _users.ResetAuthenticatorKeyAsync(appUser);
        var key = await _users.GetAuthenticatorKeyAsync(appUser) ?? throw new InvalidOperationException("Authenticator key was not created.");
        var label = Uri.EscapeDataString($"{AuthenticatorIssuer}:{appUser.Email}");
        var uri = $"otpauth://totp/{label}?secret={key}&issuer={AuthenticatorIssuer}&digits=6";
        var spaced = string.Join(' ', Enumerable.Range(0, (key.Length + 3) / 4).Select(i => key.Substring(i * 4, Math.Min(4, key.Length - i * 4))));
        return new TwoFactorSetupDto(spaced, uri);
    }

    public async Task<TwoFactorRecoveryCodesDto> EnableTwoFactorAsync(Guid userId, string code, CancellationToken ct = default)
    {
        var appUser = await GetAppUserAsync(userId);
        if (appUser.TwoFactorEnabled) throw AppException.Conflict(ErrorCodes.TwoFactorAlreadyEnabled);
        if (await _users.GetAuthenticatorKeyAsync(appUser) is null)
            throw new AppException(409, ErrorCodes.InvalidState, "ابدأ الإعداد الأول (POST /auth/2fa/setup).");
        var clean = CleanCode(code);
        if (clean.Length == 0 || !await _users.VerifyTwoFactorTokenAsync(appUser, _users.Options.Tokens.AuthenticatorTokenProvider, clean))
            throw new AppException(400, ErrorCodes.TwoFactorInvalid);
        await _users.SetTwoFactorEnabledAsync(appUser, true);
        var codes = await _users.GenerateNewTwoFactorRecoveryCodesAsync(appUser, 10) ?? [];
        return new TwoFactorRecoveryCodesDto(codes.ToList());
    }

    private async Task<AppUser> RequireConfirmedAsync(Guid userId, TwoFactorConfirmRequest request)
    {
        var appUser = await GetAppUserAsync(userId);
        if (!appUser.TwoFactorEnabled) throw new AppException(409, ErrorCodes.TwoFactorNotEnabled);
        if (!string.IsNullOrEmpty(appUser.PasswordHash)
            && (string.IsNullOrEmpty(request.Password) || !await _users.CheckPasswordAsync(appUser, request.Password)))
        {
            throw new AppException(401, ErrorCodes.InvalidCredentials);
        }

        if (!await CheckSecondFactorAsync(appUser, request.Code, null))
        {
            await _users.AccessFailedAsync(appUser);
            throw new AppException(400, ErrorCodes.TwoFactorInvalid);
        }

        return appUser;
    }

    public async Task DisableTwoFactorAsync(Guid userId, TwoFactorConfirmRequest request, CancellationToken ct = default)
    {
        var appUser = await RequireConfirmedAsync(userId, request);
        await _users.SetTwoFactorEnabledAsync(appUser, false);
        await _users.RemoveAuthenticationTokenAsync(appUser, IdentityTokenProvider, "AuthenticatorKey");
        await _users.RemoveAuthenticationTokenAsync(appUser, IdentityTokenProvider, "RecoveryCodes");
    }

    public async Task<TwoFactorRecoveryCodesDto> RegenerateRecoveryCodesAsync(Guid userId, TwoFactorConfirmRequest request, CancellationToken ct = default)
    {
        var appUser = await RequireConfirmedAsync(userId, request);
        var codes = await _users.GenerateNewTwoFactorRecoveryCodesAsync(appUser, 10) ?? [];
        return new TwoFactorRecoveryCodesDto(codes.ToList());
    }

    public async Task ChangePasswordAsync(Guid userId, ChangePasswordRequest request, CancellationToken ct = default)
    {
        var appUser = await _users.FindByIdAsync(userId.ToString());
        if (appUser is null) throw AppException.NotFound();

        var result = await _users.ChangePasswordAsync(appUser, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded) throw ToValidationException(result);

        await RevokeAllRefreshTokensAsync(userId, ct);
    }

    public async Task SendEmailCodeAsync(Guid userId, CancellationToken ct = default)
    {
        var account = await GetAccountAsync(userId, ct);
        if (account.EmailVerified) return;

        await _otp.EnsureCanSendAsync(userId, EmailPurpose, ct);
        var code = _otp.GenerateCode();
        var now = _clock.UtcNow;

        await _db.EmailVerifications
            .Where(v => v.UserId == userId && v.VerifiedAt == null)
            .ExecuteDeleteAsync(ct);

        _db.EmailVerifications.Add(new EmailVerification
        {
            VerificationId = Guid.NewGuid(),
            UserId = userId,
            CodeHash = _otp.Hash(userId, EmailPurpose, code),
            ExpiresAt = now.AddMinutes(_otp.ExpiryMinutes)
        });
        await _db.SaveChangesAsync(ct);

        await _email.SendAsync(
            account.Email,
            "رمز التحقق - همزة وصل",
            $"<p>رمز التحقق الخاص بك هو:</p><p dir=\"ltr\" style=\"font-size:24px\"><strong>{code}</strong></p><p>الرمز صالح لمدة {_otp.ExpiryMinutes} دقائق.</p>",
            ct);

        await _otp.MarkSentAsync(userId, EmailPurpose, ct);
    }

    public async Task VerifyEmailAsync(Guid userId, string code, CancellationToken ct = default)
    {
        var verification = await _db.EmailVerifications
            .Where(v => v.UserId == userId && v.VerifiedAt == null)
            .OrderByDescending(v => v.VerificationId)
            .FirstOrDefaultAsync(ct);

        await VerifyOtpAsync(verification?.ExpiresAt, verification?.CodeHash, userId, EmailPurpose, code, ct);

        verification!.VerifiedAt = _clock.UtcNow;
        var account = await GetAccountAsync(userId, ct);
        account.EmailVerified = true;
        var appUser = await _users.FindByIdAsync(userId.ToString());
        if (appUser is not null)
        {
            appUser.EmailConfirmed = true;
            await _users.UpdateAsync(appUser);
        }
        await _db.SaveChangesAsync(ct);
        await _otp.ResetAttemptsAsync(userId, EmailPurpose, ct);
    }

    public async Task SendPhoneCodeAsync(Guid userId, string phone, CancellationToken ct = default)
    {
        var normalized = PhoneNumberNormalizer.TryNormalize(phone)
                         ?? throw AppException.Validation(new Dictionary<string, string[]> { ["phone"] = ["رقم الهاتف غير صحيح."] });

        // The number is not written to the account before it is proven: it is kept as a
        // pending number until the code is verified. The account therefore keeps the
        // number it owns, and another account cannot take a number over silently.
        var purpose = $"{PhonePurpose}:{normalized}";

        // One code per target number and per minute: the endpoint cannot be used to
        // flood an arbitrary number with messages.
        await EnsureTargetCooldownAsync(normalized, ct);
        await _otp.EnsureCanSendAsync(userId, purpose, ct);

        var code = _otp.GenerateCode();
        var now = _clock.UtcNow;
        await _db.PhoneVerifications
            .Where(v => v.UserId == userId && v.VerifiedAt == null)
            .ExecuteDeleteAsync(ct);

        _db.PhoneVerifications.Add(new PhoneVerification
        {
            VerificationId = Guid.NewGuid(),
            UserId = userId,
            CodeHash = _otp.Hash(userId, purpose, code),
            ExpiresAt = now.AddMinutes(_otp.ExpiryMinutes)
        });
        await _db.SaveChangesAsync(ct);

        await _cache.SetStringAsync(PendingPhoneKey(userId), normalized,
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(_otp.ExpiryMinutes) }, ct);

        await _sms.SendAsync(normalized, $"رمز التحقق الخاص بك في همزة وصل: {code}", ct);
        await _otp.MarkSentAsync(userId, purpose, ct);
        await MarkTargetCooldownAsync(normalized, ct);
    }

    public async Task VerifyPhoneAsync(Guid userId, string code, CancellationToken ct = default)
    {
        var pending = await _cache.GetStringAsync(PendingPhoneKey(userId), ct);
        if (string.IsNullOrWhiteSpace(pending))
        {
            throw new AppException(422, ErrorCodes.VerificationIncomplete, "لا يوجد رقم هاتف قيد التحقق.");
        }

        var purpose = $"{PhonePurpose}:{pending}";
        var verification = await _db.PhoneVerifications
            .Where(v => v.UserId == userId && v.VerifiedAt == null)
            .OrderByDescending(v => v.VerificationId)
            .FirstOrDefaultAsync(ct);

        await VerifyOtpAsync(verification?.ExpiresAt, verification?.CodeHash, userId, purpose, code, ct);

        // The uniqueness is checked once the ownership of the number is proven, so the
        // endpoint cannot be used to find out which numbers are registered.
        if (await _db.UserAccounts.AnyAsync(a => a.Phone == pending && a.UserId != userId, ct))
        {
            throw AppException.Conflict(ErrorCodes.PhoneAlreadyExists);
        }

        verification!.VerifiedAt = _clock.UtcNow;
        var account = await GetAccountAsync(userId, ct);
        account.Phone = pending;
        account.PhoneVerified = true;
        var appUser = await _users.FindByIdAsync(userId.ToString());
        if (appUser is not null)
        {
            appUser.PhoneNumber = pending;
            appUser.PhoneNumberConfirmed = true;
            await _users.UpdateAsync(appUser);
        }
        await _db.SaveChangesAsync(ct);
        await _otp.ResetAttemptsAsync(userId, purpose, ct);
        await _cache.RemoveAsync(PendingPhoneKey(userId), ct);
    }

    private static string PendingPhoneKey(Guid userId) => $"phone:pending:{userId:N}";

    private static class PendingRegistrationProviders
    {
        public const string Password = "password";
        public const string Google = "google";
    }

    private static string RegisterPurpose(string phone) => $"register:{phone}";

    private async Task<RegisterPendingResponse> StartPendingRegistrationAsync(PendingRegistration pending, CancellationToken ct)
    {
        var pendingId = Guid.NewGuid();
        var purpose = RegisterPurpose(pending.Phone);

        // The same flood guards as the post-registration phone endpoint: one code per
        // target number per minute and a per-pending resend cooldown.
        await EnsureTargetCooldownAsync(pending.Phone, ct);
        await _otp.EnsureCanSendAsync(pendingId, purpose, ct);

        var code = _otp.GenerateCode();
        var now = _clock.UtcNow;
        var record = new PendingRegistrationRecord(
            pending, _otp.Hash(pendingId, purpose, code), now.AddMinutes(_otp.ExpiryMinutes), now);
        await _pendingStore.SaveAsync(pendingId, record, TimeSpan.FromMinutes(_otp.ExpiryMinutes), ct);

        await _sms.SendAsync(pending.Phone, $"رمز التحقق الخاص بك في همزة وصل: {code}", ct);
        await _otp.MarkSentAsync(pendingId, purpose, ct);
        await MarkTargetCooldownAsync(pending.Phone, ct);

        return new RegisterPendingResponse(true, pendingId.ToString("N"), record.ExpiresAt, pending.Phone);
    }

    private async Task<AuthResponse> CreateAccountFromPendingAsync(PendingRegistration pending, CancellationToken ct)
    {
        var role = await _db.AccountRoles.SingleOrDefaultAsync(r => r.RoleName == pending.Role, ct)
                   ?? throw new AppException(500, ErrorCodes.InternalError, "تعذر تحميل نوع الحساب.");

        var now = _clock.UtcNow;
        var userId = Guid.NewGuid();
        var isOrganization = RoleNames.IsOrganization(pending.Role);
        var isGoogle = pending.Provider == PendingRegistrationProviders.Google;

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);

        var account = new UserAccount
        {
            UserId = userId,
            RoleId = role.RoleId,
            Email = pending.Email,
            EmailVerified = isGoogle,
            Phone = pending.Phone,
            PhoneVerified = true,
            AccountStatus = isOrganization ? AccountStatuses.PendingApproval : AccountStatuses.Active,
            CreatedAt = now
        };
        _db.UserAccounts.Add(account);

        _db.UserProfiles.Add(new UserProfile
        {
            UserId = userId,
            DisplayName = pending.DisplayName,
            Visibility = ProfileVisibilities.Public
        });

        _db.ConsentRecords.Add(new ConsentRecord
        {
            ConsentId = Guid.NewGuid(),
            UserId = userId,
            Purpose = ConsentPurposes.Terms,
            PolicyVersion = pending.PolicyVersion,
            GrantedAt = now
        });

        if (pending.Role == RoleNames.Volunteer)
        {
            _db.VolunteerProfiles.Add(new VolunteerProfile
            {
                UserId = userId,
                HelpMode = HelpModes.OnlineOnly,
                ServiceArea = string.Empty,
                SkillLevel = SkillLevels.Beginner,
                WeeklyHours = 1,
                VerificationStatus = VerificationStatuses.Unverified
            });
        }

        if (isOrganization)
        {
            _db.Organizations.Add(new Organization
            {
                OrganizationId = Guid.NewGuid(),
                OwnerUserId = userId,
                OrganizationType = pending.Role,
                Name = pending.DisplayName,
                ApprovalStatus = OrganizationApprovalStatuses.Pending
            });
        }

        await _db.SaveChangesAsync(ct);

        var appUser = new AppUser
        {
            Id = userId,
            UserName = pending.Email,
            Email = pending.Email,
            EmailConfirmed = isGoogle,
            PhoneNumber = pending.Phone,
            PhoneNumberConfirmed = true,
            UserAccount = account
        };

        // Password registrations reuse the hash produced in step 1 (the plaintext never
        // touches the pending state); Google registrations have no local password.
        if (!isGoogle)
        {
            appUser.PasswordHash = pending.PasswordHash;
        }

        var createResult = await _users.CreateAsync(appUser);
        if (!createResult.Succeeded)
        {
            await transaction.RollbackAsync(ct);
            throw ToValidationException(createResult);
        }

        var response = await CreateSessionAsync(account, pending.Role, pending.DisplayName, null, ct);
        await transaction.CommitAsync(ct);
        return response;
    }

    private async Task EnsureTargetCooldownAsync(string target, CancellationToken ct)
    {
        var key = $"otp:cooldown:target:{target}";
        if (await _cache.GetStringAsync(key, ct) is not null)
        {
            throw new AppException(429, ErrorCodes.OtpResendTooSoon);
        }
    }

    private Task MarkTargetCooldownAsync(string target, CancellationToken ct) =>
        _otp.TargetCooldown <= TimeSpan.Zero
            ? Task.CompletedTask
            : _cache.SetStringAsync($"otp:cooldown:target:{target}", "1",
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = _otp.TargetCooldown }, ct);

    public async Task<UserSessionDto> GetSessionAsync(Guid userId, CancellationToken ct = default)
    {
        var account = await GetAccountAsync(userId, ct);
        var displayName = await GetDisplayNameAsync(userId, ct);
        return new UserSessionDto(account.UserId, account.Role.RoleName, account.AccountStatus, account.Email,
            account.EmailVerified, account.Phone, account.PhoneVerified, displayName);
    }

    private async Task<AuthResponse> CreateSessionAsync(
        UserAccount account,
        string roleName,
        string? displayName,
        IdentityUserToken<Guid>? tokenToRemove,
        CancellationToken ct)
    {
        var session = new UserSessionDto(account.UserId, roleName, account.AccountStatus, account.Email,
            account.EmailVerified, account.Phone, account.PhoneVerified, displayName);
        var access = _tokens.CreateAccessToken(session);
        var refresh = _tokens.CreateRefreshToken(account.UserId);

        _db.UserTokens.Add(new IdentityUserToken<Guid>
        {
            UserId = account.UserId,
            LoginProvider = RefreshProvider,
            Name = $"refresh:{refresh.TokenId}",
            Value = _tokens.HashRefreshToken(refresh.Token)
        });

        if (tokenToRemove is not null)
        {
            _db.UserTokens.Remove(tokenToRemove);
        }

        await _db.SaveChangesAsync(ct);

        return new AuthResponse(
            account.UserId,
            roleName,
            account.AccountStatus,
            account.Email,
            account.EmailVerified,
            account.Phone,
            account.PhoneVerified,
            displayName,
            access.Token,
            access.ExpiresAt,
            refresh.Token,
            refresh.ExpiresAt);
    }

    private async Task VerifyOtpAsync(
        DateTime? expiresAt,
        string? codeHash,
        Guid userId,
        string purpose,
        string code,
        CancellationToken ct)
    {
        if (expiresAt is null || codeHash is null || expiresAt < _clock.UtcNow)
        {
            throw new AppException(422, ErrorCodes.OtpExpired);
        }

        // F-10: check, verify and count inside one critical section per user and purpose,
        // so parallel guesses cannot all read the same attempts value and get past the limit.
        var gate = OtpGates.GetOrAdd($"{userId:N}:{purpose}", _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var attempts = await _otp.GetAttemptsAsync(userId, purpose, ct);
            if (attempts >= _otp.MaxAttempts)
            {
                throw new AppException(422, ErrorCodes.OtpTooManyAttempts);
            }

            if (!_otp.Verify(userId, purpose, code, codeHash))
            {
                var remaining = await _otp.IncrementAttemptsAsync(userId, purpose, ct);
                var left = Math.Max(0, _otp.MaxAttempts - remaining);
                throw new AppException(422, ErrorCodes.OtpInvalid,
                    $"{ArabicMessages.For(ErrorCodes.OtpInvalid)} المحاولات المتبقية: {left}");
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> OtpGates = new();

    private async Task<UserAccount> GetAccountAsync(Guid userId, CancellationToken ct)
    {
        return await _db.UserAccounts
                   .Include(a => a.Role)
                   .FirstOrDefaultAsync(a => a.UserId == userId, ct)
               ?? throw AppException.NotFound();
    }

    private async Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken ct)
    {
        var profile = await _db.UserProfiles.FirstOrDefaultAsync(p => p.UserId == userId, ct);
        if (!string.IsNullOrWhiteSpace(profile?.DisplayName)) return profile.DisplayName;

        var org = await _db.Organizations.FirstOrDefaultAsync(o => o.OwnerUserId == userId, ct);
        return org?.Name;
    }

    private static void EnsureNotSuspended(UserAccount account)
    {
        if (account.AccountStatus == AccountStatuses.Suspended)
        {
            throw AppException.Forbidden(ErrorCodes.AccountSuspended);
        }

        if (account.AccountStatus == AccountStatuses.Banned)
        {
            throw AppException.Forbidden(ErrorCodes.AccountBanned);
        }

        if (account.AccountStatus == AccountStatuses.Deleted)
        {
            throw new AppException(401, ErrorCodes.InvalidCredentials);
        }
    }

    private async Task RevokeAllRefreshTokensAsync(Guid userId, CancellationToken ct)
    {
        await _db.UserTokens
            .Where(t => t.UserId == userId && t.LoginProvider == RefreshProvider)
            .ExecuteDeleteAsync(ct);
    }

    private static bool FixedTimeEquals(string? a, string? b)
    {
        if (a is null || b is null) return false;
        var left = System.Text.Encoding.UTF8.GetBytes(a);
        var right = System.Text.Encoding.UTF8.GetBytes(b);
        return left.Length == right.Length && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(left, right);
    }

    private static AppException ToValidationException(IdentityResult result)
    {
        var errors = result.Errors.Select(e => e.Description).Distinct().ToArray();
        var fields = new Dictionary<string, string[]>();
        if (errors.Any(e => e.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                            e.Contains("Passwords", StringComparison.OrdinalIgnoreCase)))
        {
            fields["password"] = ["كلمة المرور غير صالحة."];
        }
        else
        {
            fields["email"] = errors.Length == 0 ? ["تعذر إنشاء الحساب."] : errors;
        }

        return AppException.Validation(fields);
    }
}
