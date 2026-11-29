namespace HamzetWasl.Application.Contracts.Admin;

public sealed record VolunteerReviewListItemDto(
    Guid ReviewId,
    Guid VolunteerId,
    string? VolunteerName,
    string Email,
    string Status,
    DateTime? InterviewAt,
    DateTime? DecidedAt,
    VolunteerQuizDto? Quiz = null);

/// <summary>
/// The volunteer's awareness-quiz result for the review screen: the latest attempt, the best score and whether
/// any attempt passed (70 or more). Null on a review whose volunteer never submitted a score.
/// </summary>
public sealed record VolunteerQuizDto(
    decimal? LatestScore,
    string? LatestResult,
    DateTime? LatestCompletedAt,
    decimal? BestScore,
    bool Passed,
    int AttemptsCount);

public sealed record EvidenceDto(
    Guid EvidenceId,
    string EvidenceType,
    string ShortLivedUrl,
    DateTime ExpiresAt);

public sealed record VolunteerReviewDetailDto(
    Guid ReviewId,
    Guid VolunteerId,
    string? VolunteerName,
    string Email,
    string? Phone,
    string HelpMode,
    string ServiceArea,
    string SkillLevel,
    int WeeklyHours,
    string Status,
    DateTime? InterviewAt,
    DateTime? DecidedAt,
    IReadOnlyList<EvidenceDto> Evidence,
    IReadOnlyList<SocialLinkAdminDto> SocialLinks,
    VolunteerQuizDto? Quiz = null);

public sealed record SocialLinkAdminDto(string Platform, string Url);

public sealed class DecisionRequest
{
    public bool Approve { get; set; }
    public string? Notes { get; set; }
}

public sealed record OrganizationReviewListItemDto(
    Guid ReviewId,
    Guid OrganizationId,
    Guid OwnerUserId,
    string OrganizationName,
    string OrganizationType,
    string ApprovalStatus,
    string Status,
    DateTime RequestedAt,
    DateTime? DecidedAt);

public sealed record OrganizationDocumentAdminDto(
    string DocumentType,
    string ShortLivedUrl,
    DateTime ExpiresAt,
    DateTime UploadedAt);

public sealed record OrganizationReviewDetailDto(
    Guid ReviewId,
    Guid OrganizationId,
    Guid OwnerUserId,
    string OrganizationName,
    string OrganizationType,
    string? Field,
    string? Description,
    string? Governorate,
    string? City,
    string? Website,
    string? ContactInformation,
    string ApprovalStatus,
    string Status,
    DateTime RequestedAt,
    DateTime? DecidedAt,
    string? DecisionNotes,
    IReadOnlyList<OrganizationDocumentAdminDto> Documents);

public sealed class CreateInterviewSlotRequest
{
    public DateTime StartsAt { get; set; }
    public int DurationMinutes { get; set; } = 30;
}

public sealed record InterviewSlotAdminDto(
    Guid InterviewSlotId,
    Guid ReviewerId,
    DateTime StartsAt,
    int DurationMinutes,
    string Status);

public sealed class SuspendUserRequest
{
    public bool Suspend { get; set; }
    public string? Reason { get; set; }
}

public sealed class BanUserRequest
{
    public string? Reason { get; set; }
}

public sealed record DeletionRequestDto(
    Guid DeletionRequestId,
    Guid UserId,
    string Email,
    string Status,
    DateTime RequestedAt,
    DateTime? ResolvedAt);

public sealed class ResolveDeletionRequestRequest
{
    public bool Approve { get; set; }
    public string? Notes { get; set; }
}

public sealed record AdminAuditDto(
    Guid AuditId,
    Guid ActorUserId,
    string Action,
    string TargetType,
    Guid TargetId,
    string Outcome,
    DateTime OccurredAt);

public sealed record AdminUserListItemDto(
    Guid UserId,
    string Role,
    string Email,
    string? DisplayName,
    string AccountStatus,
    bool EmailVerified,
    DateTime CreatedAt);

public sealed record SafetyReportListItemDto(
    Guid ReportId,
    Guid ReporterId,
    string ReporterName,
    Guid ReportedUserId,
    string ReportedUserName,
    Guid? RequestId,
    string Status,
    DateTime CreatedAt,
    DateTime? ResolvedAt);

public sealed record SafetyReportDetailDto(
    Guid ReportId,
    Guid ReporterId,
    string ReporterName,
    Guid ReportedUserId,
    string ReportedUserName,
    Guid? RequestId,
    string? RequestCategory,
    string? RequestHelpMode,
    string? RequestStatus,
    string Description,
    string Status,
    string? Resolution,
    Guid? ReviewerId,
    DateTime CreatedAt,
    DateTime? ResolvedAt);

/// <summary>Closes a safety report. Status is resolved (action taken) or dismissed (no action needed).</summary>
public sealed class ResolveSafetyReportRequest
{
    public string Status { get; set; } = "";
    public string? Resolution { get; set; }

    /// <summary>When true the reported account is suspended at once (same effect as PUT /admin/users/{id}/suspension) and the audit log records it.</summary>
    public bool SuspendUser { get; set; }
}
