using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Admin;
using HamzetWasl.Application.Contracts.Auth;
using HamzetWasl.Application.Contracts.Help;
using HamzetWasl.Application.Contracts.Meta;
using HamzetWasl.Application.Contracts.Social;
using HamzetWasl.Application.Contracts.Volunteer;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace HamzetWasl.IntegrationTests;

/// <summary>
/// v2.10: volunteer confirmation, in_progress, online work for unapproved volunteers, open-request
/// filters, post repost, two-step verification, quiz result in the volunteer review, swagger enums.
/// </summary>
[Collection("Api")]
public class GapFixesFlowTests(ApiFixture fixture)
{
    private HttpClient Client => fixture.AnonymousClient;
    private string Suffix { get; } = Guid.NewGuid().ToString("N")[..10];

    private HttpClient Authed(string accessToken)
    {
        var client = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://localhost") });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }

    private string Email(string prefix) => $"{prefix}{Suffix}@example.com";
    private static string Phone() => $"010{DateTime.UtcNow.Ticks % 100_000_000:D8}";

    private async Task<AuthResponse> Register(string role, string name, string email, string phone) =>
        await Client.RegisterVerifiedAsync(fixture.Messages, new
        {
            role,
            name = role is "association" or "company" ? null : name,
            organizationName = role is "association" or "company" ? name : null,
            email, phone, password = "Passw0rd!2026", confirmPassword = "Passw0rd!2026", termsAccepted = true, policyVersion = "1.0"
        });

    private async Task<HttpClient> AdminClient()
    {
        var (_, data, _) = await Client.PostAsync<AuthResponse>("/api/v1/auth/login",
            new { emailOrPhone = "admin@hamzetwasl.local", password = "Admin@12345" });
        return Authed(data!.AccessToken);
    }

    /// <summary>A volunteer who registered but never went through verification (status is not approved).</summary>
    private async Task<(HttpClient Client, AuthResponse Auth)> NewVolunteer(string prefix)
    {
        var auth = await Register("volunteer", "Gap Volunteer " + prefix, Email(prefix), Phone());
        return (Authed(auth.AccessToken), auth);
    }

    private async Task<HttpClient> ApprovedVolunteer(string prefix)
    {
        var phone = Phone();
        var auth = await Register("volunteer", "Gap Approved " + prefix, Email(prefix), phone);
        var client = Authed(auth.AccessToken);
        var admin = await AdminClient();
        await client.PostAsync<object?>("/api/v1/auth/email/send-code");
        await client.PostAsync<object?>("/api/v1/auth/email/verify", new { code = fixture.Factory.Messages.LastCode });
        await client.PostAsync<object?>("/api/v1/auth/phone/send-code", new { phone });
        await client.PostAsync<object?>("/api/v1/auth/phone/verify", new { code = fixture.Factory.Messages.LastCode });
        var jpg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46 };
        foreach (var t in new[] { "national_id_front", "national_id_back", "face_photo" })
            await client.UploadFormAsync<object?>("/api/v1/me/verification/evidence", $"{t}.jpg", jpg, "image/jpeg",
                new Dictionary<string, string> { ["evidenceType"] = t });
        await client.PutAsync<object?>("/api/v1/me/verification/social-links",
            new { links = new[] { new { platform = "facebook", url = "https://facebook.com/example" } } });
        var (_, slot, _) = await admin.PostAsync<InterviewSlotAdminDto>("/api/v1/admin/interview-slots",
            new { startsAt = DateTime.UtcNow.AddDays(30 + Random.Shared.Next(0, 300)).AddHours(Random.Shared.Next(0, 20)), durationMinutes = 30 });
        var (_, booked, _) = await client.PostAsync<VerificationResponse>("/api/v1/me/verification/interview", new { interviewSlotId = slot!.InterviewSlotId });
        var (_, _, err) = await admin.PostAsync<object?>($"/api/v1/admin/volunteer-reviews/{booked!.ReviewId}/decision", new { approve = true, notes = (string?)null });
        Assert.Null(err);
        return client;
    }

    private async Task<HelpRequestDto> NewRequest(HttpClient du, string mode = "online", string area = "القاهرة", int? skillId = null)
    {
        var (s, req, e) = await du.PostAsync<HelpRequestDto>("/api/v1/help/requests",
            new { helpMode = mode, category = "reading", description = "طلب " + Suffix, approximateArea = area, urgency = "normal", skillId });
        Assert.Null(e);
        Assert.Equal(201, s);
        return req!;
    }

    // ---- gap 1 + 2: volunteer confirmation and in_progress ----

    [Fact]
    public async Task The_chat_opens_only_after_the_picked_volunteer_confirms_then_the_request_can_start()
    {
        var du = Authed((await Register("disabled_user", "Confirm Req", Email("cr"), Phone())).AccessToken);
        var volA = (await NewVolunteer("ca")).Client;
        var volB = (await NewVolunteer("cb")).Client;
        var req = await NewRequest(du);
        var path = $"/api/v1/help/requests/{req.RequestId}";

        var (_, offerA, _) = await volA.PostAsync<HelpOfferDto>($"{path}/offers", new { message = "أ" });
        var (_, offerB, _) = await volB.PostAsync<HelpOfferDto>($"{path}/offers", new { message = "ب" });

        // Pick A: nothing opens yet.
        var (sPick, picked, ePick) = await du.PostAsync<HelpRequestDetailDto>($"{path}/accept", new { offerId = offerA!.OfferId });
        Assert.Null(ePick);
        Assert.Equal(200, sPick);
        Assert.Equal("open", picked!.Request.Status);
        Assert.Equal("awaiting_volunteer", picked.AssignmentStatus);
        Assert.Equal(offerA.OfferId, picked.AwaitingOfferId);
        Assert.False(picked.ChatOpen);
        Assert.Null(picked.AssignedVolunteerId);
        Assert.Equal("awaiting_confirmation", picked.Offers.Single(o => o.OfferId == offerA.OfferId).Status);
        Assert.Equal("pending", picked.Offers.Single(o => o.OfferId == offerB!.OfferId).Status);
        Assert.Equal(422, (await du.GetAsync<object?>($"{path}/messages")).Status);

        // Only the picked volunteer can confirm.
        Assert.Equal(404, (await volB.PostAsync<object?>($"{path}/confirm")).Status);
        Assert.Equal(403, (await du.PostAsync<object?>($"{path}/confirm")).Status);

        // The request is no longer offered to other volunteers while the pick waits.
        var (_, open, _) = await volB.GetAsync<PagedResult<HelpRequestDto>>("/api/v1/help/requests/open");
        Assert.DoesNotContain(open!.Items, r => r.RequestId == req.RequestId);

        // A cannot start before confirming.
        Assert.Equal(404, (await volB.PostAsync<object?>($"{path}/start")).Status);
        Assert.Equal(422, (await du.PostAsync<object?>($"{path}/start")).Status);

        // The requester changes their mind and picks B, A's offer goes back to pending.
        var (_, repicked, eRepick) = await du.PostAsync<HelpRequestDetailDto>($"{path}/accept", new { offerId = offerB!.OfferId });
        Assert.Null(eRepick);
        Assert.Equal(offerB.OfferId, repicked!.AwaitingOfferId);
        Assert.Equal("pending", repicked.Offers.Single(o => o.OfferId == offerA.OfferId).Status);
        Assert.Equal(404, (await volA.PostAsync<object?>($"{path}/confirm")).Status);

        // B declines: the request stays open and the offer is marked declined.
        var (sDecline, _, eDecline) = await volB.PostAsync<object?>($"{path}/decline");
        Assert.Null(eDecline);
        Assert.Equal(204, sDecline);
        var (_, afterDecline, _) = await du.GetAsync<HelpRequestDetailDto>(path);
        Assert.Equal("open", afterDecline!.Request.Status);
        Assert.Null(afterDecline.AssignmentStatus);
        Assert.Equal("declined", afterDecline.Offers.Single(o => o.OfferId == offerB.OfferId).Status);

        // Pick A again and confirm: accepted, other offers rejected, chat open.
        await du.PostAsync<object?>($"{path}/accept", new { offerId = offerA.OfferId });
        var (sConfirm, confirmed, eConfirm) = await volA.PostAsync<HelpRequestDetailDto>($"{path}/confirm");
        Assert.Null(eConfirm);
        Assert.Equal(200, sConfirm);
        Assert.Equal("accepted", confirmed!.Request.Status);
        Assert.True(confirmed.ChatOpen);
        Assert.Equal("active", confirmed.AssignmentStatus);
        Assert.Equal("accepted", confirmed.Offers.Single(o => o.OfferId == offerA.OfferId).Status);
        Assert.Equal(200, (await volA.GetAsync<object?>($"{path}/messages")).Status);
        Assert.Null((await volA.PostAsync<object?>($"{path}/messages", new { text = "مرحبا" })).Error);
        Assert.Equal(404, (await volA.PostAsync<object?>($"{path}/confirm")).Status);

        // in_progress: either party can start it, twice is fine, an outsider cannot.
        var outsider = Authed((await Register("disabled_user", "Outsider", Email("ou"), Phone())).AccessToken);
        Assert.Equal(404, (await outsider.PostAsync<object?>($"{path}/start")).Status);
        Assert.Equal(204, (await volA.PostAsync<object?>($"{path}/start")).Status);
        Assert.Equal(204, (await du.PostAsync<object?>($"{path}/start")).Status);
        var (_, started, _) = await du.GetAsync<HelpRequestDetailDto>(path);
        Assert.Equal("in_progress", started!.Request.Status);
        Assert.True(started.ChatOpen);
        Assert.Null((await du.PostAsync<object?>($"{path}/messages", new { text = "تمام" })).Error);

        var (sDone, _, eDone) = await du.PostAsync<object?>($"{path}/complete");
        Assert.Null(eDone);
        Assert.Equal(204, sDone);
        var (_, done, _) = await du.GetAsync<HelpRequestDetailDto>(path);
        Assert.Equal("completed", done!.Request.Status);
    }

    [Fact]
    public async Task Cancelling_a_request_that_waits_for_confirmation_clears_the_pick()
    {
        var du = Authed((await Register("disabled_user", "Cancel Req", Email("cc"), Phone())).AccessToken);
        var vol = (await NewVolunteer("cv")).Client;
        var req = await NewRequest(du);
        var path = $"/api/v1/help/requests/{req.RequestId}";
        var (_, offer, _) = await vol.PostAsync<HelpOfferDto>($"{path}/offers", new { message = "أ" });
        await du.PostAsync<object?>($"{path}/accept", new { offerId = offer!.OfferId });

        Assert.Equal(204, (await du.PostAsync<object?>($"{path}/cancel")).Status);
        var (_, detail, _) = await du.GetAsync<HelpRequestDetailDto>(path);
        Assert.Equal("cancelled", detail!.Request.Status);
        Assert.Null(detail.AssignmentStatus);
        Assert.Equal("rejected", detail.Offers.Single().Status);
        Assert.Equal(404, (await vol.PostAsync<object?>($"{path}/confirm")).Status);
    }

    [Fact]
    public async Task Deleting_the_picked_volunteer_puts_the_request_back_to_open()
    {
        var admin = await AdminClient();
        var du = Authed((await Register("disabled_user", "Erase Req", Email("er"), Phone())).AccessToken);
        var (vol, volAuth) = await NewVolunteer("ev");
        var req = await NewRequest(du);
        var path = $"/api/v1/help/requests/{req.RequestId}";
        var (_, offer, _) = await vol.PostAsync<HelpOfferDto>($"{path}/offers", new { message = "أ" });
        await du.PostAsync<object?>($"{path}/accept", new { offerId = offer!.OfferId });

        var (sDel, _, eDel) = await admin.DeleteAsync<object?>($"/api/v1/admin/users/{volAuth.UserId}");
        Assert.Null(eDel);
        Assert.Equal(204, sDel);

        var (_, detail, _) = await du.GetAsync<HelpRequestDetailDto>(path);
        Assert.Equal("open", detail!.Request.Status);
        Assert.Null(detail.AssignmentStatus);
        Assert.Equal("rejected", detail.Offers.Single().Status);
    }

    // ---- gap 4: online work without approval ----

    [Fact]
    public async Task A_volunteer_who_is_not_approved_works_online_but_not_in_the_field()
    {
        var du = Authed((await Register("disabled_user", "Online Req", Email("or"), Phone())).AccessToken);
        var (vol, _) = await NewVolunteer("pv");
        var online = await NewRequest(du, "online");
        var field = await NewRequest(du, "field");

        var (sOpen, open, eOpen) = await vol.GetAsync<PagedResult<HelpRequestDto>>("/api/v1/help/requests/open");
        Assert.Null(eOpen);
        Assert.Equal(200, sOpen);
        Assert.Contains(open!.Items, r => r.RequestId == online.RequestId);
        Assert.DoesNotContain(open.Items, r => r.RequestId == field.RequestId);

        var (sOn, _, eOn) = await vol.PostAsync<HelpOfferDto>($"/api/v1/help/requests/{online.RequestId}/offers", new { message = "أونلاين" });
        Assert.Null(eOn);
        Assert.Equal(201, sOn);
        Assert.Equal(403, (await vol.PostAsync<HelpOfferDto>($"/api/v1/help/requests/{field.RequestId}/offers", new { message = "ميداني" })).Status);

        // An approved volunteer who chose online_and_field can still take field requests.
        var approved = await ApprovedVolunteer("pf");
        await approved.PutAsync<object?>("/api/v1/me/volunteer-profile", new { helpMode = "online_and_field", skillLevel = "beginner", weeklyHours = 3, skillIds = Array.Empty<int>() });

        // Field safety: the awareness quiz and the area are checked too.
        var noTraining = await approved.PostAsync<HelpOfferDto>($"/api/v1/help/requests/{field.RequestId}/offers", new { message = "ميداني" });
        Assert.Equal(403, noTraining.Status);
        Assert.Equal("TRAINING_REQUIRED", noTraining.Error!.Code);
        await approved.PostAsync<QuizAttemptResultDto>("/api/v1/me/training/quiz/attempts",
            new { answers = new[] { new { questionId = "q1", optionIndex = 1 }, new { questionId = "q2", optionIndex = 1 }, new { questionId = "q3", optionIndex = 1 } } });
        await approved.PutAsync<VolunteerLocationResponse>("/api/v1/me/volunteer-location", new { governorate = "الإسكندرية", serviceArea = "سموحة", serviceRadiusKm = 10 });
        var wrongArea = await approved.PostAsync<HelpOfferDto>($"/api/v1/help/requests/{field.RequestId}/offers", new { message = "ميداني" });
        Assert.Equal(403, wrongArea.Status);
        Assert.Equal("AREA_MISMATCH", wrongArea.Error!.Code);
        await approved.PutAsync<VolunteerLocationResponse>("/api/v1/me/volunteer-location", new { governorate = "القاهرة", serviceArea = "مدينة نصر", serviceRadiusKm = 10 });
        var (sField, _, eField) = await approved.PostAsync<HelpOfferDto>($"/api/v1/help/requests/{field.RequestId}/offers", new { message = "ميداني" });
        Assert.Null(eField);
        Assert.Equal(201, sField);
    }

    // ---- gap 5: filters ----

    [Fact]
    public async Task Open_requests_can_be_filtered_by_area_skill_and_the_volunteer_profile()
    {
        var du = Authed((await Register("disabled_user", "Filter Req", Email("fr"), Phone())).AccessToken);
        var (_, skills, _) = await Client.GetAsync<List<LookupDto>>("/api/v1/meta/skills");
        var skillA = skills![0].Id;
        var skillB = skills[1].Id;
        var (vol, _) = await NewVolunteer("fv");
        var marker = "حي" + Suffix; // keeps these requests apart from other tests' data

        var cairoSkillA = await NewRequest(du, "online", "القاهرة " + marker, skillA);
        var cairoSkillB = await NewRequest(du, "online", "القاهرة " + marker, skillB);
        var alexNoSkill = await NewRequest(du, "online", "الإسكندرية " + marker);

        var (_, byArea, _) = await vol.GetAsync<PagedResult<HelpRequestDto>>($"/api/v1/help/requests/open?area={Uri.EscapeDataString("الإسكندرية " + marker)}");
        Assert.Single(byArea!.Items);
        Assert.Equal(alexNoSkill.RequestId, byArea.Items[0].RequestId);

        var (_, bySkill, _) = await vol.GetAsync<PagedResult<HelpRequestDto>>($"/api/v1/help/requests/open?skillId={skillB}&area={Uri.EscapeDataString(marker)}");
        Assert.Single(bySkill!.Items);
        Assert.Equal(cairoSkillB.RequestId, bySkill.Items[0].RequestId);
        Assert.Equal(skillB, bySkill.Items[0].SkillId);

        // Profile: skill A and Cairo / Nasr City.
        await vol.PutAsync<object?>("/api/v1/me/volunteer-profile", new { helpMode = "online_only", skillLevel = "beginner", weeklyHours = 2, skillIds = new[] { skillA } });
        var (sLoc, _, eLoc) = await vol.PutAsync<VolunteerLocationResponse>("/api/v1/me/volunteer-location", new { governorate = "القاهرة", serviceArea = "مدينة نصر", serviceRadiusKm = 10 });
        Assert.Null(eLoc);
        Assert.Equal(200, sLoc);

        var (_, mine, _) = await vol.GetAsync<PagedResult<HelpRequestDto>>($"/api/v1/help/requests/open?matchMyProfile=true&area={Uri.EscapeDataString(marker)}");
        var ids = mine!.Items.Select(r => r.RequestId).ToList();
        Assert.Contains(cairoSkillA.RequestId, ids);
        Assert.DoesNotContain(cairoSkillB.RequestId, ids); // wrong skill
        Assert.DoesNotContain(alexNoSkill.RequestId, ids); // wrong area

        var (sBadSkill, _, _) = await du.PostAsync<HelpRequestDto>("/api/v1/help/requests",
            new { helpMode = "online", category = "reading", approximateArea = "القاهرة", skillId = 999999 });
        Assert.Equal(400, sBadSkill);
    }

    // ---- gap 3: repost ----

    [Fact]
    public async Task A_post_can_be_reposted_once_and_the_repost_removed()
    {
        var admin = await AdminClient();
        var du = Authed((await Register("disabled_user", "Repost Author", Email("ra"), Phone())).AccessToken);
        var vol = Authed((await Register("volunteer", "Repost Vol", Email("rv"), Phone())).AccessToken);
        var (_, comm, _) = await admin.PostAsync<CommunityDto>("/api/v1/social/communities", new { name = "مجتمع " + Suffix, description = "وصف", rules = "قواعد" });
        await du.PostAsync<object?>($"/api/v1/social/communities/{comm!.CommunityId}/join");
        await vol.PostAsync<object?>($"/api/v1/social/communities/{comm.CommunityId}/join");
        var (_, post, _) = await du.PostAsync<PostDto>("/api/v1/social/posts", new { communityId = comm.CommunityId, body = "بوست للريبوست" });
        var path = $"/api/v1/social/posts/{post!.PostId}";

        Assert.Equal(0, post.RepostsCount);
        Assert.False(post.Reposted);

        var (s1, _, e1) = await vol.PutAsync<object?>($"{path}/repost", new { comment = "يستاهل" });
        Assert.Null(e1);
        Assert.Equal(204, s1);
        Assert.Equal(204, (await vol.PutAsync<object?>($"{path}/repost", new { comment = "تعديل" })).Status); // one per account
        Assert.Equal(204, (await du.PutAsync<object?>($"{path}/repost")).Status); // no body is fine

        var (_, asVol, _) = await vol.GetAsync<PostDetailDto>(path);
        Assert.Equal(2, asVol!.Post.RepostsCount);
        Assert.True(asVol.Post.Reposted);

        Assert.Equal(400, (await vol.PutAsync<object?>($"{path}/repost", new { comment = new string('x', 1001) })).Status);
        Assert.Equal(403, (await admin.PutAsync<object?>($"{path}/repost")).Status);
        Assert.Equal(404, (await vol.PutAsync<object?>($"/api/v1/social/posts/{Guid.NewGuid()}/repost")).Status);

        Assert.Equal(204, (await vol.DeleteAsync<object?>($"{path}/repost")).Status);
        Assert.Equal(204, (await vol.DeleteAsync<object?>($"{path}/repost")).Status); // removing twice is fine
        var (_, after, _) = await vol.GetAsync<PostDetailDto>(path);
        Assert.Equal(1, after!.Post.RepostsCount);
        Assert.False(after.Post.Reposted);
    }

    // ---- gap 6: two-step verification ----

    private static string Totp(string sharedKey)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var clean = sharedKey.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in clean)
        {
            buffer = (buffer << 5) | alphabet.IndexOf(c);
            bits += 5;
            if (bits >= 8) { bits -= 8; bytes.Add((byte)((buffer >> bits) & 0xFF)); }
        }

        var step = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
        var counter = BitConverter.GetBytes(step);
        if (BitConverter.IsLittleEndian) Array.Reverse(counter);
        var hash = HMACSHA1.HashData(bytes.ToArray(), counter);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6");
    }

    [Fact]
    public async Task Two_step_verification_setup_login_recovery_and_disable()
    {
        var email = Email("tf");
        var auth = await Register("disabled_user", "Two Factor", email, Phone());
        var me = Authed(auth.AccessToken);
        object Login(string? code = null, string? recovery = null) => new { emailOrPhone = email, password = "Passw0rd!2026", twoFactorCode = code, recoveryCode = recovery };

        var (_, status0, _) = await me.GetAsync<TwoFactorStatusDto>("/api/v1/auth/2fa");
        Assert.False(status0!.Enabled);
        Assert.Equal(401, (await Client.GetAsync<object?>("/api/v1/auth/2fa")).Status);

        // Enabling needs setup first, and a wrong code enables nothing.
        Assert.Equal(409, (await me.PostAsync<object?>("/api/v1/auth/2fa/enable", new { code = "123456" })).Status);
        var (sSetup, setup, eSetup) = await me.PostAsync<TwoFactorSetupDto>("/api/v1/auth/2fa/setup");
        Assert.Null(eSetup);
        Assert.Equal(200, sSetup);
        Assert.StartsWith("otpauth://totp/", setup!.AuthenticatorUri);
        Assert.Contains("secret=", setup.AuthenticatorUri);
        var bad = await me.PostAsync<object?>("/api/v1/auth/2fa/enable", new { code = "000000" });
        Assert.Equal(400, bad.Status);
        Assert.Equal("TWO_FACTOR_INVALID", bad.Error!.Code);
        Assert.Equal(200, (await Client.PostAsync<AuthResponse>("/api/v1/auth/login", Login())).Status);

        var (sOn, codes, eOn) = await me.PostAsync<TwoFactorRecoveryCodesDto>("/api/v1/auth/2fa/enable", new { code = Totp(setup.SharedKey) });
        Assert.Null(eOn);
        Assert.Equal(200, sOn);
        Assert.Equal(10, codes!.RecoveryCodes.Count);
        Assert.Equal(409, (await me.PostAsync<object?>("/api/v1/auth/2fa/setup")).Status);
        var (_, status1, _) = await me.GetAsync<TwoFactorStatusDto>("/api/v1/auth/2fa");
        Assert.True(status1!.Enabled);
        Assert.Equal(10, status1.RecoveryCodesLeft);

        // Login: password alone is no longer enough.
        var needs = await Client.PostAsync<AuthResponse>("/api/v1/auth/login", Login());
        Assert.Equal(403, needs.Status);
        Assert.Equal("TWO_FACTOR_REQUIRED", needs.Error!.Code);
        var wrong = await Client.PostAsync<AuthResponse>("/api/v1/auth/login", Login("000000"));
        Assert.Equal(401, wrong.Status);
        Assert.Equal("TWO_FACTOR_INVALID", wrong.Error!.Code);
        var wrongPassword = await Client.PostAsync<AuthResponse>("/api/v1/auth/login", new { emailOrPhone = email, password = "Nope12345", twoFactorCode = Totp(setup.SharedKey) });
        Assert.Equal(401, wrongPassword.Status);
        Assert.Equal("INVALID_CREDENTIALS", wrongPassword.Error!.Code);
        var ok = await Client.PostAsync<AuthResponse>("/api/v1/auth/login", Login(Totp(setup.SharedKey)));
        Assert.Equal(200, ok.Status);

        // A recovery code works once.
        var recovery = codes.RecoveryCodes[0];
        Assert.Equal(200, (await Client.PostAsync<AuthResponse>("/api/v1/auth/login", Login(null, recovery))).Status);
        Assert.Equal(401, (await Client.PostAsync<AuthResponse>("/api/v1/auth/login", Login(null, recovery))).Status);
        var (_, status2, _) = await me.GetAsync<TwoFactorStatusDto>("/api/v1/auth/2fa");
        Assert.Equal(9, status2!.RecoveryCodesLeft);

        // Regenerating needs the password and a code; the old codes stop working.
        Assert.Equal(401, (await me.PostAsync<object?>("/api/v1/auth/2fa/recovery-codes", new { code = Totp(setup.SharedKey) })).Status);
        var (sRegen, fresh, eRegen) = await me.PostAsync<TwoFactorRecoveryCodesDto>("/api/v1/auth/2fa/recovery-codes", new { password = "Passw0rd!2026", code = Totp(setup.SharedKey) });
        Assert.Null(eRegen);
        Assert.Equal(200, sRegen);
        Assert.Equal(10, fresh!.RecoveryCodes.Count);
        Assert.Equal(401, (await Client.PostAsync<AuthResponse>("/api/v1/auth/login", Login(null, codes.RecoveryCodes[1]))).Status);
        Assert.Equal(200, (await Client.PostAsync<AuthResponse>("/api/v1/auth/login", Login(null, fresh.RecoveryCodes[0]))).Status);

        // Disabling needs the password and a code.
        Assert.Equal(401, (await me.PostAsync<object?>("/api/v1/auth/2fa/disable", new { password = "Nope12345", code = Totp(setup.SharedKey) })).Status);
        Assert.Equal(400, (await me.PostAsync<object?>("/api/v1/auth/2fa/disable", new { password = "Passw0rd!2026", code = "000000" })).Status);
        var (sOff, _, eOff) = await me.PostAsync<object?>("/api/v1/auth/2fa/disable", new { password = "Passw0rd!2026", code = Totp(setup.SharedKey) });
        Assert.Null(eOff);
        Assert.Equal(204, sOff);
        Assert.Equal(200, (await Client.PostAsync<AuthResponse>("/api/v1/auth/login", Login())).Status);
        Assert.Equal(409, (await me.PostAsync<object?>("/api/v1/auth/2fa/disable", new { password = "Passw0rd!2026", code = "123456" })).Status);
    }

    // ---- gap 7: quiz in the volunteer review ----

    [Fact]
    public async Task The_volunteer_review_shows_the_quiz_result()
    {
        var admin = await AdminClient();
        var phone = Phone();
        var auth = await Register("volunteer", "Quiz Vol", Email("qv"), phone);
        var vol = Authed(auth.AccessToken);
        await vol.PostAsync<object?>("/api/v1/auth/email/send-code");
        await vol.PostAsync<object?>("/api/v1/auth/email/verify", new { code = fixture.Factory.Messages.LastCode });
        await vol.PostAsync<object?>("/api/v1/auth/phone/send-code", new { phone });
        await vol.PostAsync<object?>("/api/v1/auth/phone/verify", new { code = fixture.Factory.Messages.LastCode });
        var jpg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46 };
        foreach (var t in new[] { "national_id_front", "national_id_back", "face_photo" })
            await vol.UploadFormAsync<object?>("/api/v1/me/verification/evidence", $"{t}.jpg", jpg, "image/jpeg",
                new Dictionary<string, string> { ["evidenceType"] = t });
        await vol.PutAsync<object?>("/api/v1/me/verification/social-links",
            new { links = new[] { new { platform = "facebook", url = "https://facebook.com/example" } } });
        var (_, slot, _) = await admin.PostAsync<InterviewSlotAdminDto>("/api/v1/admin/interview-slots",
            new { startsAt = DateTime.UtcNow.AddDays(30 + Random.Shared.Next(0, 300)).AddHours(Random.Shared.Next(0, 20)), durationMinutes = 30 });
        var (_, booked, _) = await vol.PostAsync<VerificationResponse>("/api/v1/me/verification/interview", new { interviewSlotId = slot!.InterviewSlotId });

        var (_, before, _) = await admin.GetAsync<VolunteerReviewDetailDto>($"/api/v1/admin/volunteer-reviews/{booked!.ReviewId}");
        Assert.Null(before!.Quiz);

        var (_, modules, _) = await vol.GetAsync<List<TrainingModuleDto>>("/api/v1/me/training");
        var moduleId = modules![0].ModuleId;
        await vol.PostAsync<TrainingAttemptDto>($"/api/v1/me/training/{moduleId}/attempts", new { score = 50 });
        await vol.PostAsync<TrainingAttemptDto>($"/api/v1/me/training/{moduleId}/attempts", new { score = 80 });

        var (_, detail, _) = await admin.GetAsync<VolunteerReviewDetailDto>($"/api/v1/admin/volunteer-reviews/{booked.ReviewId}");
        Assert.NotNull(detail!.Quiz);
        // The test clock can give both attempts the same time, so only the summary values are exact.
        Assert.NotNull(detail.Quiz!.LatestScore);
        Assert.NotNull(detail.Quiz.LatestResult);
        Assert.Equal(80m, detail.Quiz.BestScore);
        Assert.True(detail.Quiz.Passed);
        Assert.Equal(2, detail.Quiz.AttemptsCount);

        var (_, list, _) = await admin.GetAsync<PagedResult<VolunteerReviewListItemDto>>("/api/v1/admin/volunteer-reviews?pageSize=100");
        var item = list!.Items.Single(r => r.ReviewId == booked.ReviewId);
        Assert.NotNull(item.Quiz!.LatestScore);
        Assert.True(item.Quiz.Passed);
    }

    // ---- gap 8: swagger enums ----

    [Fact]
    public async Task Swagger_lists_the_real_values_of_the_type_and_helpMode_fields()
    {
        var response = await Client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var schemas = doc.RootElement.GetProperty("components").GetProperty("schemas");

        static List<string>? Values(JsonElement schemas, string schema, string property)
        {
            if (!schemas.GetProperty(schema).GetProperty("properties").GetProperty(property).TryGetProperty("enum", out var e)) return null;
            return e.EnumerateArray().Select(x => x.GetString()!).ToList();
        }

        Assert.Equal(new List<string> { "like", "support", "thanks" }, Values(schemas, "ReactRequest", "type"));
        Assert.Equal(new List<string> { "like", "support", "thanks" }, Values(schemas, "JobReactRequest", "type"));
        Assert.Equal(new List<string> { "online", "field" }, Values(schemas, "HelpRequestDto", "helpMode"));
        Assert.Equal(new List<string> { "online", "field" }, Values(schemas, "CreateHelpRequestRequest", "helpMode"));
        Assert.Contains("help_offer_received", Values(schemas, "NotificationDto", "type")!);
        Assert.Contains("help_started", Values(schemas, "NotificationDto", "type")!);
        Assert.Null(Values(schemas, "FacilityDto", "type"));
        // The volunteer profile keeps its own helpMode values.
        Assert.Equal(new List<string> { "online_only", "online_and_field" }, Values(schemas, "VolunteerProfileResponse", "helpMode"));
    }

    // ---- awareness quiz graded on the server ----

    [Fact]
    public async Task The_awareness_quiz_is_served_and_graded_on_the_server()
    {
        var (vol, _) = await NewVolunteer("qz");

        var (sQ, questions, eQ) = await vol.GetAsync<List<QuizQuestionDto>>("/api/v1/me/training/quiz");
        Assert.Null(eQ);
        Assert.Equal(200, sQ);
        Assert.Equal(3, questions!.Count);
        Assert.All(questions, q => Assert.Equal(3, q.Options.Count));

        // Missing answers are refused and nothing is stored.
        var incomplete = await vol.PostAsync<QuizAttemptResultDto>("/api/v1/me/training/quiz/attempts",
            new { answers = new[] { new { questionId = "q1", optionIndex = 1 } } });
        Assert.Equal(422, incomplete.Status);
        Assert.Equal("QUIZ_INCOMPLETE", incomplete.Error!.Code);

        var wrong = await vol.PostAsync<QuizAttemptResultDto>("/api/v1/me/training/quiz/attempts",
            new { answers = new[] { new { questionId = "q1", optionIndex = 1 }, new { questionId = "q2", optionIndex = 0 }, new { questionId = "q3", optionIndex = 1 } } });
        Assert.Equal(200, wrong.Status);
        Assert.False(wrong.Data!.Passed);
        Assert.Equal(2, wrong.Data.CorrectCount);
        Assert.Equal("failed", wrong.Data.Result);
        Assert.False(wrong.Data.Questions.Single(x => x.QuestionId == "q2").Correct);

        var right = await vol.PostAsync<QuizAttemptResultDto>("/api/v1/me/training/quiz/attempts",
            new { answers = new[] { new { questionId = "q1", optionIndex = 1 }, new { questionId = "q2", optionIndex = 1 }, new { questionId = "q3", optionIndex = 1 } } });
        Assert.Equal(200, right.Status);
        Assert.True(right.Data!.Passed);
        Assert.Equal(100m, right.Data.Score);
        Assert.Equal("passed", right.Data.Result);

        // Both attempts are stored per attempt.
        var (_, modules, _) = await vol.GetAsync<List<TrainingModuleDto>>("/api/v1/me/training");
        Assert.Equal(2, modules!.Sum(m => m.Attempts.Count));

        // Only volunteers can take it.
        var du = Authed((await Register("disabled_user", "No Quiz", Email("nq"), Phone())).AccessToken);
        Assert.Equal(403, (await du.GetAsync<object?>("/api/v1/me/training/quiz")).Status);
    }

    // ---- follow an organization by its organization id ----

    [Fact]
    public async Task Following_an_organization_by_its_id_brings_its_posts_into_the_feed()
    {
        var admin = await AdminClient();
        var org = Authed((await Register("company", "Feed Co", Email("fc"), Phone())).AccessToken);
        var (_, orgRes, _) = await org.PutAsync<HamzetWasl.Application.Contracts.Organization.OrganizationResponse>("/api/v1/me/organization",
            new { name = "Feed Co", field = "technology", description = "x", governorate = "cairo", city = "nasr_city", website = "https://example.com", employeeCountRange = "11-50", contactInformation = "c@example.com" });
        var du = Authed((await Register("disabled_user", "Feed Reader", Email("fr"), Phone())).AccessToken);

        var (_, community, _) = await admin.PostAsync<CommunityDto>("/api/v1/social/communities",
            new { name = "مجتمع الجهات " + Guid.NewGuid().ToString("N")[..6], description = "وصف", rules = "قواعد" });
        await org.PostAsync<object?>($"/api/v1/social/communities/{community!.CommunityId}/join");
        await du.PostAsync<object?>($"/api/v1/social/communities/{community.CommunityId}/join");
        var (sPost, post, _) = await org.PostAsync<PostDto>("/api/v1/social/posts", new { communityId = community.CommunityId, body = "منحة جديدة من الجهة" });
        Assert.Equal(201, sPost);

        var orgId = orgRes!.OrganizationId;
        Assert.Equal(404, (await du.PutAsync<object?>($"/api/v1/social/organizations/{Guid.NewGuid()}/follow")).Status);

        var (before, feedBefore, _) = await du.GetAsync<PagedResult<PostDto>>("/api/v1/social/posts?following=true");
        Assert.Equal(200, before);
        Assert.DoesNotContain(feedBefore!.Items, p => p.PostId == post!.PostId);

        Assert.Equal(204, (await du.PutAsync<object?>($"/api/v1/social/organizations/{orgId}/follow")).Status);
        Assert.Equal(204, (await du.PutAsync<object?>($"/api/v1/social/organizations/{orgId}/follow")).Status); // idempotent
        var (_, feedAfter, _) = await du.GetAsync<PagedResult<PostDto>>("/api/v1/social/posts?following=true");
        Assert.Contains(feedAfter!.Items, p => p.PostId == post!.PostId);

        Assert.Equal(204, (await du.DeleteAsync<object?>($"/api/v1/social/organizations/{orgId}/follow")).Status);
        var (_, feedGone, _) = await du.GetAsync<PagedResult<PostDto>>("/api/v1/social/posts?following=true");
        Assert.DoesNotContain(feedGone!.Items, p => p.PostId == post!.PostId);
    }
}
