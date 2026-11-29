using System.Text.Json;

namespace HamzetWasl.Application.Contracts.Profile;

public sealed class UpdateProfileRequest
{
    public string DisplayName { get; set; } = string.Empty;
    public string? Bio { get; set; }
    public string? City { get; set; }
    public string Visibility { get; set; } = "public";
}

public sealed record ProfileResponse(
    Guid UserId,
    string DisplayName,
    string? Bio,
    string? City,
    string? AvatarUrl,
    string Visibility);

/// <summary>Answer of the avatar upload: the public URL of the stored image.</summary>
public sealed record AvatarResponse(string AvatarUrl);

public sealed class SetInterestsRequest
{
    public IReadOnlyList<int> InterestIds { get; set; } = Array.Empty<int>();
}

public sealed class SetSkillsRequest
{
    public IReadOnlyList<int> SkillIds { get; set; } = Array.Empty<int>();
}

public sealed class UpsertAccessibilityRequest
{
    /// <summary>الفئة الأساسية التي تُخزَّن في <c>ACCESSIBILITY_PROFILE.need_type_id</c>.</summary>
    public string NeedType { get; set; } = string.Empty;

    /// <summary>
    /// الفئات المطلوبة (1 إلى 3). العنصر الأول يجب أن يطابق <see cref="NeedType"/>؛
    /// عند تركه <c>null</c> يُعتبر الطلب فئة واحدة (توافق مع العملاء القدامى).
    /// </summary>
    public IReadOnlyList<string>? NeedTypes { get; set; }

    public string Theme { get; set; } = "system";
    public decimal FontScale { get; set; } = 1.0m;
    public bool ReducedMotion { get; set; }
    public string InteractionMode { get; set; } = "touch";
    public string NotificationMode { get; set; } = "in_app";
    public JsonElement? ManualOverrides { get; set; }
}

public sealed record AccessibilityPresetDto(
    string Theme,
    decimal FontScale,
    bool ReducedMotion,
    string InteractionMode,
    string NotificationMode,
    bool HighContrast,
    string TextDirection,
    string? NeedType,
    IReadOnlyList<string> NeedTypes);

public sealed record AccessibilityResponse(
    Guid UserId,
    string NeedType,
    IReadOnlyList<string> NeedTypes,
    string Theme,
    decimal FontScale,
    bool ReducedMotion,
    string InteractionMode,
    string NotificationMode,
    JsonElement? ManualOverrides,
    DateTime UpdatedAt,
    AccessibilityPresetDto EffectivePreset)

{
    /// <summary>Same as NeedTypes, under the name used by the endpoint report.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("need_types")] public IReadOnlyList<string> NeedTypesAlias => NeedTypes;
    /// <summary>Same as FontScale (1.0 to 2.0), under the name used by the endpoint report.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("fontSize")] public decimal FontSize => FontScale;
    [System.Text.Json.Serialization.JsonPropertyName("highContrast")] public bool HighContrast => Theme == "high_contrast";
    [System.Text.Json.Serialization.JsonPropertyName("largeTargets")] public bool LargeTargets =>
        ManualOverrides is { ValueKind: System.Text.Json.JsonValueKind.Object } o && o.TryGetProperty("largeTargets", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.True;
    [System.Text.Json.Serialization.JsonPropertyName("screenReader")] public bool ScreenReader => InteractionMode == "screen_reader";
    [System.Text.Json.Serialization.JsonPropertyName("manual_overrides")] public System.Text.Json.JsonElement? ManualOverridesAlias => ManualOverrides;
}

/// <summary>
/// The account-deletion request that was just created. It stays <c>pending</c> until an
/// admin resolves it; the account remains usable in the meantime.
/// </summary>
public sealed record DeletionRequestResponse(
    Guid DeletionRequestId,
    string Status,
    DateTime RequestedAt);

/// <summary>
/// Confirms the deletion of the caller's own account. <c>Password</c> is required for accounts
/// that have a password; accounts created with Google sign-in have none and may omit it.
/// </summary>
public sealed class DeleteOwnAccountRequest
{
    public string? Password { get; set; }
}

/// <summary>Grants the needs consent. PolicyVersion defaults to the current one ("1.0").</summary>
public sealed record GrantNeedsConsentRequest(string? PolicyVersion);

/// <summary>
/// State of the consent to store a person's accessibility needs. HasStoredNeeds is true while an
/// accessibility profile or employment preferences are stored.
/// </summary>
public sealed record NeedsConsentDto(bool Granted, string? PolicyVersion, DateTime? GrantedAt, DateTime? WithdrawnAt, bool HasStoredNeeds);
