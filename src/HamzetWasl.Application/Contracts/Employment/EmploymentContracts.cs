namespace HamzetWasl.Application.Contracts.Employment;

/// <summary>
/// Saves the job preferences of a person with a disability. Omitted (null) fields are cleared,
/// except SkillIds: when it is null the saved skills stay as they are. The preferences are stored
/// only while the needs consent is active.
/// </summary>
public sealed record UpsertEmploymentPreferenceRequest(
    string? WorkArrangement, string? EmploymentType, string? ShiftType,
    int[]? AccommodationIds, string? ExtraAccommodations, int[]? SkillIds);

public sealed record PreferenceAccommodationDto(int AccommodationId, string Name);
public sealed record PreferenceSkillDto(int SkillId, string Name);

public sealed record EmploymentPreferenceDto(
    bool ConsentGranted, bool HasPreferences,
    string? WorkArrangement, string? EmploymentType, string? ShiftType,
    IReadOnlyList<PreferenceAccommodationDto> Accommodations, string? ExtraAccommodations,
    IReadOnlyList<PreferenceSkillDto> Skills, DateTime? UpdatedAt);
