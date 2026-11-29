using System.Net.Http.Headers;
using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Admin;
using HamzetWasl.Application.Contracts.Auth;
using HamzetWasl.Application.Contracts.Employment;
using HamzetWasl.Application.Contracts.Help;
using HamzetWasl.Application.Contracts.Jobs;
using HamzetWasl.Application.Contracts.Match;
using HamzetWasl.Application.Contracts.Meta;
using HamzetWasl.Application.Contracts.Organization;
using HamzetWasl.Application.Contracts.Profile;
using HamzetWasl.Application.Contracts.Social;
using HamzetWasl.Application.Contracts.Volunteer;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace HamzetWasl.IntegrationTests;

[Collection("Api")]
public class DemoGapsFlowTests(ApiFixture fixture)
{
    private HttpClient Client => fixture.AnonymousClient;
    private string Suffix { get; } = Guid.NewGuid().ToString("N")[..10];
    private static readonly byte[] Mp4 = [0, 0, 0, 0x18, 0x66, 0x74, 0x79, 0x70, 0x69, 0x73, 0x6F, 0x6D, 0, 0, 0, 0];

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

    private async Task<HttpClient> ApprovedVolunteer(string name)
    {
        var phone = Phone();
        var client = Authed((await Register("volunteer", name, Email("v" + name[..2]), phone)).AccessToken);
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

    private async Task<HttpClient> ApprovedCompany()
    {
        var admin = await AdminClient();
        var org = Authed((await Register("company", "Gaps Co " + Suffix, Email("gc"), Phone())).AccessToken);
        await org.PutAsync<OrganizationResponse>("/api/v1/me/organization", new { name = "Gaps Co", field = "technology", description = "x", governorate = "cairo", city = "nasr_city", website = "https://example.com", employeeCountRange = "11-50", contactInformation = "c@example.com" });
        await org.UploadAsync<OrganizationResponse>("/api/v1/me/organization/logo", "logo.png", new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, "image/png");
        var pdf = "%PDF-1.4\n%Test document\n%%EOF"u8.ToArray();
        foreach (var t in new[] { "commercial_register", "tax_card", "address_proof" })
            await org.UploadAsync<OrganizationResponse>($"/api/v1/me/organization/documents/{t}", $"{t}.pdf", pdf, "application/pdf");
        var (_, sub, _) = await org.PostAsync<SubmitOrganizationResponse>("/api/v1/me/organization/submit");
        await admin.PostAsync<object?>($"/api/v1/admin/organization-reviews/{sub!.ReviewId}/decision", new { approve = true, notes = (string?)null });
        return org;
    }

    [Fact]
    public async Task Admin_reviews_and_resolves_safety_reports()
    {
        var admin = await AdminClient();
        var du = Authed((await Register("disabled_user", "Safety Req", Email("sr"), Phone())).AccessToken);
        var vol = await ApprovedVolunteer("Safety Vol");
        var (_, req, _) = await du.PostAsync<HelpRequestDto>("/api/v1/help/requests",
            new { helpMode = "online", category = "reading", description = "x", approximateArea = "القاهرة", urgency = "normal" });
        var (_, offer, _) = await vol.PostAsync<HelpOfferDto>($"/api/v1/help/requests/{req!.RequestId}/offers", new { message = "جاهز" });
        await du.PostAsync<object?>($"/api/v1/help/requests/{req.RequestId}/accept", new { offerId = offer!.OfferId });
        var (_, _, e) = await vol.PostAsync<object?>($"/api/v1/help/requests/{req.RequestId}/safety-report", new { description = "سلوك مش مناسب" });
        Assert.Null(e);

        Assert.Equal(403, (await du.GetAsync<object?>("/api/v1/admin/safety-reports")).Status);
        var (sList, list, _) = await admin.GetAsync<PagedResult<SafetyReportListItemDto>>("/api/v1/admin/safety-reports?status=open");
        Assert.Equal(200, sList);
        var item = Assert.Single(list!.Items, r => r.RequestId == req.RequestId);
        Assert.Equal("open", item.Status);

        var (_, detail, _) = await admin.GetAsync<SafetyReportDetailDto>($"/api/v1/admin/safety-reports/{item.ReportId}");
        Assert.Equal("سلوك مش مناسب", detail!.Description);

        Assert.Equal(400, (await admin.PostAsync<object?>($"/api/v1/admin/safety-reports/{item.ReportId}/resolve", new { status = "bogus" })).Status);
        Assert.Equal(204, (await admin.PostAsync<object?>($"/api/v1/admin/safety-reports/{item.ReportId}/resolve", new { status = "resolved", resolution = "تم التحذير" })).Status);
        Assert.Equal(409, (await admin.PostAsync<object?>($"/api/v1/admin/safety-reports/{item.ReportId}/resolve", new { status = "dismissed", resolution = "x" })).Status);

        var (_, after, _) = await admin.GetAsync<SafetyReportDetailDto>($"/api/v1/admin/safety-reports/{item.ReportId}");
        Assert.Equal("resolved", after!.Status);
        Assert.Equal("تم التحذير", after.Resolution);
    }

    [Fact]
    public async Task Consent_gates_employment_preferences_and_withdrawal_erases_them()
    {
        var du = Authed((await Register("disabled_user", "Consent User", Email("cu"), Phone())).AccessToken);
        var (_, skills, _) = await Client.GetAsync<List<LookupDto>>("/api/v1/meta/skills");
        var skillId = skills![0].Id;

        var (s0, c0, _) = await du.GetAsync<NeedsConsentDto>("/api/v1/me/accessibility/consent");
        Assert.Equal(200, s0);
        Assert.False(c0!.Granted);

        var prefs = new { workArrangement = "remote", employmentType = "full_time", shiftType = "day", accommodationIds = Array.Empty<int>(), extraAccommodations = "كرسي مريح", skillIds = new[] { skillId } };
        Assert.Equal(422, (await du.PutAsync<EmploymentPreferenceDto>("/api/v1/me/employment-preferences", prefs)).Status);

        var (sGrant, granted, _) = await du.PutAsync<NeedsConsentDto>("/api/v1/me/accessibility/consent", new { policyVersion = "1.0" });
        Assert.Equal(200, sGrant);
        Assert.True(granted!.Granted);
        Assert.Equal(200, (await du.PutAsync<NeedsConsentDto>("/api/v1/me/accessibility/consent", new { policyVersion = "1.0" })).Status);

        var (sPut, saved, _) = await du.PutAsync<EmploymentPreferenceDto>("/api/v1/me/employment-preferences", prefs);
        Assert.Equal(200, sPut);
        Assert.Equal("remote", saved!.WorkArrangement);
        Assert.Equal("day", saved.ShiftType);
        Assert.Equal("كرسي مريح", saved.ExtraAccommodations);
        Assert.Contains(saved.Skills, s => s.SkillId == skillId);
        Assert.Equal(400, (await du.PutAsync<EmploymentPreferenceDto>("/api/v1/me/employment-preferences", new { workArrangement = "moon" })).Status);

        var (sW, withdrawn, _) = await du.DeleteAsync<NeedsConsentDto>("/api/v1/me/accessibility/consent");
        Assert.Equal(200, sW);
        Assert.False(withdrawn!.Granted);
        Assert.False(withdrawn.HasStoredNeeds);
        var (_, gone, _) = await du.GetAsync<EmploymentPreferenceDto>("/api/v1/me/employment-preferences");
        Assert.False(gone!.HasPreferences);
        Assert.Equal(422, (await du.PutAsync<EmploymentPreferenceDto>("/api/v1/me/employment-preferences", prefs)).Status);
    }

    [Fact]
    public async Task Job_skills_match_score_social_actions_and_tolerant_status()
    {
        var org = await ApprovedCompany();
        var du = Authed((await Register("disabled_user", "Matcher", Email("mt"), Phone())).AccessToken);
        var other = Authed((await Register("volunteer", "Commenter " + Suffix, Email("cm"), Phone())).AccessToken);
        var admin = await AdminClient();
        var (_, skills, _) = await Client.GetAsync<List<LookupDto>>("/api/v1/meta/skills");
        var skillId = skills![0].Id;

        var body = new { title = "مطور مهارات", description = "وصف", employmentType = "full_time", workArrangement = "remote", location = "القاهرة", accessibilityInformation = "مكتب مجهز", skillIds = new[] { skillId } };
        Assert.Equal(400, (await org.PostAsync<JobDto>("/api/v1/jobs", new { body.title, body.description, body.employmentType, body.workArrangement, body.location, body.accessibilityInformation, skillIds = new[] { 2_000_000 } })).Status);
        var (_, job, e) = await org.PostAsync<JobDto>("/api/v1/jobs", body);
        Assert.Null(e);
        Assert.Contains(job!.Skills, s => s.SkillId == skillId);

        // No preferences yet: nothing to score, flagged incomplete.
        var (sM0, m0, _) = await du.GetAsync<MatchDto>($"/api/v1/jobs/{job.JobId}/match");
        Assert.Equal(200, sM0);
        Assert.Equal(0, m0!.Score);

        await du.PutAsync<NeedsConsentDto>("/api/v1/me/accessibility/consent", new { policyVersion = "1.0" });
        await du.PutAsync<EmploymentPreferenceDto>("/api/v1/me/employment-preferences",
            new { workArrangement = "remote", employmentType = "full_time", skillIds = new[] { skillId } });
        var (_, m1, _) = await du.GetAsync<MatchDto>($"/api/v1/jobs/{job.JobId}/match");
        Assert.True(m1!.Complete);
        Assert.InRange(m1.Score, 1, 100);
        Assert.Contains(m1.Reasons, r => r.Matched);

        var (_, ranked, _) = await du.GetAsync<PagedResult<JobMatchDto>>("/api/v1/jobs/matches");
        Assert.Contains(ranked!.Items, x => x.Job.JobId == job.JobId);
        Assert.Equal(403, (await other.GetAsync<MatchDto>($"/api/v1/jobs/{job.JobId}/match")).Status);

        // Reaction, comment, repost.
        Assert.Equal(400, (await other.PutAsync<object?>($"/api/v1/jobs/{job.JobId}/reaction", new { type = "meh" })).Status);
        Assert.Equal(204, (await other.PutAsync<object?>($"/api/v1/jobs/{job.JobId}/reaction", new { type = "like" })).Status);
        Assert.Equal(204, (await other.PutAsync<object?>($"/api/v1/jobs/{job.JobId}/reaction", new { type = "support" })).Status);
        var (sC, comment, _) = await other.PostAsync<JobCommentDto>($"/api/v1/jobs/{job.JobId}/comments", new { body = "فرصة حلوة" });
        Assert.Equal(201, sC);
        Assert.Equal(400, (await other.PostAsync<JobCommentDto>($"/api/v1/jobs/{job.JobId}/comments", new { body = " " })).Status);
        Assert.Equal(204, (await other.PutAsync<object?>($"/api/v1/jobs/{job.JobId}/repost", new { comment = "شاركوها" })).Status);
        Assert.Equal(204, (await other.PutAsync<object?>($"/api/v1/jobs/{job.JobId}/repost", new { comment = "تاني" })).Status);
        Assert.Equal(401, (await Client.PutAsync<object?>($"/api/v1/jobs/{job.JobId}/reaction", new { type = "like" })).Status);

        var (_, seen, _) = await other.GetAsync<JobDto>($"/api/v1/jobs/{job.JobId}");
        Assert.Equal(1, seen!.ReactionsCount);
        Assert.Equal("support", seen.MyReaction);
        Assert.Equal(1, seen.CommentsCount);
        Assert.Equal(1, seen.RepostsCount);
        Assert.True(seen.Reposted);
        var (_, comments, _) = await Client.GetAsync<List<JobCommentDto>>($"/api/v1/jobs/{job.JobId}/comments");
        Assert.Single(comments!);

        Assert.Equal(403, (await du.DeleteAsync<object?>($"/api/v1/jobs/comments/{comment!.CommentId}")).Status);
        Assert.Equal(204, (await admin.DeleteAsync<object?>($"/api/v1/jobs/comments/{comment.CommentId}")).Status);
        Assert.Equal(204, (await other.DeleteAsync<object?>($"/api/v1/jobs/{job.JobId}/reaction")).Status);
        Assert.Equal(204, (await other.DeleteAsync<object?>($"/api/v1/jobs/{job.JobId}/repost")).Status);
        var (_, cleared, _) = await Client.GetAsync<JobDto>($"/api/v1/jobs/{job.JobId}");
        Assert.Equal(0, cleared!.ReactionsCount + cleared.CommentsCount + cleared.RepostsCount);

        // under_review is accepted as an alias of reviewing.
        await du.PostAsync<object?>($"/api/v1/jobs/{job.JobId}/apply", new { applicationText = "عايز الوظيفة" });
        var (_, apps, _) = await org.GetAsync<List<ApplicationDto>>($"/api/v1/jobs/{job.JobId}/applications");
        Assert.Equal(204, (await org.PutAsync<object?>($"/api/v1/jobs/applications/{apps![0].ApplicationId}/status", new { status = "under_review" })).Status);
        var (_, mine, _) = await du.GetAsync<List<ApplicationDto>>("/api/v1/jobs/applications/mine");
        Assert.Equal("reviewing", mine![0].Status);
    }

    [Fact]
    public async Task Offers_are_ranked_and_free_text_category_is_mapped()
    {
        var du = Authed((await Register("disabled_user", "Rank Req", Email("rq"), Phone())).AccessToken);
        var vol = await ApprovedVolunteer("Rank Vol");
        var (sBad, _, _) = await du.PostAsync<HelpRequestDto>("/api/v1/help/requests",
            new { helpMode = "online", category = "", approximateArea = "القاهرة" });
        Assert.Equal(400, sBad);
        var (sFree, req, eFree) = await du.PostAsync<HelpRequestDto>("/api/v1/help/requests",
            new { helpMode = "online", category = "محتاج حد يوصلني المستشفى", description = "الصبح", approximateArea = "القاهرة" });
        Assert.Null(eFree);
        Assert.Equal(201, sFree);
        Assert.Contains("محتاج حد يوصلني المستشفى", req!.Description);

        await vol.PostAsync<HelpOfferDto>($"/api/v1/help/requests/{req.RequestId}/offers", new { message = "جاهز" });
        var (sR, ranked, _) = await du.GetAsync<List<VolunteerOfferMatchDto>>($"/api/v1/help/requests/{req.RequestId}/matches");
        Assert.Equal(200, sR);
        var row = Assert.Single(ranked!);
        Assert.InRange(row.Match.Score, 0, 100);
        Assert.NotEmpty(row.Match.Reasons);
        Assert.Equal(403, (await vol.GetAsync<object?>($"/api/v1/help/requests/{req.RequestId}/matches")).Status);
    }

    [Fact]
    public async Task Post_video_needs_transcript_and_is_limited_to_one()
    {
        var admin = await AdminClient();
        var author = Authed((await Register("volunteer", "Vid Poster " + Suffix, Email("vp"), Phone())).AccessToken);
        var reader = Authed((await Register("disabled_user", "Vid Reader " + Suffix, Email("vr"), Phone())).AccessToken);
        var (_, comm, _) = await admin.PostAsync<CommunityDto>("/api/v1/social/communities", new { name = "فيديو " + Suffix, description = "وصف", rules = "قواعد" });
        await author.PostAsync<object?>($"/api/v1/social/communities/{comm!.CommunityId}/join");
        var (_, post, _) = await author.PostAsync<PostDto>("/api/v1/social/posts", new { communityId = comm.CommunityId, body = "بوست بفيديو" });
        var path = $"/api/v1/social/posts/{post!.PostId}/video";

        Assert.Equal(400, (await author.UploadFormAsync<PostMediaDto>(path, "clip.mp4", Mp4, "video/mp4", new Dictionary<string, string> { ["transcript"] = " " })).Status);
        Assert.Equal(400, (await author.UploadFormAsync<PostMediaDto>(path, "clip.exe", Mp4, "application/octet-stream", new Dictionary<string, string> { ["transcript"] = "نص" })).Status);
        Assert.Equal(403, (await reader.UploadFormAsync<PostMediaDto>(path, "clip.mp4", Mp4, "video/mp4", new Dictionary<string, string> { ["transcript"] = "نص" })).Status);

        var (sOk, media, eOk) = await author.UploadFormAsync<PostMediaDto>(path, "clip.mp4", Mp4, "video/mp4", new Dictionary<string, string> { ["transcript"] = "ده نص الفيديو" });
        Assert.Null(eOk);
        Assert.Equal(201, sOk);
        Assert.Equal("video", media!.MediaType);
        Assert.Equal("ده نص الفيديو", media.Transcript);
        Assert.Equal(409, (await author.UploadFormAsync<PostMediaDto>(path, "clip.mp4", Mp4, "video/mp4", new Dictionary<string, string> { ["transcript"] = "تاني" })).Status);

        var (_, detail, _) = await reader.GetAsync<PostDetailDto>($"/api/v1/social/posts/{post.PostId}");
        Assert.Contains(detail!.Post.Media, m => m.MediaType == "video" && m.Transcript == "ده نص الفيديو");
    }
}
