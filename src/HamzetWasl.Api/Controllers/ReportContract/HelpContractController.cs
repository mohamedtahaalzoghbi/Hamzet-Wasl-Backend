using System.Text.Json;
using System.Text.Json.Serialization;
using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Help;
using HamzetWasl.Application.Contracts.Volunteer;
using HamzetWasl.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HamzetWasl.Api.Controllers.ReportContract;

public sealed class HelpRequestBody
{
    [JsonPropertyName("skill_id")] public JsonElement? SkillId { get; set; }
    [JsonPropertyName("help_mode")] public string HelpMode { get; set; } = "online";
    [JsonPropertyName("approximate_area")] public string ApproximateArea { get; set; } = string.Empty;
    [JsonPropertyName("preferred_day")] public string? PreferredDay { get; set; }
    public string? Urgency { get; set; }
    public string? Description { get; set; }
}

public sealed class OfferBody { public string? Message { get; set; } }
public sealed class RespondBody { public bool Accept { get; set; } }
public sealed class FeedbackBody { public int Rating { get; set; } public string? Comment { get; set; } }
public sealed class ConversationMessageBody { [JsonPropertyName("text_body")] public string TextBody { get; set; } = string.Empty; }

public sealed class SafetyReportBody
{
    [JsonPropertyName("reported_user_id")] public Guid ReportedUserId { get; set; }
    [JsonPropertyName("request_id")] public Guid? RequestId { get; set; }
    public string Description { get; set; } = string.Empty;
}

public sealed class VolunteerMeBody
{
    [JsonPropertyName("weekly_hours")] public int? WeeklyHours { get; set; }
    [JsonPropertyName("distance_km")] public int? DistanceKm { get; set; }
    public List<AvailabilityBody>? Availability { get; set; }
    public List<string>? Days { get; set; }
}

public sealed class AvailabilityBody
{
    [JsonPropertyName("starts_at")] public DateTime StartsAt { get; set; }
    [JsonPropertyName("ends_at")] public DateTime EndsAt { get; set; }
}

public sealed class TrainingSubmitBody { public Dictionary<string, JsonElement> Answers { get; set; } = []; }

/// <summary>Help requests, offers, mutual acceptance, conversations and safety reports with the paths of the product report.</summary>
[Authorize]
[Route("api/v1")]
public sealed class HelpContractController(IHelpService help, IVolunteerService volunteers, IMetaService meta) : ApiControllerBase
{
    private string Role => CurrentRole ?? "";

    /// <summary>[Disabled user or Volunteer] Disabled user: own requests with offers. Volunteer: { open, assigned } (open requests ranked for the volunteer, plus the requests they offered on).</summary>
    [HttpGet("help-requests")]
    [Authorize(Policy = "DisabledUserOrVolunteer")]
    public async Task<IActionResult> List([FromQuery] int page = 1, [FromQuery] int limit = 20, CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 100);
        if (Role == "volunteer")
        {
            var open = await help.GetOpenAsync(CurrentUserId, new OpenHelpFilter(null, null, null, true), page, limit, ct);
            var mine = await help.GetMineAsync(CurrentUserId, Role, 1, limit, ct);
            return Ok(Envelope(new { open, assigned = mine }));
        }

        return Ok(Envelope(await help.GetMineAsync(CurrentUserId, Role, page, limit, ct)));
    }

    /// <summary>[Disabled user] Creates a help request ({ skill_id, help_mode: online|field, approximate_area, preferred_day, urgency: normal|urgent, description }).</summary>
    [HttpPost("help-requests")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<ActionResult<ApiResponse<HelpRequestDto>>> Create([FromBody] HelpRequestBody b, CancellationToken ct)
    {
        int? skillId = null;
        if (b.SkillId is { } el)
        {
            var ids = Lookups.Resolve([el], await Lookups.SkillsAsync(meta, ct));
            if (ids.Length > 0) skillId = ids[0];
        }

        DateTime? when = DateTime.TryParse(b.PreferredDay, out var d) ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : null;
        var request = new CreateHelpRequestRequest(b.HelpMode, "other", b.Description, b.ApproximateArea, b.Urgency, when, skillId);
        return CreatedEnvelope(await help.CreateRequestAsync(CurrentUserId, request, ct));
    }

    /// <summary>[Disabled user] Cancels an open request.</summary>
    [HttpPatch("help-requests/{requestId:guid}/cancel")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<IActionResult> Cancel(Guid requestId, CancellationToken ct)
    {
        await help.CancelAsync(CurrentUserId, requestId, ct);
        return NoContent();
    }

    /// <summary>[Disabled user] Completes the request.</summary>
    [HttpPatch("help-requests/{requestId:guid}/complete")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<IActionResult> Complete(Guid requestId, CancellationToken ct)
    {
        await help.CompleteAsync(CurrentUserId, requestId, ct);
        return NoContent();
    }

    /// <summary>[Volunteer] Offers help ({ message }). Field requests need a verified volunteer in the same area who passed the training (403 otherwise).</summary>
    [HttpPost("help-requests/{requestId:guid}/offers")]
    [Authorize(Policy = "Volunteer")]
    public async Task<ActionResult<ApiResponse<HelpOfferDto>>> Offer(Guid requestId, [FromBody] OfferBody b, CancellationToken ct) =>
        CreatedEnvelope(await help.OfferAsync(CurrentUserId, requestId, new CreateHelpOfferRequest(b.Message), ct));

    /// <summary>[Disabled user] Selects one offer: the request becomes accepted and the volunteer must confirm.</summary>
    [HttpPost("help-requests/{requestId:guid}/offers/{offerId:guid}/select")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<ActionResult<ApiResponse<HelpRequestDetailDto>>> Select(Guid requestId, Guid offerId, CancellationToken ct) =>
        Ok(Envelope(await help.AcceptOfferAsync(CurrentUserId, requestId, offerId, ct)));

    /// <summary>[Volunteer] Answers the selection ({ accept }). Accept opens the private conversation; decline reopens the request.</summary>
    [HttpPost("help-requests/{requestId:guid}/assignment/respond")]
    [Authorize(Policy = "Volunteer")]
    public async Task<IActionResult> Respond(Guid requestId, [FromBody] RespondBody b, CancellationToken ct)
    {
        if (b.Accept) return Ok(Envelope(await help.ConfirmAssignmentAsync(CurrentUserId, requestId, ct)));
        await help.DeclineAssignmentAsync(CurrentUserId, requestId, ct);
        return NoContent();
    }

    /// <summary>[Disabled user or Volunteer] Rates the experience after completion ({ rating 1..5, comment }). One rating per author and request.</summary>
    [HttpPost("help-requests/{requestId:guid}/feedback")]
    [Authorize(Policy = "DisabledUserOrVolunteer")]
    public async Task<IActionResult> Feedback(Guid requestId, [FromBody] FeedbackBody b, CancellationToken ct)
    {
        await help.FeedbackAsync(CurrentUserId, requestId, new HelpFeedbackRequest(b.Rating, b.Comment), ct);
        return StatusCode(StatusCodes.Status201Created, Envelope<object?>(null));
    }

    /// <summary>[Both mutually accepted parties] Messages of the private conversation. 403 for anyone else or before mutual acceptance.</summary>
    [HttpGet("conversations/{requestId:guid}")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<HelpMessageDto>>>> Messages(Guid requestId, CancellationToken ct) =>
        Ok(Envelope(await help.GetMessagesAsync(CurrentUserId, requestId, ct)));

    /// <summary>[Both mutually accepted parties] Sends a text message ({ text_body }).</summary>
    [HttpPost("conversations/{requestId:guid}/messages")]
    public async Task<ActionResult<ApiResponse<HelpMessageDto>>> Send(Guid requestId, [FromBody] ConversationMessageBody b, CancellationToken ct) =>
        CreatedEnvelope(await help.SendMessageAsync(CurrentUserId, requestId, b.TextBody, ct));

    /// <summary>[Disabled user or Volunteer] Files a safety report at any stage ({ reported_user_id, request_id?, description }).</summary>
    [HttpPost("safety-reports")]
    [Authorize(Policy = "DisabledUserOrVolunteer")]
    public async Task<ActionResult<ApiResponse<MySafetyReportDto>>> Report([FromBody] SafetyReportBody b, CancellationToken ct) =>
        CreatedEnvelope(await help.ReportUserAsync(CurrentUserId, new CreateSafetyReportRequest(b.ReportedUserId, b.RequestId, b.Description), ct));

    /// <summary>[Bearer] The safety reports the user filed, with their status.</summary>
    [HttpGet("safety-reports/me")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<MySafetyReportDto>>>> MyReports(CancellationToken ct) =>
        Ok(Envelope(await help.MyReportsAsync(CurrentUserId, ct)));

    /// <summary>[Volunteer] Volunteer profile, verification status, training result and location.</summary>
    [HttpGet("volunteer/me")]
    [Authorize(Policy = "Volunteer")]
    public async Task<IActionResult> VolunteerMe(CancellationToken ct) =>
        Ok(Envelope(new
        {
            profile = await volunteers.GetProfileAsync(CurrentUserId, ct),
            location = await volunteers.GetLocationAsync(CurrentUserId, ct),
            verification = await volunteers.GetVerificationAsync(CurrentUserId, ct),
            availability = await volunteers.GetAvailabilityAsync(CurrentUserId, ct),
            days = await volunteers.GetAvailableDaysAsync(CurrentUserId, ct)
        }));

    /// <summary>[Volunteer] Updates weekly hours, distance range (km) and availability slots. Fields that are not sent keep their value.</summary>
    [HttpPatch("volunteer/me")]
    [Authorize(Policy = "Volunteer")]
    public async Task<IActionResult> PatchVolunteerMe([FromBody] VolunteerMeBody b, CancellationToken ct)
    {
        if (b.WeeklyHours is not null)
        {
            var p = await volunteers.GetProfileAsync(CurrentUserId, ct);
            await volunteers.UpdateProfileAsync(CurrentUserId, new UpdateVolunteerProfileRequest
            {
                Introduction = p.Introduction, HelpMode = p.HelpMode, SkillLevel = p.SkillLevel, ExperienceNotes = p.ExperienceNotes,
                WeeklyHours = b.WeeklyHours.Value, SkillIds = p.Skills.Select(s => s.Id).ToList()
            }, ct);
        }

        if (b.DistanceKm is not null)
        {
            var l = await volunteers.GetLocationAsync(CurrentUserId, ct);
            await volunteers.UpdateLocationAsync(CurrentUserId, new VolunteerLocationRequest
            {
                Governorate = l.Governorate, ServiceArea = l.ServiceArea, Latitude = l.Latitude, Longitude = l.Longitude, ServiceRadiusKm = b.DistanceKm
            }, ct);
        }

        if (b.Availability is not null)
        {
            await volunteers.SetAvailabilityAsync(CurrentUserId,
                b.Availability.Select(a => new AvailabilityInput { StartsAt = a.StartsAt, EndsAt = a.EndsAt }).ToList(), ct);
        }

        if (b.Days is not null) await volunteers.SetAvailableDaysAsync(CurrentUserId, b.Days, ct);

        return Ok(Envelope(await volunteers.GetProfileAsync(CurrentUserId, ct)));
    }

    /// <summary>[Volunteer] Awareness quiz questions.</summary>
    [HttpGet("volunteer/training/questions")]
    [Authorize(Policy = "Volunteer")]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<QuizQuestionDto>>>> Questions(CancellationToken ct) =>
        Ok(Envelope(await volunteers.GetQuizAsync(CurrentUserId, ct)));

    /// <summary>[Volunteer] Submits { answers: { q1, q2, q3 } }. Keys are question ids or q1..qN in question order; values are the option index (0-based) or a letter a, b, c. Passing sets training_passed.</summary>
    [HttpPost("volunteer/training/submit")]
    [Authorize(Policy = "Volunteer")]
    public async Task<ActionResult<ApiResponse<QuizAttemptResultDto>>> Submit([FromBody] TrainingSubmitBody b, CancellationToken ct)
    {
        var questions = await volunteers.GetQuizAsync(CurrentUserId, ct);
        var inputs = new List<QuizAnswerInput>();
        foreach (var (key, value) in b.Answers)
        {
            var q = questions.FirstOrDefault(x => string.Equals(x.QuestionId, key, StringComparison.OrdinalIgnoreCase));
            if (q is null && key.Length > 1 && (key[0] is 'q' or 'Q') && int.TryParse(key.AsSpan(1), out var n) && n >= 1 && n <= questions.Count) q = questions[n - 1];
            if (q is null) throw Support.Invalid("answers", $"سؤال غير معروف: {key}");
            int index;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var i)) index = i;
            else
            {
                var s = value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() ?? "" : "";
                if (int.TryParse(s, out var parsed)) index = parsed;
                else if (s.Length == 1 && char.IsLetter(s[0])) index = char.ToLowerInvariant(s[0]) - 'a';
                else index = q.Options.ToList().FindIndex(o => string.Equals(o, s, StringComparison.Ordinal));
            }

            inputs.Add(new QuizAnswerInput { QuestionId = q.QuestionId, OptionIndex = index });
        }

        return Ok(Envelope(await volunteers.SubmitQuizAsync(CurrentUserId, inputs, ct)));
    }
}
