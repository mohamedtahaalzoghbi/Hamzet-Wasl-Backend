using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Jobs;
using HamzetWasl.Application.Contracts.Match;
using HamzetWasl.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HamzetWasl.Api.Controllers;

[Route("api/v1/jobs")]
public sealed class JobsController(IJobService jobs) : ApiControllerBase
{
    private Guid? ViewerId => User.Identity?.IsAuthenticated == true ? CurrentUserId : null;

    /// <summary>[Public] Published jobs of approved organizations. Filters: q, location, employmentType (also employment_type), workArrangement (also work_arrangement), page with pageSize (also limit). A signed-in disabled user gets the jobs ranked by compatibility score with the score and reasons on each job; sort=recent turns the ranking off.</summary>
    [HttpGet]
    [AllowAnonymous]
    public async Task<ActionResult<ApiResponse<PagedResult<JobDto>>>> Search(
        [FromQuery] string? q, [FromQuery] string? employmentType, [FromQuery] string? workArrangement,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? location = null,
        [FromQuery(Name = "work_arrangement")] string? workArrangementSnake = null,
        [FromQuery(Name = "employment_type")] string? employmentTypeSnake = null,
        [FromQuery] int? limit = null, [FromQuery] string? sort = null, CancellationToken ct = default) =>
        Ok(Envelope(await jobs.SearchAsync(ViewerId, q, employmentType ?? employmentTypeSnake, workArrangement ?? workArrangementSnake, page, limit ?? pageSize, ct, location,
            rank: CurrentRole == "disabled_user" && sort != "recent")));

    /// <summary>[Public] One published job.</summary>
    [HttpGet("{id:guid}")]
    [AllowAnonymous]
    public async Task<ActionResult<ApiResponse<JobDto>>> Get(Guid id, CancellationToken ct) =>
        Ok(Envelope(await jobs.GetAsync(ViewerId, id, ct)));

    /// <summary>[Bearer Token — Disabled user] Published jobs ranked by a computed compatibility score (0-100) against the caller's employment preferences and skills, with the reasons.</summary>
    [HttpGet("matches")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<ActionResult<ApiResponse<PagedResult<JobMatchDto>>>> Matches([FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        Ok(Envelope(await jobs.MatchesAsync(CurrentUserId, page, pageSize, ct)));

    /// <summary>[Bearer Token — Disabled user] The compatibility score of one job for the caller, with the reasons (accommodations offered, skill overlap, work arrangement, employment type).</summary>
    [HttpGet("{id:guid}/match")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<ActionResult<ApiResponse<MatchDto>>> Match(Guid id, CancellationToken ct) =>
        Ok(Envelope(await jobs.MatchAsync(CurrentUserId, id, ct)));

    /// <summary>[Public] Comments on a job, oldest first.</summary>
    [HttpGet("{id:guid}/comments")]
    [AllowAnonymous]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<JobCommentDto>>>> Comments(Guid id, CancellationToken ct) =>
        Ok(Envelope(await jobs.GetCommentsAsync(id, ct)));

    /// <summary>[Bearer Token — any non-admin account] Comments on a job.</summary>
    [HttpPost("{id:guid}/comments")]
    [Authorize(Policy = "NonAdmin")]
    public async Task<ActionResult<ApiResponse<JobCommentDto>>> AddComment(Guid id, [FromBody] CreateJobCommentRequest request, CancellationToken ct) =>
        CreatedEnvelope(await jobs.AddCommentAsync(CurrentUserId, id, request.Body, ct));

    /// <summary>[Bearer Token — comment author or Admin] Hides a job comment.</summary>
    [HttpDelete("comments/{commentId:guid}")]
    [Authorize]
    public async Task<IActionResult> DeleteComment(Guid commentId, CancellationToken ct) { await jobs.DeleteCommentAsync(CurrentUserId, CurrentRole == "admin", commentId, ct); return NoContent(); }

    /// <summary>[Bearer Token — any non-admin account] Sets the caller's reaction on a job (like|support|thanks).</summary>
    [HttpPut("{id:guid}/reaction")]
    [Authorize(Policy = "NonAdmin")]
    public async Task<IActionResult> React(Guid id, [FromBody] JobReactRequest request, CancellationToken ct) { await jobs.ReactAsync(CurrentUserId, id, request.Type, ct); return NoContent(); }

    /// <summary>[Bearer Token — any non-admin account] Removes the caller's reaction.</summary>
    [HttpDelete("{id:guid}/reaction")]
    [Authorize(Policy = "NonAdmin")]
    public async Task<IActionResult> Unreact(Guid id, CancellationToken ct) { await jobs.UnreactAsync(CurrentUserId, id, ct); return NoContent(); }

    /// <summary>[Bearer Token — any non-admin account] Reposts a job (one per account, optional comment).</summary>
    [HttpPut("{id:guid}/repost")]
    [Authorize(Policy = "NonAdmin")]
    public async Task<IActionResult> Repost(Guid id, [FromBody] JobRepostRequest? request, CancellationToken ct) { await jobs.RepostAsync(CurrentUserId, id, request?.Comment, ct); return NoContent(); }

    /// <summary>[Bearer Token — any non-admin account] Removes the caller's repost.</summary>
    [HttpDelete("{id:guid}/repost")]
    [Authorize(Policy = "NonAdmin")]
    public async Task<IActionResult> Unrepost(Guid id, CancellationToken ct) { await jobs.UnrepostAsync(CurrentUserId, id, ct); return NoContent(); }

    /// <summary>[Bearer Token — Organization, approved] Publishes a job (optional skillIds = required skills).</summary>
    [HttpPost]
    [Authorize(Policy = "JobPoster")]
    public async Task<ActionResult<ApiResponse<JobDto>>> Create([FromBody] CreateJobRequest request, CancellationToken ct) =>
        CreatedEnvelope(await jobs.CreateAsync(CurrentUserId, request, ct));

    /// <summary>[Bearer Token — Organization] The organization's own jobs with application counts.</summary>
    [HttpGet("mine")]
    [Authorize(Policy = "JobPoster")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<JobDto>>>> Mine(CancellationToken ct) =>
        Ok(Envelope(await jobs.MineAsync(CurrentUserId, ct)));

    /// <summary>[Bearer Token — Organization owner or Admin] Edits a job. Only the fields that are sent change; status published|closed reopens or closes it.</summary>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = "OrganizationOrAdmin")]
    public async Task<ActionResult<ApiResponse<JobDto>>> Update(Guid id, [FromBody] UpdateJobRequest request, CancellationToken ct) =>
        Ok(Envelope(await jobs.UpdateAsync(CurrentUserId, CurrentRole == "admin", id, request, ct)));

    /// <summary>[Bearer Token — Organization owner or Admin] Closes a job.</summary>
    [HttpPost("{id:guid}/close")]
    [Authorize(Policy = "OrganizationOrAdmin")]
    public async Task<IActionResult> Close(Guid id, CancellationToken ct) { await jobs.CloseAsync(CurrentUserId, CurrentRole == "admin", id, ct); return NoContent(); }

    /// <summary>[Bearer Token — Disabled user] Applies to a job.</summary>
    [HttpPost("{id:guid}/apply")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<IActionResult> Apply(Guid id, [FromBody] ApplyRequest request, CancellationToken ct) { await jobs.ApplyAsync(CurrentUserId, id, request, ct); return NoContent(); }

    /// <summary>[Bearer Token — Disabled user] The caller's applications.</summary>
    [HttpGet("applications/mine")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ApplicationDto>>>> MyApplications(CancellationToken ct) =>
        Ok(Envelope(await jobs.MyApplicationsAsync(CurrentUserId, ct)));

    /// <summary>[Bearer Token — Organization owner] Applications of a job.</summary>
    [HttpGet("{id:guid}/applications")]
    [Authorize(Policy = "JobPoster")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ApplicationDto>>>> Applications(Guid id, CancellationToken ct) =>
        Ok(Envelope(await jobs.JobApplicationsAsync(CurrentUserId, id, ct)));

    /// <summary>[Bearer Token — Organization owner] Moves an application (reviewing|interview|accepted|rejected; under_review is accepted as reviewing).</summary>
    [HttpPut("applications/{applicationId:guid}/status")]
    [Authorize(Policy = "JobPoster")]
    public async Task<IActionResult> ChangeStatus(Guid applicationId, [FromBody] ChangeApplicationStatusRequest request, CancellationToken ct) { await jobs.ChangeStatusAsync(CurrentUserId, applicationId, request.Status, ct); return NoContent(); }
}
