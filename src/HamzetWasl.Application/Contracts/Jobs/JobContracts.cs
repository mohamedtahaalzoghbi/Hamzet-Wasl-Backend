using HamzetWasl.Application.Contracts.Match;

namespace HamzetWasl.Application.Contracts.Jobs;

public sealed record CreateJobRequest(
    string Title, string Description, string EmploymentType, string WorkArrangement, string Location,
    string AccessibilityInformation, int[]? AccommodationIds, DateTime? ExpiresAt, int[]? SkillIds = null);

public sealed record ApplyRequest(string ApplicationText, string? VoluntarilySharedNeeds);
public sealed record ChangeApplicationStatusRequest(string Status);

public sealed record JobDto(
    Guid JobId, Guid OrganizationId, string OrganizationName, string Title, string Description, string EmploymentType,
    string WorkArrangement, string Location, string AccessibilityInformation, IReadOnlyList<string> Accommodations,
    string Status, DateTime PublishedAt, DateTime? ExpiresAt, int ApplicationsCount, bool Applied,
    IReadOnlyList<JobSkillDto> Skills, int ReactionsCount, int CommentsCount, int RepostsCount, string? MyReaction, bool Reposted,
    int? Score = null, IReadOnlyList<MatchReasonDto>? Reasons = null);

public sealed record ApplicationDto(
    Guid ApplicationId, Guid JobId, string JobTitle, Guid ApplicantId, string ApplicantName, string ApplicationText,
    string? VoluntarilySharedNeeds, string Status, DateTime SubmittedAt,
    [property: System.Text.Json.Serialization.JsonPropertyName("status_changes")] IReadOnlyList<ApplicationStatusChangeDto>? StatusChanges = null);

public sealed record ApplicationStatusChangeDto(string From, string To, DateTime At);

/// <summary>A skill the job asks for.</summary>
public sealed record JobSkillDto(int SkillId, string Name);

public sealed record JobReactRequest(string Type);
public sealed record CreateJobCommentRequest(string Body);
public sealed record JobRepostRequest(string? Comment);
public sealed record JobCommentDto(Guid CommentId, Guid AuthorId, string AuthorName, string Body, DateTime CreatedAt);

/// <summary>Partial update of a job. Only the fields that are sent change. Status published or closed.</summary>
public sealed record UpdateJobRequest(
    string? Title, string? Description, string? EmploymentType, string? WorkArrangement, string? Location,
    string? AccessibilityInformation, int[]? AccommodationIds, int[]? SkillIds, DateTime? ExpiresAt, string? Status);
