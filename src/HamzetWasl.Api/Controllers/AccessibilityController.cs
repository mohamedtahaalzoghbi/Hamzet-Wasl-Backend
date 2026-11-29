using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Profile;
using HamzetWasl.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HamzetWasl.Api.Controllers;

[Authorize(Policy = "DisabledUser")]
[Route("api/v1/me/accessibility")]
public sealed class AccessibilityController : ApiControllerBase
{
    private readonly IAccessibilityService _accessibility;

    public AccessibilityController(IAccessibilityService accessibility) => _accessibility = accessibility;

    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<AccessibilityResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AccessibilityResponse>>> Get(CancellationToken ct) =>
        Ok(Envelope(await _accessibility.GetAsync(CurrentUserId, ct)));

    [HttpPut]
    [ProducesResponseType(typeof(ApiResponse<AccessibilityResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AccessibilityResponse>>> Upsert(
        [FromBody] UpsertAccessibilityRequest request, CancellationToken ct) =>
        Ok(Envelope(await _accessibility.UpsertAsync(CurrentUserId, request, ct)));

    /// <summary>The consent to store the caller's accessibility needs: granted or not, and whether needs data is stored.</summary>
    [HttpGet("consent")]
    [ProducesResponseType(typeof(ApiResponse<NeedsConsentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NeedsConsentDto>>> GetConsent(CancellationToken ct) =>
        Ok(Envelope(await _accessibility.GetConsentAsync(CurrentUserId, ct)));

    /// <summary>Grants the needs consent (idempotent). Required before saving employment preferences.</summary>
    [HttpPut("consent")]
    [ProducesResponseType(typeof(ApiResponse<NeedsConsentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NeedsConsentDto>>> GrantConsent(
        [FromBody] GrantNeedsConsentRequest? request, CancellationToken ct) =>
        Ok(Envelope(await _accessibility.GrantConsentAsync(CurrentUserId, request?.PolicyVersion, ct)));

    /// <summary>Withdraws the needs consent and deletes the stored needs data (accessibility profile and employment preferences).</summary>
    [HttpDelete("consent")]
    [ProducesResponseType(typeof(ApiResponse<NeedsConsentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NeedsConsentDto>>> WithdrawConsent(CancellationToken ct) =>
        Ok(Envelope(await _accessibility.WithdrawConsentAsync(CurrentUserId, ct)));

    [HttpDelete]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(CancellationToken ct)
    {
        await _accessibility.DeleteAsync(CurrentUserId, ct);
        return NoContent();
    }
}
