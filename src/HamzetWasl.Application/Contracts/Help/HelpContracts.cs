namespace HamzetWasl.Application.Contracts.Help;

public sealed record CreateHelpRequestRequest(
    string HelpMode,
    string Category,
    string? Description,
    string ApproximateArea,
    string? Urgency,
    DateTime? ScheduledAt,
    int? SkillId = null);

public sealed record CreateHelpOfferRequest(string? Message);

public sealed record AcceptHelpOfferRequest(Guid OfferId);

public sealed record SendHelpMessageRequest(string Text);

public sealed record HelpFeedbackRequest(int Rating, string? Comment);

public sealed record HelpSafetyReportRequest(string Description);

public sealed record HelpOfferDto(
    Guid OfferId,
    Guid VolunteerId,
    string VolunteerName,
    string? Message,
    string Status,
    double? AverageRating,
    int RatingsCount,
    DateTime CreatedAt);

public sealed record HelpRequestDto(
    Guid RequestId,
    Guid RequesterId,
    string RequesterName,
    string HelpMode,
    string Category,
    string? Description,
    string ApproximateArea,
    string Urgency,
    DateTime? ScheduledAt,
    string Status,
    int OffersCount,
    Guid? AcceptedOfferId,
    DateTime CreatedAt,
    DateTime? CompletedAt,
    bool HasOffered,
    int? SkillId = null);

/// <summary>Filters of the open-requests list. MatchMyProfile keeps only requests in the volunteer's area and skills.</summary>
public sealed record OpenHelpFilter(string? Mode = null, string? Area = null, int? SkillId = null, bool MatchMyProfile = false);

public sealed record HelpRequestDetailDto(
    HelpRequestDto Request,
    IReadOnlyList<HelpOfferDto> Offers,
    Guid? AssignedVolunteerId,
    string? AssignedVolunteerName,
    bool ChatOpen,
    string? AssignmentStatus = null,
    Guid? AwaitingOfferId = null);

public sealed record HelpMessageDto(Guid MessageId, Guid SenderId, string SenderName, string Text, DateTime SentAt);

/// <summary>A safety report about a user. The help request is optional.</summary>
public sealed record CreateSafetyReportRequest(Guid ReportedUserId, Guid? RequestId, string Description);

/// <summary>A safety report the caller filed, with its review status.</summary>
public sealed record MySafetyReportDto(
    Guid ReportId, Guid ReportedUserId, string ReportedUserName, Guid? RequestId, string Description,
    string Status, string? Resolution, DateTime CreatedAt, DateTime? ResolvedAt);
