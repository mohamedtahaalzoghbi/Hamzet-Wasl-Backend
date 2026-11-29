using System.Text.Json;
using System.Text.Json.Serialization;
using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Employment;
using HamzetWasl.Application.Contracts.Profile;
using HamzetWasl.Application.Interfaces;
using HamzetWasl.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HamzetWasl.Api.Controllers.ReportContract;

public sealed class SettingsBody
{
    public string? Bio { get; set; }
    public List<JsonElement>? Interests { get; set; }
    public List<JsonElement>? Skills { get; set; }
}

public sealed class AccessibilityPatchBody
{
    [JsonPropertyName("need_types")] public List<string>? NeedTypes { get; set; }
    public JsonElement? FontSize { get; set; }
    public bool? HighContrast { get; set; }
    public bool? LargeTargets { get; set; }
    public bool? ReducedMotion { get; set; }
    public bool? ScreenReader { get; set; }
    [JsonPropertyName("manual_overrides")] public JsonElement? ManualOverrides { get; set; }
}

public sealed class SeekerProfileBody
{
    [JsonPropertyName("extra_accommodations")] public List<string>? ExtraAccommodations { get; set; }
    [JsonPropertyName("work_arrangements")] public List<string>? WorkArrangements { get; set; }
    [JsonPropertyName("employment_types")] public List<string>? EmploymentTypes { get; set; }
    public List<JsonElement>? Skills { get; set; }
    [JsonPropertyName("need_types")] public List<string>? NeedTypes { get; set; }
}

public sealed class ConsentBody
{
    public string? Purpose { get; set; }
    [JsonPropertyName("need_types")] public List<string>? NeedTypes { get; set; }
}

/// <summary>Account, settings, adaptive accessibility and consent endpoints with the paths and field names of the product report.</summary>
[Authorize]
[Route("api/v1/me")]
public sealed class MeContractController(
    IAuthService auth, IProfileService profiles, IAccessibilityService accessibility, IEmploymentPreferenceService employment,
    IVolunteerService volunteers, IOrganizationService organizations, IMetaService meta) : ApiControllerBase
{
    private async Task<AccessibilityResponse?> CurrentAccessibilityAsync(CancellationToken ct)
    {
        try { return await accessibility.GetAsync(CurrentUserId, ct); }
        catch (AppException e) when (e.StatusCode == 404) { return null; }
    }

    /// <summary>[Bearer] The current user with the linked profile (seekerProfile, volunteer or organization) and the accessibility settings.</summary>
    [HttpGet]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var role = CurrentRole;
        object? seeker = null, volunteer = null, organization = null;
        if (role == RoleNames.DisabledUser) seeker = await employment.GetAsync(CurrentUserId, ct);
        else if (role == RoleNames.Volunteer) volunteer = await volunteers.GetProfileAsync(CurrentUserId, ct);
        else if (role is RoleNames.Company or RoleNames.Association or RoleNames.Shop) organization = await organizations.GetAsync(CurrentUserId, ct);
        return Ok(Envelope(new
        {
            user = await auth.GetSessionAsync(CurrentUserId, ct),
            profile = await profiles.GetAsync(CurrentUserId, ct),
            accessibility = await CurrentAccessibilityAsync(ct),
            seekerProfile = seeker,
            volunteer,
            organization
        }));
    }

    /// <summary>[Bearer] Partial update of { bio, interests[], skills[] }. Interests and skills may be catalogue ids, keys or names.</summary>
    [HttpPatch("settings")]
    public async Task<IActionResult> Settings([FromBody] SettingsBody b, CancellationToken ct)
    {
        if (b.Bio is not null)
        {
            var p = await profiles.GetAsync(CurrentUserId, ct);
            await profiles.UpdateAsync(CurrentUserId, new UpdateProfileRequest { DisplayName = p.DisplayName, Bio = b.Bio, City = p.City, Visibility = p.Visibility }, ct);
        }

        if (b.Interests is not null) await profiles.SetInterestsAsync(CurrentUserId, Lookups.Resolve(b.Interests, await Lookups.InterestsAsync(meta, ct)), ct);
        if (b.Skills is not null) await profiles.SetSkillsAsync(CurrentUserId, Lookups.Resolve(b.Skills, await Lookups.SkillsAsync(meta, ct)), ct);
        return Ok(Envelope(await profiles.GetAsync(CurrentUserId, ct)));
    }

    private async Task<AccessibilityResponse> MergeAccessibilityAsync(IReadOnlyList<string>? needTypes, AccessibilityPatchBody? p, CancellationToken ct)
    {
        var cur = await CurrentAccessibilityAsync(ct);
        var types = needTypes ?? cur?.NeedTypes ?? [];
        if (types.Count == 0) throw Support.Invalid("need_types", "اختر فئة إتاحة واحدة على الأقل.");

        var theme = cur?.Theme ?? AccessibilityThemes.System;
        if (p?.HighContrast is { } hc) theme = hc ? AccessibilityThemes.HighContrast : (theme == AccessibilityThemes.HighContrast ? AccessibilityThemes.Light : theme);
        var scale = cur?.FontScale ?? 1.0m;
        if (p?.FontSize is { } fs) scale = ParseFontScale(fs);
        var mode = cur?.InteractionMode ?? InteractionModes.Touch;
        if (p?.ScreenReader is { } sr) mode = sr ? InteractionModes.ScreenReader : (mode == InteractionModes.ScreenReader ? InteractionModes.Touch : mode);

        var overrides = p?.ManualOverrides ?? cur?.ManualOverrides;
        if (p?.LargeTargets is { } lt)
        {
            var dict = overrides is { ValueKind: JsonValueKind.Object } o
                ? o.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone())
                : [];
            dict["largeTargets"] = JsonSerializer.SerializeToElement(lt);
            overrides = JsonSerializer.SerializeToElement(dict);
        }

        var request = new UpsertAccessibilityRequest
        {
            NeedType = types[0], NeedTypes = types.ToList(), Theme = theme, FontScale = scale,
            ReducedMotion = p?.ReducedMotion ?? cur?.ReducedMotion ?? false, InteractionMode = mode,
            NotificationMode = cur?.NotificationMode ?? NotificationModes.InApp, ManualOverrides = overrides
        };
        return await accessibility.UpsertAsync(CurrentUserId, request, ct);
    }

    private static decimal ParseFontScale(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Number && e.TryGetDecimal(out var n)) return n > 2 ? Math.Clamp(n / 16m, 1.0m, 2.0m) : Math.Clamp(n, 1.0m, 2.0m);
        return (e.ValueKind == JsonValueKind.String ? e.GetString() : null)?.Trim().ToLowerInvariant() switch
        {
            "normal" or "medium" or "default" => 1.0m,
            "large" => 1.25m,
            "xlarge" or "x-large" => 1.5m,
            "xxlarge" or "xx-large" => 2.0m,
            var s when decimal.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out var d) => Math.Clamp(d > 2 ? d / 16m : d, 1.0m, 2.0m),
            _ => throw Support.Invalid("fontSize", "حجم الخط غير صحيح.")
        };
    }

    /// <summary>[Bearer] Saves accessibility customisations ({ need_types[], fontSize, highContrast, largeTargets, reducedMotion, screenReader, manual_overrides }). Fields that are not sent keep their current value; the preset is resolved from the merged settings.</summary>
    [HttpPatch("accessibility")]
    public async Task<ActionResult<ApiResponse<AccessibilityResponse>>> PatchAccessibility([FromBody] AccessibilityPatchBody b, CancellationToken ct) =>
        Ok(Envelope(await MergeAccessibilityAsync(b.NeedTypes, b, ct)));

    /// <summary>[Disabled user] Matching preferences ({ extra_accommodations[], work_arrangements[], employment_types[], skills[], need_types[] }). Needs a granted consent (422 NEEDS_CONSENT_REQUIRED).</summary>
    [HttpPatch("seeker-profile")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<IActionResult> SeekerProfile([FromBody] SeekerProfileBody b, CancellationToken ct)
    {
        var cur = await employment.GetAsync(CurrentUserId, ct);
        var skillIds = b.Skills is null ? cur.Skills.Select(s => s.SkillId).ToArray() : Lookups.Resolve(b.Skills, await Lookups.SkillsAsync(meta, ct));
        var result = await employment.UpsertAsync(CurrentUserId, new UpsertEmploymentPreferenceRequest(
            b.WorkArrangements?.FirstOrDefault() ?? cur.WorkArrangement,
            b.EmploymentTypes?.FirstOrDefault() ?? cur.EmploymentType,
            cur.ShiftType,
            cur.Accommodations.Select(a => a.AccommodationId).ToArray(),
            b.ExtraAccommodations is null ? cur.ExtraAccommodations : string.Join("، ", b.ExtraAccommodations),
            skillIds), ct);
        if (b.NeedTypes is not null) await MergeAccessibilityAsync(b.NeedTypes, null, ct);
        return Ok(Envelope(result));
    }

    /// <summary>[Disabled user] Grants the separate consent to store declared needs ({ purpose: store_declared_needs, need_types[] }).</summary>
    [HttpPost("consent")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<ActionResult<ApiResponse<NeedsConsentDto>>> Grant([FromBody] ConsentBody b, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(b.Purpose) && b.Purpose != "store_declared_needs") throw Support.Invalid("purpose", "الغرض غير مدعوم.");
        var consent = await accessibility.GrantConsentAsync(CurrentUserId, null, ct);
        if (b.NeedTypes is { Count: > 0 }) await MergeAccessibilityAsync(b.NeedTypes, null, ct);
        return CreatedEnvelope(consent);
    }

    /// <summary>[Disabled user] Withdraws the consent: withdrawn_at is recorded and need_types are erased at once; extra accommodations stay.</summary>
    [HttpDelete("consent")]
    [Authorize(Policy = "DisabledUser")]
    public async Task<ActionResult<ApiResponse<NeedsConsentDto>>> Withdraw(CancellationToken ct) =>
        Ok(Envelope(await accessibility.WithdrawConsentAsync(CurrentUserId, ct)));
}
