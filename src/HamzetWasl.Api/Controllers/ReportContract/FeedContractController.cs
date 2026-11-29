using System.Text.Json;
using System.Text.Json.Serialization;
using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Jobs;
using HamzetWasl.Application.Contracts.Organization;
using HamzetWasl.Application.Contracts.Social;
using HamzetWasl.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HamzetWasl.Api.Controllers.ReportContract;

public sealed class ApplyBody
{
    [JsonPropertyName("application_text")] public string ApplicationText { get; set; } = string.Empty;
    [JsonPropertyName("voluntarily_shared_needs")] public string? VoluntarilySharedNeeds { get; set; }
}

public sealed class ToggleResult
{
    public bool Active { get; set; }
    public int Count { get; set; }
}

public sealed class CommentBody { public string Body { get; set; } = string.Empty; }

public sealed class PostBody
{
    public string Kind { get; set; } = "text";
    public string Body { get; set; } = string.Empty;
    [JsonPropertyName("media_url")] public string? MediaUrl { get; set; }
    [JsonPropertyName("media_alt")] public string? MediaAlt { get; set; }
    public string? Transcript { get; set; }
    [JsonPropertyName("community_id")] public Guid? CommunityId { get; set; }
}

/// <summary>Jobs (apply, like, repost), feed posts and follow suggestions with the paths of the product report.</summary>
[Authorize]
[Route("api/v1")]
public sealed class FeedContractController(IJobService jobs, ISocialService social) : ApiControllerBase
{
    private bool IsAdmin => CurrentRole == "admin";

    /// <summary>[Bearer — Disabled user] Applies to a job ({ application_text, voluntarily_shared_needs? }). 409 when the user already applied.</summary>
    [HttpPost("jobs/{jobId:guid}/applications")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<IActionResult> Apply(Guid jobId, [FromBody] ApplyBody body, CancellationToken ct)
    {
        await jobs.ApplyAsync(CurrentUserId, jobId, new ApplyRequest(body.ApplicationText, body.VoluntarilySharedNeeds), ct);
        return StatusCode(StatusCodes.Status201Created, Envelope<object?>(null));
    }

    /// <summary>[Bearer — Disabled user] All of the user's applications with the current status and status_changes[] ({ from, to, at }).</summary>
    [HttpGet("applications/me")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ApplicationDto>>>> MyApplications(CancellationToken ct) =>
        Ok(Envelope(await jobs.MyApplicationsAsync(CurrentUserId, ct)));

    /// <summary>[Bearer] Toggles the like on a job post. Returns { active, count }.</summary>
    [HttpPost("jobs/{jobId:guid}/like")]
    public async Task<ActionResult<ApiResponse<ToggleResult>>> ToggleJobLike(Guid jobId, CancellationToken ct)
    {
        var job = await jobs.GetAsync(CurrentUserId, jobId, ct);
        if (job.MyReaction is null) await jobs.ReactAsync(CurrentUserId, jobId, "like", ct);
        else await jobs.UnreactAsync(CurrentUserId, jobId, ct);
        var after = await jobs.GetAsync(CurrentUserId, jobId, ct);
        return Ok(Envelope(new ToggleResult { Active = after.MyReaction is not null, Count = after.ReactionsCount }));
    }

    /// <summary>[Bearer] Toggles the repost of a job post. Returns { active, count }.</summary>
    [HttpPost("jobs/{jobId:guid}/repost")]
    public async Task<ActionResult<ApiResponse<ToggleResult>>> ToggleJobRepost(Guid jobId, CancellationToken ct)
    {
        var job = await jobs.GetAsync(CurrentUserId, jobId, ct);
        if (!job.Reposted) await jobs.RepostAsync(CurrentUserId, jobId, null, ct);
        else await jobs.UnrepostAsync(CurrentUserId, jobId, ct);
        var after = await jobs.GetAsync(CurrentUserId, jobId, ct);
        return Ok(Envelope(new ToggleResult { Active = after.Reposted, Count = after.RepostsCount }));
    }

    /// <summary>[Bearer] Feed posts (?page=1&amp;limit=10&amp;community_id=).</summary>
    [HttpGet("posts")]
    public async Task<ActionResult<ApiResponse<PagedResult<PostDto>>>> Posts([FromQuery] int page = 1, [FromQuery] int limit = 10, [FromQuery(Name = "community_id")] Guid? communityId = null, CancellationToken ct = default) =>
        Ok(Envelope(await social.GetFeedAsync(CurrentUserId, communityId, null, false, page, Math.Clamp(limit, 1, 100), ct)));

    /// <summary>[Bearer] Creates a post ({ kind: text|photo|video, body, media_url?, media_alt?, transcript?, community_id? }). Without community_id the post goes to a community the user already joined (or the first one, which the user joins). Media is attached with POST /social/posts/{id}/media or /video.</summary>
    [HttpPost("posts")]
    public async Task<ActionResult<ApiResponse<PostDto>>> CreatePost([FromBody] PostBody b, CancellationToken ct)
    {
        var communityId = b.CommunityId;
        if (communityId is null)
        {
            var all = await social.GetCommunitiesAsync(CurrentUserId, ct);
            var pick = all.FirstOrDefault(c => c.Joined) ?? all.FirstOrDefault() ?? throw AppException.NotFound("لا توجد مجتمعات متاحة للنشر.");
            if (!pick.Joined) await social.JoinAsync(CurrentUserId, pick.CommunityId, ct);
            communityId = pick.CommunityId;
        }

        return CreatedEnvelope(await social.CreatePostAsync(CurrentUserId, new CreatePostRequest(communityId.Value, b.Body), ct));
    }

    /// <summary>[Owner or admin] Deletes a post.</summary>
    [HttpDelete("posts/{postId:guid}")]
    public async Task<IActionResult> DeletePost(Guid postId, CancellationToken ct)
    {
        await social.DeletePostAsync(CurrentUserId, IsAdmin, postId, ct);
        return NoContent();
    }

    /// <summary>[Bearer] Toggles the like on a post. Returns { active, count }.</summary>
    [HttpPost("posts/{postId:guid}/like")]
    public async Task<ActionResult<ApiResponse<ToggleResult>>> TogglePostLike(Guid postId, CancellationToken ct)
    {
        var before = (await social.GetPostAsync(CurrentUserId, postId, ct)).Post;
        if (before.MyReaction is null) await social.ReactAsync(CurrentUserId, postId, "like", ct);
        else await social.UnreactAsync(CurrentUserId, postId, ct);
        var after = (await social.GetPostAsync(CurrentUserId, postId, ct)).Post;
        return Ok(Envelope(new ToggleResult { Active = after.MyReaction is not null, Count = after.ReactionsCount }));
    }

    /// <summary>[Bearer] Toggles the repost of a post. Returns { active, count }.</summary>
    [HttpPost("posts/{postId:guid}/repost")]
    public async Task<ActionResult<ApiResponse<ToggleResult>>> TogglePostRepost(Guid postId, CancellationToken ct)
    {
        var before = (await social.GetPostAsync(CurrentUserId, postId, ct)).Post;
        if (!before.Reposted) await social.RepostAsync(CurrentUserId, postId, null, ct);
        else await social.UnrepostAsync(CurrentUserId, postId, ct);
        var after = (await social.GetPostAsync(CurrentUserId, postId, ct)).Post;
        return Ok(Envelope(new ToggleResult { Active = after.Reposted, Count = after.RepostsCount }));
    }

    /// <summary>[Bearer] Comments of a post.</summary>
    [HttpGet("posts/{postId:guid}/comments")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<CommentDto>>>> PostComments(Guid postId, CancellationToken ct) =>
        Ok(Envelope((await social.GetPostAsync(CurrentUserId, postId, ct)).Comments));

    /// <summary>[Bearer] Adds a comment ({ body }).</summary>
    [HttpPost("posts/{postId:guid}/comments")]
    public async Task<ActionResult<ApiResponse<CommentDto>>> AddPostComment(Guid postId, [FromBody] CommentBody b, CancellationToken ct) =>
        CreatedEnvelope(await social.AddCommentAsync(CurrentUserId, postId, b.Body, ct));

    /// <summary>[Bearer] Organizations suggested for the user to follow (approved ones the user does not follow yet).</summary>
    [HttpGet("suggestions/follow")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<FollowSuggestionDto>>>> Suggestions([FromQuery] int limit = 10, CancellationToken ct = default) =>
        Ok(Envelope(await social.FollowSuggestionsAsync(CurrentUserId, Math.Clamp(limit, 1, 50), ct)));

    /// <summary>[Bearer] Toggles the follow of an organization id (from suggestions/follow) or a user id. Returns { active }.</summary>
    [HttpPost("follow/{targetId:guid}")]
    public async Task<ActionResult<ApiResponse<ToggleResult>>> ToggleFollow(Guid targetId, CancellationToken ct)
    {
        PublicProfileDto? profile = null;
        try { profile = await social.GetProfileAsync(CurrentUserId, targetId, ct); }
        catch (AppException e) when (e.StatusCode == 404) { }

        if (profile is not null)
        {
            if (profile.IsFollowing) await social.UnfollowAsync(CurrentUserId, targetId, ct);
            else await social.FollowAsync(CurrentUserId, targetId, ct);
            return Ok(Envelope(new ToggleResult { Active = !profile.IsFollowing }));
        }

        var suggested = (await social.FollowSuggestionsAsync(CurrentUserId, 100, ct)).Any(s => s.OrganizationId == targetId);
        if (suggested) await social.FollowOrganizationAsync(CurrentUserId, targetId, ct);
        else await social.UnfollowOrganizationAsync(CurrentUserId, targetId, ct);
        return Ok(Envelope(new ToggleResult { Active = suggested }));
    }
}

public sealed class CompanyJobBody
{
    public string? Title { get; set; }
    public string? Description { get; set; }
    [JsonPropertyName("employment_type")] public string? EmploymentType { get; set; }
    [JsonPropertyName("work_arrangement")] public string? WorkArrangement { get; set; }
    public string? Location { get; set; }
    public List<JsonElement>? Accommodations { get; set; }
    public List<JsonElement>? Skills { get; set; }
    [JsonPropertyName("accessibility_information")] public string? AccessibilityInformation { get; set; }
    public string? Status { get; set; }
}

public sealed class StatusBody { public string Status { get; set; } = string.Empty; }

/// <summary>Company recruitment dashboard with the paths of the product report.</summary>
[Authorize(Roles = "company")]
[Route("api/v1/company")]
public sealed class CompanyContractController(IJobService jobs, IOrganizationService orgs, IMetaService meta) : ApiControllerBase
{
    /// <summary>[Company] Company profile and approval status (pending|approved|rejected).</summary>
    [HttpGet("me")]
    public async Task<ActionResult<ApiResponse<OrganizationResponse>>> Me(CancellationToken ct) =>
        Ok(Envelope(await orgs.GetAsync(CurrentUserId, ct)));

    /// <summary>[Company] The company's jobs with applicationsCount.</summary>
    [HttpGet("jobs")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<JobDto>>>> Jobs(CancellationToken ct) =>
        Ok(Envelope(await jobs.MineAsync(CurrentUserId, ct)));

    /// <summary>[Company — approved only] Publishes a job ({ title, description, employment_type, work_arrangement, location, accommodations[], skills[], accessibility_information }). 403 while the company is not approved.</summary>
    [HttpPost("jobs")]
    public async Task<ActionResult<ApiResponse<JobDto>>> Create([FromBody] CompanyJobBody b, CancellationToken ct)
    {
        var acc = Lookups.Resolve(b.Accommodations, await Lookups.AccommodationsAsync(meta, ct));
        var skills = Lookups.Resolve(b.Skills, await Lookups.SkillsAsync(meta, ct));
        var request = new CreateJobRequest(b.Title ?? string.Empty, b.Description ?? string.Empty, b.EmploymentType ?? string.Empty,
            b.WorkArrangement ?? string.Empty, b.Location ?? string.Empty, b.AccessibilityInformation ?? string.Empty, acc, null, skills);
        return CreatedEnvelope(await jobs.CreateAsync(CurrentUserId, request, ct));
    }

    /// <summary>[Company] Edits a job or closes it (status = closed).</summary>
    [HttpPatch("jobs/{jobId:guid}")]
    public async Task<ActionResult<ApiResponse<JobDto>>> Update(Guid jobId, [FromBody] CompanyJobBody b, CancellationToken ct)
    {
        int[]? acc = b.Accommodations is null ? null : Lookups.Resolve(b.Accommodations, await Lookups.AccommodationsAsync(meta, ct));
        int[]? skills = b.Skills is null ? null : Lookups.Resolve(b.Skills, await Lookups.SkillsAsync(meta, ct));
        var request = new UpdateJobRequest(b.Title, b.Description, b.EmploymentType, b.WorkArrangement, b.Location, b.AccessibilityInformation, acc, skills, null, b.Status);
        return Ok(Envelope(await jobs.UpdateAsync(CurrentUserId, false, jobId, request, ct)));
    }

    /// <summary>[Company] Archives (closes) a job.</summary>
    [HttpDelete("jobs/{jobId:guid}")]
    public async Task<IActionResult> Delete(Guid jobId, CancellationToken ct)
    {
        await jobs.CloseAsync(CurrentUserId, false, jobId, ct);
        return NoContent();
    }

    /// <summary>[Company] Applicants of a job. Only voluntarily_shared_needs is returned, never the stored needs.</summary>
    [HttpGet("jobs/{jobId:guid}/applications")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ApplicationDto>>>> Applications(Guid jobId, CancellationToken ct) =>
        Ok(Envelope(await jobs.JobApplicationsAsync(CurrentUserId, jobId, ct)));

    /// <summary>[Company] Changes an applicant's status ({ status: under_review|interview|accepted|rejected }) and records it in status_changes.</summary>
    [HttpPatch("applications/{applicationId:guid}/status")]
    public async Task<IActionResult> Status(Guid applicationId, [FromBody] StatusBody b, CancellationToken ct)
    {
        await jobs.ChangeStatusAsync(CurrentUserId, applicationId, b.Status, ct);
        return NoContent();
    }
}
