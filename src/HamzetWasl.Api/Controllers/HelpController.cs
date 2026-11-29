using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Help;
using HamzetWasl.Application.Contracts.Match;
using HamzetWasl.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HamzetWasl.Api.Controllers;

[Authorize]
[Route("api/v1/help")]
public sealed class HelpController(IHelpService help) : ApiControllerBase
{
    private string Role => CurrentRole ?? "";

    /// <summary>[Bearer Token — Disabled user] Creates a help request (helpMode online|field, category reading|accompaniment|explanation|other (free text is accepted and mapped to one of these), approximateArea, urgency normal|urgent).</summary>
    [HttpPost("requests")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<ActionResult<ApiResponse<HelpRequestDto>>> Create([FromBody] CreateHelpRequestRequest request, CancellationToken ct) =>
        CreatedEnvelope(await help.CreateRequestAsync(CurrentUserId, request, ct));

    /// <summary>[Bearer Token — Disabled user or Volunteer] The caller's own requests (disabled user) or the requests the volunteer offered on.</summary>
    [HttpGet("requests/mine")]
    [Authorize(Policy = "DisabledUserOrVolunteer")]
    public async Task<ActionResult<ApiResponse<PagedResult<HelpRequestDto>>>> Mine([FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        Ok(Envelope(await help.GetMineAsync(CurrentUserId, Role, page, pageSize, ct)));

    /// <summary>[Bearer Token — Volunteer] Open requests a volunteer can offer on. A volunteer who is not approved yet sees online requests only; field requests need an approved volunteer who chose online_and_field. Filters: mode (online|field), area (text contained in the request area), skillId, matchMyProfile (only requests in the volunteer's governorate/service area whose skill the volunteer has, or that name no skill). Requests waiting for a volunteer's confirmation are not listed.</summary>
    [HttpGet("requests/open")]
    [Authorize(Policy = "Volunteer")]
    public async Task<ActionResult<ApiResponse<PagedResult<HelpRequestDto>>>> Open([FromQuery] string? mode, [FromQuery] string? area, [FromQuery] int? skillId, [FromQuery] bool matchMyProfile = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        Ok(Envelope(await help.GetOpenAsync(CurrentUserId, new OpenHelpFilter(mode, area, skillId, matchMyProfile), page, pageSize, ct)));

    /// <summary>[Bearer Token] Request detail with offers (requester sees all, a volunteer sees only their own).</summary>
    [HttpGet("requests/{id:guid}")]
    public async Task<ActionResult<ApiResponse<HelpRequestDetailDto>>> Detail(Guid id, CancellationToken ct) =>
        Ok(Envelope(await help.GetDetailAsync(CurrentUserId, Role, id, ct)));

    /// <summary>[Bearer Token — Volunteer] Sends an offer on an open request. Online requests accept any volunteer who was not rejected; field requests need an approved volunteer who chose online_and_field.</summary>
    [HttpPost("requests/{id:guid}/offers")]
    [Authorize(Policy = "Volunteer")]
    public async Task<ActionResult<ApiResponse<HelpOfferDto>>> Offer(Guid id, [FromBody] CreateHelpOfferRequest request, CancellationToken ct) =>
        CreatedEnvelope(await help.OfferAsync(CurrentUserId, id, request, ct));

    /// <summary>[Bearer Token — Requester or Admin] The offers of a request ranked by a computed compatibility score (0-100) with the reasons: help mode, area, skills, rating, experience.</summary>
    [HttpGet("requests/{id:guid}/matches")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<VolunteerOfferMatchDto>>>> Matches(Guid id, CancellationToken ct) =>
        Ok(Envelope(await help.GetOfferMatchesAsync(CurrentUserId, Role, id, ct)));

    /// <summary>[Bearer Token — Requester] Picks one offer. The volunteer must confirm (POST requests/{id}/confirm) before the chat opens and the other offers are rejected; until then the request stays open and the pick can be replaced by picking another offer.</summary>
    [HttpPost("requests/{id:guid}/accept")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<ActionResult<ApiResponse<HelpRequestDetailDto>>> Accept(Guid id, [FromBody] AcceptHelpOfferRequest request, CancellationToken ct) =>
        Ok(Envelope(await help.AcceptOfferAsync(CurrentUserId, id, request.OfferId, ct)));

    /// <summary>[Bearer Token — Picked volunteer] Confirms the pick: the request becomes accepted, the other offers are rejected and the chat opens.</summary>
    [HttpPost("requests/{id:guid}/confirm")]
    [Authorize(Policy = "Volunteer")]
    public async Task<ActionResult<ApiResponse<HelpRequestDetailDto>>> Confirm(Guid id, CancellationToken ct) =>
        Ok(Envelope(await help.ConfirmAssignmentAsync(CurrentUserId, id, ct)));

    /// <summary>[Bearer Token — Picked volunteer] Declines the pick: the offer is marked declined, the requester is told, and the request stays open for other offers.</summary>
    [HttpPost("requests/{id:guid}/decline")]
    [Authorize(Policy = "Volunteer")]
    public async Task<IActionResult> Decline(Guid id, CancellationToken ct) { await help.DeclineAssignmentAsync(CurrentUserId, id, ct); return NoContent(); }

    /// <summary>[Bearer Token — Requester or assigned volunteer] Moves an accepted request to in_progress (the help has started). Calling it again on an in_progress request does nothing.</summary>
    [HttpPost("requests/{id:guid}/start")]
    [Authorize(Policy = "DisabledUserOrVolunteer")]
    public async Task<IActionResult> Start(Guid id, CancellationToken ct) { await help.StartAsync(CurrentUserId, id, ct); return NoContent(); }

    /// <summary>[Bearer Token — Requester] Cancels an open or accepted request.</summary>
    [HttpPost("requests/{id:guid}/cancel")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct) { await help.CancelAsync(CurrentUserId, id, ct); return NoContent(); }

    /// <summary>[Bearer Token — Requester] Marks an accepted or in_progress request as completed.</summary>
    [HttpPost("requests/{id:guid}/complete")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<IActionResult> Complete(Guid id, CancellationToken ct) { await help.CompleteAsync(CurrentUserId, id, ct); return NoContent(); }

    /// <summary>[Bearer Token — Requester or assigned volunteer] Chat messages of an accepted request.</summary>
    [HttpGet("requests/{id:guid}/messages")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<HelpMessageDto>>>> Messages(Guid id, CancellationToken ct) =>
        Ok(Envelope(await help.GetMessagesAsync(CurrentUserId, id, ct)));

    /// <summary>[Bearer Token — Requester or assigned volunteer] Sends a text message.</summary>
    [HttpPost("requests/{id:guid}/messages")]
    public async Task<ActionResult<ApiResponse<HelpMessageDto>>> Send(Guid id, [FromBody] SendHelpMessageRequest request, CancellationToken ct) =>
        CreatedEnvelope(await help.SendMessageAsync(CurrentUserId, id, request.Text, ct));

    /// <summary>[Bearer Token — Requester or assigned volunteer] Rates the other party (1-5) after completion.</summary>
    [HttpPost("requests/{id:guid}/feedback")]
    public async Task<IActionResult> Feedback(Guid id, [FromBody] HelpFeedbackRequest request, CancellationToken ct) { await help.FeedbackAsync(CurrentUserId, id, request, ct); return NoContent(); }

    /// <summary>[Bearer Token — Requester or assigned volunteer] Files a safety report about the other party.</summary>
    [HttpPost("requests/{id:guid}/safety-report")]
    public async Task<IActionResult> Report(Guid id, [FromBody] HelpSafetyReportRequest request, CancellationToken ct) { await help.ReportAsync(CurrentUserId, id, request, ct); return NoContent(); }
}
