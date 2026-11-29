using System.Text.Json.Serialization;
using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Admin;
using HamzetWasl.Application.Contracts.Organization;
using HamzetWasl.Application.Contracts.Phase6;
using HamzetWasl.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HamzetWasl.Api.Controllers.ReportContract;

public sealed class InquiryBody
{
    [JsonPropertyName("organization_id")] public Guid? OrganizationId { get; set; }
    [JsonPropertyName("item_id")] public Guid ItemId { get; set; }
    public string Subject { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
}

public sealed class AssociationItemBody
{
    [JsonPropertyName("item_type")] public string ItemType { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    [JsonPropertyName("starts_at")] public DateTime? StartsAt { get; set; }
}

public sealed class ReplyBody { public string Body { get; set; } = string.Empty; }

/// <summary>Association dashboard and directory inquiries with the paths of the product report.</summary>
[Authorize]
[Route("api/v1")]
public sealed class DirectoryContractController(IDirectoryService directory, IOrganizationService organizations) : ApiControllerBase
{
    /// <summary>[Disabled user] Sends an inquiry about a directory item ({ organization_id, item_id, subject, body }); the organization is the item's owner.</summary>
    [HttpPost("directory/inquiries")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<ActionResult<ApiResponse<InquiryDto>>> Start([FromBody] InquiryBody b, CancellationToken ct) =>
        CreatedEnvelope(await directory.StartInquiryAsync(CurrentUserId, b.ItemId, new InquiryRequest(b.Subject, b.Body), ct));

    /// <summary>[Disabled user] The user's inquiries with the replies.</summary>
    [HttpGet("inquiries/me")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<InquiryDto>>>> Mine(CancellationToken ct) =>
        Ok(Envelope(await directory.InquiriesAsync(CurrentUserId, false, ct)));

    /// <summary>[Association] Association profile and approval status.</summary>
    [HttpGet("association/me")]
    [Authorize(Roles = "association")]
    public async Task<ActionResult<ApiResponse<OrganizationResponse>>> Me(CancellationToken ct) =>
        Ok(Envelope(await organizations.GetAsync(CurrentUserId, ct)));

    /// <summary>[Association] Items the association published.</summary>
    [HttpGet("association/items")]
    [Authorize(Roles = "association")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DirectoryItemDto>>>> Items(CancellationToken ct) =>
        Ok(Envelope(await directory.MineAsync(CurrentUserId, ct)));

    /// <summary>[Association — approved only] Publishes a service, program or event ({ item_type, title, description, starts_at? }). 403 before approval.</summary>
    [HttpPost("association/items")]
    [Authorize(Roles = "association")]
    public async Task<ActionResult<ApiResponse<DirectoryItemDto>>> CreateItem([FromBody] AssociationItemBody b, CancellationToken ct) =>
        CreatedEnvelope(await directory.CreateAsync(CurrentUserId, new DirectoryItemRequest(b.ItemType, b.Title, b.Description, b.StartsAt, null, true), ct));

    /// <summary>[Association] Inquiries received by the association.</summary>
    [HttpGet("association/inquiries")]
    [Authorize(Roles = "association")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<InquiryDto>>>> Received(CancellationToken ct) =>
        Ok(Envelope(await directory.InquiriesAsync(CurrentUserId, true, ct)));

    /// <summary>[Association] Replies to an inquiry ({ body }); the inquiry becomes replied.</summary>
    [HttpPost("association/inquiries/{inquiryId:guid}/reply")]
    [Authorize(Roles = "association")]
    public async Task<ActionResult<ApiResponse<InquiryDto>>> Reply(Guid inquiryId, [FromBody] ReplyBody b, CancellationToken ct) =>
        Ok(Envelope(await directory.ReplyAsync(CurrentUserId, inquiryId, b.Body, ct)));
}

public sealed class ObstacleBody
{
    [JsonPropertyName("place_id")] public Guid? PlaceId { get; set; }
    public string Description { get; set; } = string.Empty;
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
}

public sealed class PhraseBody { public string Text { get; set; } = string.Empty; }

/// <summary>Obstacle reports and the saved quick phrases with the paths of the product report.</summary>
[Authorize]
[Route("api/v1")]
public sealed class AssistContractController(IPlaceService places, IQuickPhraseService phrases) : ApiControllerBase
{
    /// <summary>[Bearer] Reports a path obstacle ({ place_id?, description }). Coordinates default to the place's, or 0 when neither is sent.</summary>
    [HttpPost("obstacles")]
    public async Task<ActionResult<ApiResponse<ObstacleDto>>> Report([FromBody] ObstacleBody b, CancellationToken ct)
    {
        var lat = b.Latitude ?? 0m;
        var lon = b.Longitude ?? 0m;
        if (b.PlaceId is { } id && b.Latitude is null && b.Longitude is null)
        {
            var place = await places.GetAsync(id, ct);
            lat = place.Latitude;
            lon = place.Longitude;
        }

        return CreatedEnvelope(await places.ReportObstacleAsync(CurrentUserId, new ObstacleRequest(b.PlaceId, b.Description, lat, lon), ct));
    }

    /// <summary>[Admin] Marks an obstacle as resolved after it was removed.</summary>
    [HttpPatch("obstacles/{obstacleId:guid}/resolve")]
    [Authorize(Roles = "admin")]
    public async Task<ActionResult<ApiResponse<ObstacleDto>>> Resolve(Guid obstacleId, CancellationToken ct) =>
        Ok(Envelope(await places.SetObstacleStatusAsync(obstacleId, "resolved", ct)));

    /// <summary>[Disabled user] Saved quick phrases.</summary>
    [HttpGet("tools/phrases")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<QuickPhraseDto>>>> List(CancellationToken ct) =>
        Ok(Envelope(await phrases.ListAsync(CurrentUserId, ct)));

    /// <summary>[Disabled user] Saves a quick phrase ({ text }, up to 300 characters, 50 per user).</summary>
    [HttpPost("tools/phrases")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<ActionResult<ApiResponse<QuickPhraseDto>>> Add([FromBody] PhraseBody b, CancellationToken ct) =>
        CreatedEnvelope(await phrases.AddAsync(CurrentUserId, b.Text, ct));

    /// <summary>[Disabled user] Deletes a quick phrase.</summary>
    [HttpDelete("tools/phrases/{phraseId:guid}")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<IActionResult> Delete(Guid phraseId, CancellationToken ct)
    {
        await phrases.DeleteAsync(CurrentUserId, phraseId, ct);
        return NoContent();
    }
}

public sealed class OrgReviewBody { public string Decision { get; set; } = string.Empty; public string? Note { get; set; } }
public sealed class VolunteerVerifyBody { public string Status { get; set; } = string.Empty; public string? Note { get; set; } }
public sealed class SafetyResolveBody
{
    public string? Resolution { get; set; }
    [JsonPropertyName("suspend_user")] public bool SuspendUser { get; set; }
}

/// <summary>Admin dashboard endpoints with the paths of the product report (organization and volunteer ids instead of review ids).</summary>
[Authorize(Roles = "admin")]
[Route("api/v1/admin")]
public sealed class AdminContractController(IAdminService admin, IStatsService stats) : ApiControllerBase
{
    /// <summary>[Admin] Quick statistics and the number of pending organization, volunteer and safety items.</summary>
    [HttpGet("overview")]
    public async Task<IActionResult> Overview(CancellationToken ct) => Ok(Envelope(await stats.AdminAsync(ct)));

    /// <summary>[Admin] Companies and associations (?status=pending|approved|rejected&amp;type=company|association).</summary>
    [HttpGet("organizations")]
    public async Task<ActionResult<ApiResponse<PagedResult<OrganizationReviewListItemDto>>>> Organizations([FromQuery] string? status, [FromQuery] string? type, [FromQuery] int page = 1, [FromQuery] int limit = 20, CancellationToken ct = default) =>
        Ok(Envelope(await admin.GetOrganizationReviewsAsync(status, page, Math.Clamp(limit, 1, 100), type, ct)));

    /// <summary>[Admin] Approves or rejects an organization by its organization id ({ decision: approved|rejected, note? }). Written to the audit log.</summary>
    [HttpPatch("organizations/{orgId:guid}/review")]
    public async Task<IActionResult> Review(Guid orgId, [FromBody] OrgReviewBody b, CancellationToken ct)
    {
        var approve = b.Decision?.Trim().ToLowerInvariant() switch
        {
            "approved" => true,
            "rejected" => false,
            _ => throw Support.Invalid("decision", "القرار لازم يكون approved أو rejected.")
        };

        var list = await admin.GetOrganizationReviewsAsync(null, 1, 100, null, ct);
        var review = list.Items.Where(r => r.OrganizationId == orgId).OrderByDescending(r => r.Status == "pending").ThenByDescending(r => r.RequestedAt).FirstOrDefault()
                     ?? throw AppException.NotFound();
        await admin.DecideOrganizationReviewAsync(review.ReviewId, CurrentUserId, new DecisionRequest { Approve = approve, Notes = b.Note }, ct);
        return NoContent();
    }

    /// <summary>[Admin] Volunteers (?status=pending|verified|rejected).</summary>
    [HttpGet("volunteers")]
    public async Task<ActionResult<ApiResponse<PagedResult<VolunteerReviewListItemDto>>>> Volunteers([FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int limit = 20, CancellationToken ct = default) =>
        Ok(Envelope(await admin.GetVolunteerReviewsAsync(status switch { "verified" => "approved", var s => s }, page, Math.Clamp(limit, 1, 100), ct)));

    /// <summary>[Admin] Verifies or rejects a volunteer by volunteer id ({ status: verified|rejected, note? }). Written to the audit log.</summary>
    [HttpPatch("volunteers/{volunteerId:guid}/verify")]
    public async Task<IActionResult> Verify(Guid volunteerId, [FromBody] VolunteerVerifyBody b, CancellationToken ct)
    {
        var approve = b.Status?.Trim().ToLowerInvariant() switch
        {
            "verified" or "approved" => true,
            "rejected" => false,
            _ => throw Support.Invalid("status", "الحالة لازم تكون verified أو rejected.")
        };

        var list = await admin.GetVolunteerReviewsAsync(null, 1, 100, ct);
        var review = list.Items.Where(r => r.VolunteerId == volunteerId).OrderByDescending(r => r.Status == "pending").FirstOrDefault()
                     ?? throw AppException.NotFound();
        await admin.DecideVolunteerReviewAsync(review.ReviewId, CurrentUserId, new DecisionRequest { Approve = approve, Notes = b.Note }, ct);
        return NoContent();
    }

    /// <summary>[Admin] Resolves a safety report ({ resolution, suspend_user }). suspend_user suspends the reported account at once. Written to the audit log.</summary>
    [HttpPatch("safety-reports/{reportId:guid}/resolve")]
    public async Task<IActionResult> Resolve(Guid reportId, [FromBody] SafetyResolveBody b, CancellationToken ct)
    {
        await admin.ResolveSafetyReportAsync(reportId, CurrentUserId, new ResolveSafetyReportRequest { Status = "resolved", Resolution = b.Resolution, SuspendUser = b.SuspendUser }, ct);
        return NoContent();
    }

    /// <summary>[Admin] The audit log, newest first (?page=1&amp;limit=10).</summary>
    [HttpGet("audits")]
    public async Task<ActionResult<ApiResponse<PagedResult<AdminAuditDto>>>> Audits([FromQuery] int page = 1, [FromQuery] int limit = 10, CancellationToken ct = default) =>
        Ok(Envelope(await admin.GetAuditAsync(page, Math.Clamp(limit, 1, 100), ct)));
}

/// <summary>GET /meta/lookups: every reference list in one call.</summary>
[AllowAnonymous]
[Route("api/v1/meta")]
public sealed class LookupsContractController(IMetaService meta, IPlaceService places) : ApiControllerBase
{
    /// <summary>[Public] need_types, accommodations, skills, cities, governorates, facility_types, interest_fields, suggested_skills, employment_types, work_arrangements and days.</summary>
    [HttpGet("lookups")]
    public async Task<IActionResult> Lookups(CancellationToken ct)
    {
        var governorates = await meta.GetGovernoratesAsync(ct);
        var skills = await meta.GetSkillsAsync(ct);
        return Ok(Envelope(new
        {
            need_types = await meta.GetNeedTypesAsync(ct),
            accommodations = await meta.GetAccommodationsAsync(ct),
            skills,
            cities = governorates.SelectMany(g => g.Areas).DistinctBy(a => a.Key).ToList(),
            governorates = governorates.Select(g => new { g.Key, g.NameAr }).ToList(),
            facility_types = await places.FacilityTypesAsync(ct),
            interest_fields = await meta.GetInterestsAsync(ct),
            suggested_skills = skills.Take(12).ToList(),
            employment_types = new[] { "full_time", "part_time", "internship" },
            work_arrangements = new[] { "remote", "onsite", "hybrid" },
            days = new[] { "saturday", "sunday", "monday", "tuesday", "wednesday", "thursday", "friday" }
        }));
    }
}
