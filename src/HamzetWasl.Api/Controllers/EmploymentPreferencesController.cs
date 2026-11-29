using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Employment;
using HamzetWasl.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HamzetWasl.Api.Controllers;

[Authorize(Policy = "DisabledUser")]
[Route("api/v1/me/employment-preferences")]
public sealed class EmploymentPreferencesController(IEmploymentPreferenceService preferences) : ApiControllerBase
{
    /// <summary>[Bearer Token — Disabled user] The caller's job preferences (empty until saved, and while the needs consent is not granted).</summary>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<EmploymentPreferenceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<EmploymentPreferenceDto>>> Get(CancellationToken ct) =>
        Ok(Envelope(await preferences.GetAsync(CurrentUserId, ct)));

    /// <summary>
    /// [Bearer Token — Disabled user] Saves workArrangement (remote|onsite|hybrid), employmentType (full_time|part_time|internship),
    /// shiftType (day|evening|night|flexible), accommodationIds, extraAccommodations and skillIds (the skills to use).
    /// Needs the needs consent first (PUT /me/accessibility/consent), otherwise 422 NEEDS_CONSENT_REQUIRED.
    /// </summary>
    [HttpPut]
    [ProducesResponseType(typeof(ApiResponse<EmploymentPreferenceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<EmploymentPreferenceDto>>> Upsert(
        [FromBody] UpsertEmploymentPreferenceRequest request, CancellationToken ct) =>
        Ok(Envelope(await preferences.UpsertAsync(CurrentUserId, request, ct)));

    /// <summary>[Bearer Token — Disabled user] Deletes the saved job preferences (skills stay in the profile).</summary>
    [HttpDelete]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(CancellationToken ct)
    {
        await preferences.DeleteAsync(CurrentUserId, ct);
        return NoContent();
    }
}
