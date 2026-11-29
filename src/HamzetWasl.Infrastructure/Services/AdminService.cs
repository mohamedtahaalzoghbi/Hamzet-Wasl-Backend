using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Admin;
using HamzetWasl.Application.Interfaces;
using HamzetWasl.Domain.Constants;
using HamzetWasl.Domain.Entities;
using HamzetWasl.Infrastructure.Configuration;
using HamzetWasl.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HamzetWasl.Infrastructure.Services;

public sealed class AdminService : IAdminService
{
    private readonly HamzetWaslDbContext _db;
    private readonly IFileStorage _storage;
    private readonly StorageKeyProtector _protector;
    private readonly INotificationService _notifications;
    private readonly IClock _clock;
    private readonly StorageOptions _storageOptions;
    private readonly RetentionOptions _retention;
    private readonly IAccountErasureService _erasure;

    public AdminService(
        HamzetWaslDbContext db,
        IFileStorage storage,
        StorageKeyProtector protector,
        INotificationService notifications,
        IClock clock,
        IOptions<StorageOptions> storageOptions,
        IOptions<RetentionOptions> retention,
        IAccountErasureService erasure)
    {
        _erasure = erasure;
        _db = db;
        _storage = storage;
        _protector = protector;
        _notifications = notifications;
        _clock = clock;
        _storageOptions = storageOptions.Value;
        _retention = retention.Value;
    }

    public async Task<PagedResult<VolunteerReviewListItemDto>> GetVolunteerReviewsAsync(
        string? status, int page, int pageSize, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = _db.VerificationReviews.AsNoTracking()
            .Include(r => r.Volunteer).ThenInclude(v => v.User).ThenInclude(u => u.UserProfile)
            .Where(r => r.Status != VerificationReviewStatuses.Draft && r.Status != VerificationReviewStatuses.Cancelled);

        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where(r => r.Status == status);
        }

        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(r => r.InterviewAt ?? DateTime.MinValue)
            .ThenByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.ReviewId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(r => new VolunteerReviewListItemDto(
                r.ReviewId,
                r.VolunteerId,
                r.Volunteer.User.UserProfile != null ? r.Volunteer.User.UserProfile.DisplayName : null,
                r.Volunteer.User.Email,
                r.Status,
                r.InterviewAt,
                r.DecidedAt,
                null))
            .ToListAsync(ct);

        var quizzes = await QuizzesAsync(items.Select(i => i.VolunteerId).Distinct().ToList(), ct);
        items = items.Select(i => i with { Quiz = quizzes.GetValueOrDefault(i.VolunteerId) }).ToList();

        return new PagedResult<VolunteerReviewListItemDto>(items, page, pageSize, total);
    }

    private async Task<Dictionary<Guid, VolunteerQuizDto>> QuizzesAsync(List<Guid> volunteerIds, CancellationToken ct)
    {
        if (volunteerIds.Count == 0) return [];
        var attempts = await _db.TrainingAttempts.AsNoTracking()
            .Where(a => volunteerIds.Contains(a.VolunteerId) && a.Score != null)
            .Select(a => new { a.VolunteerId, a.Score, a.Result, a.CompletedAt })
            .ToListAsync(ct);
        return attempts.GroupBy(a => a.VolunteerId).ToDictionary(g => g.Key, g =>
        {
            var latest = g.OrderByDescending(a => a.CompletedAt ?? DateTime.MinValue).First();
            return new VolunteerQuizDto(latest.Score, latest.Result, latest.CompletedAt, g.Max(a => a.Score),
                g.Any(a => a.Result == TrainingResults.Passed), g.Count());
        });
    }

    public async Task<VolunteerReviewDetailDto> GetVolunteerReviewAsync(Guid reviewId, CancellationToken ct = default)
    {
        var review = await _db.VerificationReviews.AsNoTracking()
            .Include(r => r.Volunteer).ThenInclude(v => v.User).ThenInclude(u => u.UserProfile)
            .Include(r => r.Volunteer).ThenInclude(v => v.VolunteerSocialLinks)
            .Include(r => r.VerificationEvidences)
            .FirstOrDefaultAsync(r => r.ReviewId == reviewId, ct)
            ?? throw AppException.NotFound("طلب التحقق غير موجود.");

        var evidence = review.VerificationEvidences.Select(e =>
        {
            var key = _protector.Unprotect(e.EncryptedStorageKey);
            var signed = _storage.CreateSignedUrl(key, TimeSpan.FromMinutes(_storageOptions.SignedUrlMinutes));
            return new EvidenceDto(e.EvidenceId, e.EvidenceType, signed.Url, signed.ExpiresAt);
        }).ToList();

        return new VolunteerReviewDetailDto(
            review.ReviewId,
            review.VolunteerId,
            review.Volunteer.User.UserProfile?.DisplayName,
            review.Volunteer.User.Email,
            review.Volunteer.User.Phone,
            review.Volunteer.HelpMode,
            review.Volunteer.ServiceArea,
            review.Volunteer.SkillLevel,
            review.Volunteer.WeeklyHours,
            review.Status,
            review.InterviewAt,
            review.DecidedAt,
            evidence,
            review.Volunteer.VolunteerSocialLinks.OrderBy(l => l.Platform)
                .Select(l => new SocialLinkAdminDto(l.Platform, l.Url)).ToList(),
            (await QuizzesAsync([review.VolunteerId], ct)).GetValueOrDefault(review.VolunteerId));
    }

    public async Task DecideVolunteerReviewAsync(Guid reviewId, Guid reviewerId, DecisionRequest request, CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var newStatus = request.Approve ? VerificationReviewStatuses.Approved : VerificationReviewStatuses.Rejected;

        // Atomic decision: the conditional update lets exactly one of two concurrent
        // decisions win. Eligibility is unchanged (pending or interview_scheduled);
        // requiring the interview to have happened first is an open design question (Q24).
        // The decision, the profile update and the audit share one transaction, so a
        // failure in between can never leave a decided review with a stale profile.
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);

        var decided = await _db.VerificationReviews
            .Where(r => r.ReviewId == reviewId
                && (r.Status == VerificationReviewStatuses.Pending
                    || r.Status == VerificationReviewStatuses.InterviewScheduled))
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.ReviewerId, reviewerId)
                .SetProperty(r => r.DecidedAt, now)
                .SetProperty(r => r.Status, newStatus), ct);

        if (decided == 0)
        {
            var exists = await _db.VerificationReviews.AsNoTracking().AnyAsync(r => r.ReviewId == reviewId, ct);
            if (!exists)
            {
                throw AppException.NotFound("طلب التحقق غير موجود.");
            }

            throw new AppException(422, ErrorCodes.InvalidState, "تم اتخاذ قرار بشأن هذا الطلب بالفعل.");
        }

        var review = await _db.VerificationReviews.AsNoTracking()
            .FirstAsync(r => r.ReviewId == reviewId, ct);

        var volunteer = await _db.VolunteerProfiles.FirstAsync(v => v.UserId == review.VolunteerId, ct);
        volunteer.VerificationStatus = request.Approve ? VerificationStatuses.Approved : VerificationStatuses.Rejected;

        var evidence = await _db.VerificationEvidences.Where(e => e.ReviewId == reviewId).ToListAsync(ct);
        foreach (var item in evidence)
        {
            item.RetentionUntil = now.AddDays(_retention.VerificationEvidenceDays);
        }

        AddAudit(reviewerId, request.Approve ? AdminActions.ApproveVolunteer : AdminActions.RejectVolunteer,
            "verification_review", reviewId, AuditOutcomes.Success, now);

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await _notifications.NotifyAsync(
            review.VolunteerId,
            request.Approve ? NotificationTypes.VerificationApproved : NotificationTypes.VerificationRejected,
            request.Approve ? "تم اعتماد حسابك كمتطوع." : "تم رفض طلب التحقق. يمكنك إعادة التقديم.",
            "verification_review",
            reviewId,
            ct);
    }

    public async Task<PagedResult<AdminUserListItemDto>> GetUsersAsync(
        string? role, string? status, string? search, int page, int pageSize, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = _db.UserAccounts.AsNoTracking().Include(a => a.Role).Include(a => a.UserProfile).AsQueryable();
        if (!string.IsNullOrWhiteSpace(role))
        {
            query = query.Where(a => a.Role.RoleName == role);
        }
        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where(a => a.AccountStatus == status);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(a => a.Email.ToLower().Contains(term)
                || (a.UserProfile != null && a.UserProfile.DisplayName.ToLower().Contains(term)));
        }

        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(a => a.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(a => new AdminUserListItemDto(
                a.UserId,
                a.Role.RoleName,
                a.Email,
                a.UserProfile != null ? a.UserProfile.DisplayName : null,
                a.AccountStatus,
                a.EmailVerified,
                a.CreatedAt))
            .ToListAsync(ct);

        return new PagedResult<AdminUserListItemDto>(items, page, pageSize, total);
    }

    public async Task<PagedResult<OrganizationReviewListItemDto>> GetOrganizationReviewsAsync(
        string? status, int page, int pageSize, string? type = null, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = _db.OrganizationReviews.AsNoTracking().Include(r => r.Organization).AsQueryable();
        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where(r => r.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(type))
        {
            if (type is not ("company" or "association" or "shop"))
            {
                throw AppException.Validation(new Dictionary<string, string[]> { ["type"] = ["النوع لازم يكون company أو association أو shop."] });
            }

            query = query.Where(r => r.Organization.OrganizationType == type);
        }

        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(r => r.RequestedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(r => new OrganizationReviewListItemDto(
                r.ReviewId,
                r.OrganizationId,
                r.Organization.OwnerUserId,
                r.Organization.Name,
                r.Organization.OrganizationType,
                r.Organization.ApprovalStatus,
                r.Status,
                r.RequestedAt,
                r.DecidedAt))
            .ToListAsync(ct);

        return new PagedResult<OrganizationReviewListItemDto>(items, page, pageSize, total);
    }

    public async Task<OrganizationReviewDetailDto> GetOrganizationReviewAsync(Guid reviewId, CancellationToken ct = default)
    {
        var review = await _db.OrganizationReviews.AsNoTracking()
            .Include(r => r.Organization).ThenInclude(o => o.OrganizationDocuments)
            .FirstOrDefaultAsync(r => r.ReviewId == reviewId, ct)
            ?? throw AppException.NotFound("طلب المؤسسة غير موجود.");

        var documents = review.Organization.OrganizationDocuments.Select(d =>
        {
            var signed = _storage.CreateSignedUrl(d.StorageKey, TimeSpan.FromMinutes(_storageOptions.SignedUrlMinutes));
            return new OrganizationDocumentAdminDto(d.DocumentType, signed.Url, signed.ExpiresAt, d.UploadedAt);
        }).ToList();

        var org = review.Organization;
        return new OrganizationReviewDetailDto(
            review.ReviewId, org.OrganizationId, org.OwnerUserId, org.Name, org.OrganizationType, org.Field, org.Description,
            org.Governorate, org.City, org.Website, org.ContactInformation, org.ApprovalStatus, review.Status,
            review.RequestedAt, review.DecidedAt, review.DecisionNotes, documents);
    }

    public async Task DecideOrganizationReviewAsync(Guid reviewId, Guid reviewerId, DecisionRequest request, CancellationToken ct = default)
    {
        if (!request.Approve && string.IsNullOrWhiteSpace(request.Notes))
        {
            throw AppException.Validation(new Dictionary<string, string[]>
            {
                ["notes"] = ["اذكر سبب الرفض في الملاحظات."]
            });
        }

        var now = _clock.UtcNow;
        var notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        var newStatus = request.Approve ? OrganizationReviewStatuses.Approved : OrganizationReviewStatuses.Rejected;

        // Atomic decision: the conditional update lets exactly one of two concurrent
        // decisions win; the loser gets a clear already-decided error. The decision,
        // the organization/owner updates and the audit share one transaction, so a
        // failure in between can never leave a decided review with a stale organization.
        await using var transaction = await _db.Database.BeginTransactionAsync(ct);

        var decided = await _db.OrganizationReviews
            .Where(r => r.ReviewId == reviewId && r.Status == OrganizationReviewStatuses.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.ReviewerId, reviewerId)
                .SetProperty(r => r.DecidedAt, now)
                .SetProperty(r => r.DecisionNotes, notes)
                .SetProperty(r => r.Status, newStatus), ct);

        if (decided == 0)
        {
            var exists = await _db.OrganizationReviews.AsNoTracking().AnyAsync(r => r.ReviewId == reviewId, ct);
            if (!exists)
            {
                throw AppException.NotFound("طلب المؤسسة غير موجود.");
            }

            throw new AppException(422, ErrorCodes.InvalidState, "تم اتخاذ قرار بشأن هذا الطلب بالفعل.");
        }

        var review = await _db.OrganizationReviews.AsNoTracking()
            .Include(r => r.Organization)
            .FirstAsync(r => r.ReviewId == reviewId, ct);

        var organization = await _db.Organizations.FirstAsync(o => o.OrganizationId == review.OrganizationId, ct);
        organization.ApprovalStatus = request.Approve
            ? OrganizationApprovalStatuses.Approved
            : OrganizationApprovalStatuses.Rejected;

        var owner = await _db.UserAccounts.FirstAsync(a => a.UserId == review.Organization.OwnerUserId, ct);
        if (request.Approve)
        {
            owner.AccountStatus = AccountStatuses.Active;
        }

        AddAudit(reviewerId, request.Approve ? AdminActions.ApproveOrganization : AdminActions.RejectOrganization,
            "organization_review", reviewId, AuditOutcomes.Success, now);

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await _notifications.NotifyAsync(
            review.Organization.OwnerUserId,
            request.Approve ? NotificationTypes.OrganizationApproved : NotificationTypes.OrganizationRejected,
            request.Approve ? "تم اعتماد مؤسستك. يمكنك الآن نشر الفرص والخدمات." : "تم رفض طلب المؤسسة. راجع الملاحظات وأعد التقديم.",
            "organization_review",
            reviewId,
            ct);
    }

    public async Task<IReadOnlyList<InterviewSlotAdminDto>> GetInterviewSlotsAsync(CancellationToken ct = default)
    {
        return await _db.InterviewSlots.AsNoTracking().OrderBy(s => s.StartsAt)
            .Select(s => new InterviewSlotAdminDto(s.InterviewSlotId, s.ReviewerId, s.StartsAt, s.DurationMinutes, s.Status))
            .ToListAsync(ct);
    }

    public async Task<InterviewSlotAdminDto> CreateInterviewSlotAsync(Guid reviewerId, CreateInterviewSlotRequest request, CancellationToken ct = default)
    {
        var startsAt = request.StartsAt.Kind == DateTimeKind.Utc
            ? request.StartsAt
            : request.StartsAt.ToUniversalTime();

        if (startsAt <= _clock.UtcNow)
        {
            throw AppException.Validation(new Dictionary<string, string[]> { ["startsAt"] = ["وقت الموعد يجب أن يكون في المستقبل."] });
        }

        if (await _db.InterviewSlots.AnyAsync(s => s.ReviewerId == reviewerId && s.StartsAt == startsAt, ct))
        {
            throw AppException.Conflict(ErrorCodes.Conflict, "يوجد موعد بنفس الوقت.");
        }

        var slot = new InterviewSlot
        {
            InterviewSlotId = Guid.NewGuid(),
            ReviewerId = reviewerId,
            StartsAt = startsAt,
            DurationMinutes = request.DurationMinutes,
            Status = InterviewSlotStatuses.Available
        };
        _db.InterviewSlots.Add(slot);
        AddAudit(reviewerId, AdminActions.CreateInterviewSlot, "interview_slot", slot.InterviewSlotId,
            AuditOutcomes.Success, _clock.UtcNow);
        await _db.SaveChangesAsync(ct);

        return new InterviewSlotAdminDto(slot.InterviewSlotId, slot.ReviewerId, slot.StartsAt, slot.DurationMinutes, slot.Status);
    }

    public async Task DeleteInterviewSlotAsync(Guid reviewerId, Guid slotId, CancellationToken ct = default)
    {
        var slot = await _db.InterviewSlots.FirstOrDefaultAsync(s => s.InterviewSlotId == slotId, ct)
                   ?? throw AppException.NotFound("الموعد غير موجود.");

        if (slot.Status == InterviewSlotStatuses.Booked ||
            await _db.VerificationReviews.AnyAsync(r => r.InterviewSlotId == slotId, ct))
        {
            throw new AppException(422, ErrorCodes.InvalidState, "لا يمكن حذف موعد محجوز.");
        }

        _db.InterviewSlots.Remove(slot);
        AddAudit(reviewerId, AdminActions.DeleteInterviewSlot, "interview_slot", slotId,
            AuditOutcomes.Success, _clock.UtcNow);
        await _db.SaveChangesAsync(ct);
    }

    public async Task SetUserSuspensionAsync(Guid adminId, Guid userId, SuspendUserRequest request, CancellationToken ct = default)
    {
        if (adminId == userId) throw AppException.Business(ErrorCodes.SelfActionNotAllowed);

        var account = await _db.UserAccounts.FirstOrDefaultAsync(a => a.UserId == userId, ct)
                      ?? throw AppException.NotFound("المستخدم غير موجود.");

        // A ban is permanent and a deleted account is gone: neither can be suspended or reactivated.
        if (account.AccountStatus is AccountStatuses.Banned or AccountStatuses.Deleted)
        {
            throw new AppException(422, ErrorCodes.InvalidState, "لا يمكن تغيير حالة حساب محظور أو محذوف.");
        }

        var now = _clock.UtcNow;
        if (request.Suspend)
        {
            account.AccountStatus = AccountStatuses.Suspended;
        }
        else
        {
            var organization = await _db.Organizations
                .FirstOrDefaultAsync(o => o.OwnerUserId == userId, ct);
            account.AccountStatus = organization is not null &&
                                    organization.ApprovalStatus != OrganizationApprovalStatuses.Approved
                ? AccountStatuses.PendingApproval
                : AccountStatuses.Active;
        }

        if (request.Suspend)
        {
            await _db.UserTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync(ct);
        }

        AddAudit(adminId, request.Suspend ? AdminActions.SuspendUser : AdminActions.ReactivateUser,
            "user_account", userId, AuditOutcomes.Success, now);
        await _db.SaveChangesAsync(ct);

        await _notifications.NotifyAsync(
            userId,
            request.Suspend ? NotificationTypes.AccountSuspended : NotificationTypes.AccountReactivated,
            request.Suspend
                ? "تم إيقاف حسابك. تواصل مع الدعم إن كنت ترى أن هذا خطأ."
                : "تمت إعادة تفعيل حسابك.",
            "user_account",
            userId,
            ct);
    }

    public async Task BanUserAsync(Guid adminId, Guid userId, BanUserRequest request, CancellationToken ct = default)
    {
        if (adminId == userId) throw AppException.Business(ErrorCodes.SelfActionNotAllowed);

        var account = await _db.UserAccounts.Include(a => a.Role).FirstOrDefaultAsync(a => a.UserId == userId, ct)
                      ?? throw AppException.NotFound("المستخدم غير موجود.");
        if (account.Role.RoleName == RoleNames.Admin) throw AppException.Forbidden();
        if (account.AccountStatus == AccountStatuses.Deleted)
        {
            throw new AppException(422, ErrorCodes.InvalidState, "الحساب محذوف بالفعل.");
        }

        if (account.AccountStatus == AccountStatuses.Banned) throw AppException.Conflict(message: "الحساب محظور بالفعل.");

        account.AccountStatus = AccountStatuses.Banned;
        await _db.UserTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync(ct);
        AddAudit(adminId, AdminActions.BanUser, "user_account", userId, AuditOutcomes.Success, _clock.UtcNow);
        await _db.SaveChangesAsync(ct);
    }

    public async Task DeleteUserAsync(Guid adminId, Guid userId, CancellationToken ct = default)
    {
        if (adminId == userId) throw AppException.Business(ErrorCodes.SelfActionNotAllowed);

        var now = _clock.UtcNow;
        await _erasure.EraseAsync(userId,
            () => AddAudit(adminId, AdminActions.DeleteUser, "user_account", userId, AuditOutcomes.Success, now), ct);
    }

    public async Task<PagedResult<DeletionRequestDto>> GetDeletionRequestsAsync(
        string? status, int page, int pageSize, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = _db.DeletionRequests.AsNoTracking().Include(r => r.User).AsQueryable();
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(r => r.Status == status);

        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(r => r.RequestedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(r => new DeletionRequestDto(r.DeletionRequestId, r.UserId, r.User.Email, r.Status, r.RequestedAt, r.ResolvedAt))
            .ToListAsync(ct);

        return new PagedResult<DeletionRequestDto>(items, page, pageSize, total);
    }

    public async Task ResolveDeletionRequestAsync(Guid adminId, Guid deletionRequestId, ResolveDeletionRequestRequest request, CancellationToken ct = default)
    {
        var deletion = await _db.DeletionRequests.FirstOrDefaultAsync(r => r.DeletionRequestId == deletionRequestId, ct)
                       ?? throw AppException.NotFound("طلب الحذف غير موجود.");

        if (deletion.Status != DeletionRequestStatuses.Pending)
        {
            throw new AppException(422, ErrorCodes.InvalidState, "تمت معالجة طلب الحذف بالفعل.");
        }

        var now = _clock.UtcNow;
        if (request.Approve)
        {
            // The erasure runs in one transaction together with the request status and the audit row.
            await _erasure.EraseAsync(deletion.UserId, () =>
            {
                deletion.Status = DeletionRequestStatuses.Completed;
                deletion.ResolvedAt = now;
                AddAudit(adminId, AdminActions.ResolveDeletionRequest, "deletion_request", deletionRequestId,
                    AuditOutcomes.Success, now);
                AddAudit(adminId, AdminActions.DeleteUser, "user_account", deletion.UserId,
                    AuditOutcomes.Success, now);
            }, ct);
        }
        else
        {
            deletion.Status = DeletionRequestStatuses.Rejected;
            deletion.ResolvedAt = now;
            AddAudit(adminId, AdminActions.ResolveDeletionRequest, "deletion_request", deletionRequestId,
                AuditOutcomes.Success, now);
            await _db.SaveChangesAsync(ct);
        }
    }

    public async Task<PagedResult<SafetyReportListItemDto>> GetSafetyReportsAsync(
        string? status, int page, int pageSize, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = _db.SafetyReports.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (status is not (SafetyReportStatuses.Open or SafetyReportStatuses.Resolved or SafetyReportStatuses.Dismissed))
            {
                throw AppException.Validation(new Dictionary<string, string[]> { ["status"] = ["الحالة لازم تكون open أو resolved أو dismissed."] });
            }

            query = query.Where(r => r.Status == status);
        }

        var total = await query.CountAsync(ct);
        // Open reports first (oldest first so nothing waits forever), then the closed ones, newest first.
        var rows = await query
            .OrderBy(r => r.Status == SafetyReportStatuses.Open ? 0 : 1)
            .ThenBy(r => r.Status == SafetyReportStatuses.Open ? r.CreatedAt : DateTime.MaxValue)
            .ThenByDescending(r => r.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);

        var names = await NamesAsync(rows.SelectMany(r => new[] { r.ReporterId, r.ReportedUserId }).Distinct().ToList(), ct);
        var items = rows.Select(r => new SafetyReportListItemDto(
            r.ReportId, r.ReporterId, names.GetValueOrDefault(r.ReporterId, "مستخدم"),
            r.ReportedUserId, names.GetValueOrDefault(r.ReportedUserId, "مستخدم"),
            r.RequestId, r.Status, r.CreatedAt, r.ResolvedAt)).ToList();
        return new PagedResult<SafetyReportListItemDto>(items, page, pageSize, total);
    }

    public async Task<SafetyReportDetailDto> GetSafetyReportAsync(Guid reportId, CancellationToken ct = default)
    {
        var r = await _db.SafetyReports.AsNoTracking().Include(x => x.Request).FirstOrDefaultAsync(x => x.ReportId == reportId, ct)
                ?? throw AppException.NotFound("البلاغ غير موجود.");
        var names = await NamesAsync([r.ReporterId, r.ReportedUserId], ct);
        return new SafetyReportDetailDto(
            r.ReportId, r.ReporterId, names.GetValueOrDefault(r.ReporterId, "مستخدم"),
            r.ReportedUserId, names.GetValueOrDefault(r.ReportedUserId, "مستخدم"),
            r.RequestId, r.Request?.Category, r.Request?.HelpMode, r.Request?.Status,
            r.Description, r.Status, r.Resolution, r.ReviewerId, r.CreatedAt, r.ResolvedAt);
    }

    public async Task ResolveSafetyReportAsync(Guid reportId, Guid adminId, ResolveSafetyReportRequest request, CancellationToken ct = default)
    {
        if (request.Status is not (SafetyReportStatuses.Resolved or SafetyReportStatuses.Dismissed))
        {
            throw AppException.Validation(new Dictionary<string, string[]> { ["status"] = ["الحالة لازم تكون resolved أو dismissed."] });
        }

        var resolution = string.IsNullOrWhiteSpace(request.Resolution) ? null : request.Resolution.Trim();
        if (resolution is { Length: > 2000 })
        {
            throw AppException.Validation(new Dictionary<string, string[]> { ["resolution"] = ["نص القرار طويل جدًا (حتى 2000 حرف)."] });
        }

        if (request.Status == SafetyReportStatuses.Resolved && resolution is null)
        {
            throw AppException.Validation(new Dictionary<string, string[]> { ["resolution"] = ["اكتب القرار اللي اتاخد في البلاغ."] });
        }

        var report = await _db.SafetyReports.FirstOrDefaultAsync(r => r.ReportId == reportId, ct)
                     ?? throw AppException.NotFound("البلاغ غير موجود.");
        if (report.Status != SafetyReportStatuses.Open)
        {
            throw AppException.Conflict(message: "البلاغ اتقفل قبل كده.");
        }

        var now = _clock.UtcNow;
        report.Status = request.Status;
        report.Resolution = resolution;
        report.ReviewerId = adminId;
        report.ResolvedAt = now;
        AddAudit(adminId, AdminActions.ResolveSafetyReport, "safety_report", reportId, AuditOutcomes.Success, now);
        await _db.SaveChangesAsync(ct);

        await _notifications.NotifyAsync(
            report.ReporterId, NotificationTypes.SafetyReportResolved,
            "الإدارة راجعت بلاغك وقفلته. شكرًا إنك بلّغت.",
            report.RequestId is null ? "safety_report" : "help_request", report.RequestId ?? report.ReportId, ct);

        if (request.SuspendUser)
        {
            await SetUserSuspensionAsync(adminId, report.ReportedUserId,
                new SuspendUserRequest { Suspend = true, Reason = resolution }, ct);
        }
    }

    private async Task<Dictionary<Guid, string>> NamesAsync(List<Guid> ids, CancellationToken ct) =>
        await _db.UserProfiles.AsNoTracking().Where(p => ids.Contains(p.UserId)).ToDictionaryAsync(p => p.UserId, p => p.DisplayName, ct);

    public async Task<PagedResult<AdminAuditDto>> GetAuditAsync(int page, int pageSize, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = _db.AdminAudits.AsNoTracking();
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(a => a.OccurredAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(a => new AdminAuditDto(a.AuditId, a.ActorUserId, a.Action, a.TargetType, a.TargetId, a.Outcome, a.OccurredAt))
            .ToListAsync(ct);
        return new PagedResult<AdminAuditDto>(items, page, pageSize, total);
    }

    private void AddAudit(Guid actorId, string action, string targetType, Guid targetId, string outcome, DateTime now)
    {
        _db.AdminAudits.Add(new AdminAudit
        {
            AuditId = Guid.NewGuid(),
            ActorUserId = actorId,
            Action = action,
            TargetType = targetType,
            TargetId = targetId,
            Outcome = outcome,
            OccurredAt = now
        });
    }
}
