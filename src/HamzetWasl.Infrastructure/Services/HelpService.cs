using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Help;
using HamzetWasl.Application.Contracts.Match;
using HamzetWasl.Application.Interfaces;
using HamzetWasl.Domain.Constants;
using HamzetWasl.Domain.Entities;
using HamzetWasl.Domain.Rules;
using HamzetWasl.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HamzetWasl.Infrastructure.Services;

public sealed class HelpService(HamzetWaslDbContext db, INotificationService notifications, IClock clock) : IHelpService
{
    private static readonly string[] Modes = ["online", "field"];
    private static readonly string[] Urgencies = ["normal", "urgent"];

    private static AppException Invalid(string field, string message) =>
        AppException.Validation(new Dictionary<string, string[]> { [field] = [message] });

    public async Task<HelpRequestDto> CreateRequestAsync(Guid userId, CreateHelpRequestRequest r, CancellationToken ct = default)
    {
        if (!Modes.Contains(r.HelpMode)) throw Invalid("helpMode", "نوع المساعدة غير صحيح (online أو field).");
        var category = HelpCategoryMapper.Map(r.Category) ?? throw Invalid("category", "تصنيف المساعدة مطلوب.");
        if (r.Category.Trim().Length > 200) throw Invalid("category", "تصنيف المساعدة طويل جدًا.");
        var description = r.Description?.Trim();
        if (!HelpCategoryMapper.IsExact(r.Category))
        {
            // A free-text category is mapped to one of the four stored values; keep the original words in the description.
            var original = r.Category.Trim();
            var combined = string.IsNullOrEmpty(description) ? $"[{original}]" : $"[{original}] {description}";
            if (combined.Length <= 2000) description = combined;
        }
        var urgency = string.IsNullOrWhiteSpace(r.Urgency) ? "normal" : r.Urgency!;
        if (!Urgencies.Contains(urgency)) throw Invalid("urgency", "درجة الاستعجال غير صحيحة.");
        if (string.IsNullOrWhiteSpace(r.ApproximateArea) || r.ApproximateArea.Length > 200) throw Invalid("approximateArea", "المنطقة التقريبية مطلوبة (حتى 200 حرف).");
        if (description is { Length: > 2000 }) throw Invalid("description", "الوصف طويل جدًا.");
        if (r.SkillId is { } sk && !await db.Skills.AnyAsync(x => x.SkillId == sk, ct)) throw Invalid("skillId", "المهارة غير موجودة.");
        var open = await db.HelpRequests.CountAsync(x => x.RequesterId == userId && (x.Status == "open" || x.Status == "accepted" || x.Status == "in_progress"), ct);
        if (open >= 5) throw AppException.Business("HELP_TOO_MANY_OPEN", "عندك 5 طلبات مفتوحة بالفعل. أنهِ أو ألغِ طلبًا قبل إضافة آخر.");

        var entity = new HelpRequest
        {
            RequestId = Guid.NewGuid(),
            RequesterId = userId,
            SkillId = r.SkillId,
            HelpMode = r.HelpMode,
            Category = category,
            Description = description,
            ApproximateArea = r.ApproximateArea.Trim(),
            Urgency = urgency,
            ScheduledAt = r.ScheduledAt,
            Status = "open",
            CreatedAt = clock.UtcNow
        };
        db.HelpRequests.Add(entity);
        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(entity, userId, ct);
    }

    public async Task<PagedResult<HelpRequestDto>> GetMineAsync(Guid userId, string role, int page, int pageSize, CancellationToken ct = default)
    {
        (page, pageSize) = Clamp(page, pageSize);
        IQueryable<HelpRequest> q = role == "volunteer"
            ? db.HelpRequests.Where(x => x.HelpOffers.Any(o => o.VolunteerId == userId))
            : db.HelpRequests.Where(x => x.RequesterId == userId);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(x => x.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<HelpRequestDto>(await ToDtosAsync(rows, userId, ct), page, pageSize, total);
    }

    public async Task<PagedResult<HelpRequestDto>> GetOpenAsync(Guid volunteerId, OpenHelpFilter filter, int page, int pageSize, CancellationToken ct = default)
    {
        (page, pageSize) = Clamp(page, pageSize);
        var vol = await RequireVolunteerAsync(volunteerId, ct);
        // A request someone picked a volunteer for is waiting for that volunteer: it is not offered to others.
        var q = db.HelpRequests.Where(x => x.Status == "open" && !db.HelpAssignments.Any(a => a.RequestId == x.RequestId));
        if (filter.Mode is "online" or "field") q = q.Where(x => x.HelpMode == filter.Mode);
        if (!CanDoField(vol)) q = q.Where(x => x.HelpMode == "online");
        if (!string.IsNullOrWhiteSpace(filter.Area))
        {
            var area = filter.Area.Trim();
            q = q.Where(x => x.ApproximateArea.Contains(area));
        }

        if (filter.SkillId is { } skillId) q = q.Where(x => x.SkillId == skillId);
        if (filter.MatchMyProfile)
        {
            var mySkills = await db.VolunteerProfiles.Where(v => v.UserId == volunteerId).SelectMany(v => v.Skills).Select(s => s.SkillId).ToListAsync(ct);
            // The profile stores catalog codes (cairo, nasr_city); requests carry free text, usually the Arabic name.
            var terms = await AreaTermsAsync(vol, ct);

            var candidates = await q.Select(x => new { x.RequestId, x.ApproximateArea, x.SkillId }).ToListAsync(ct);
            var keep = candidates
                .Where(c => (c.SkillId is null || mySkills.Contains(c.SkillId.Value)) && (terms.Count == 0 || AreaCovered(c.ApproximateArea, terms)))
                .Select(c => c.RequestId).ToList();
            q = q.Where(x => keep.Contains(x.RequestId));
        }

        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(x => x.Urgency == "urgent").ThenByDescending(x => x.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<HelpRequestDto>(await ToDtosAsync(rows, volunteerId, ct), page, pageSize, total);
    }

    public async Task<HelpRequestDetailDto> GetDetailAsync(Guid userId, string role, Guid requestId, CancellationToken ct = default)
    {
        var req = await db.HelpRequests.Include(x => x.HelpAssignment).ThenInclude(a => a!.Offer).FirstOrDefaultAsync(x => x.RequestId == requestId, ct)
                  ?? throw AppException.NotFound();
        var isRequester = req.RequesterId == userId;
        var assignmentActive = req.HelpAssignment is { Status: not AwaitingVolunteer };
        var assignedVolunteer = assignmentActive ? req.HelpAssignment!.Offer.VolunteerId : (Guid?)null;
        var myOffer = await db.HelpOffers.AnyAsync(o => o.RequestId == requestId && o.VolunteerId == userId, ct);
        if (!isRequester && role != "admin" && !myOffer && !(role == "volunteer" && req.Status == "open"))
            throw AppException.Forbidden();

        var dto = await ToDtoAsync(req, userId, ct);
        IReadOnlyList<HelpOfferDto> offers = [];
        if (isRequester || role == "admin")
        {
            var rows = await db.HelpOffers.Where(o => o.RequestId == requestId).OrderBy(o => o.CreatedAt).ToListAsync(ct);
            offers = await ToOfferDtosAsync(rows, ct);
        }
        else if (myOffer)
        {
            var rows = await db.HelpOffers.Where(o => o.RequestId == requestId && o.VolunteerId == userId).ToListAsync(ct);
            offers = await ToOfferDtosAsync(rows, ct);
        }

        string? name = null;
        if (assignedVolunteer is { } v) name = await NameAsync(v, ct);
        var chat = assignmentActive && (isRequester || assignedVolunteer == userId || role == "admin");
        var awaiting = req.HelpAssignment is { Status: AwaitingVolunteer } a ? a.OfferId : (Guid?)null;
        return new HelpRequestDetailDto(dto, offers, assignedVolunteer, name, chat, req.HelpAssignment?.Status, awaiting);
    }

    public async Task<HelpOfferDto> OfferAsync(Guid volunteerId, Guid requestId, CreateHelpOfferRequest request, CancellationToken ct = default)
    {
        var vol = await RequireVolunteerAsync(volunteerId, ct);
        var req = await db.HelpRequests.FirstOrDefaultAsync(x => x.RequestId == requestId, ct) ?? throw AppException.NotFound();
        if (req.Status != "open") throw AppException.Business("HELP_REQUEST_CLOSED", "الطلب ده مبقاش مفتوح.");
        if (req.HelpMode == "field" && !CanDoField(vol)) throw AppException.Forbidden(message: "الطلبات الميدانية للمتطوعين المعتمدين للميداني فقط.");
        if (req.HelpMode == "field")
        {
            // Field safety: the volunteer must have passed the awareness quiz and cover the request's area.
            if (!await db.TrainingAttempts.AnyAsync(t => t.VolunteerId == volunteerId && t.Result == TrainingResults.Passed, ct))
                throw new AppException(403, "TRAINING_REQUIRED", "لازم تعدّي اختبار التوعية الأول عشان تقدّم عرض على طلب ميداني.");
            if (!AreaCovered(req.ApproximateArea, await AreaTermsAsync(vol, ct)))
                throw new AppException(403, "AREA_MISMATCH", "الطلب الميداني ده برا منطقتك.");
        }

        if (req.RequesterId == volunteerId) throw AppException.Forbidden();
        if (request.Message is { Length: > 1000 }) throw Invalid("message", "الرسالة طويلة جدًا.");
        var exists = await db.HelpOffers.AnyAsync(o => o.RequestId == requestId && o.VolunteerId == volunteerId && o.Status != "withdrawn", ct);
        if (exists) throw AppException.Conflict(message: "قدّمت عرضًا على الطلب ده بالفعل.");

        var offer = new HelpOffer { OfferId = Guid.NewGuid(), RequestId = requestId, VolunteerId = volunteerId, Message = request.Message?.Trim(), Status = "pending", CreatedAt = clock.UtcNow };
        db.HelpOffers.Add(offer);
        await db.SaveChangesAsync(ct);
        await notifications.NotifyAsync(req.RequesterId, NotificationTypes.HelpOfferReceived, "وصلك عرض مساعدة جديد على طلبك.", "help_request", requestId, ct);
        return (await ToOfferDtosAsync([offer], ct))[0];
    }

    public async Task<HelpRequestDetailDto> AcceptOfferAsync(Guid requesterId, Guid requestId, Guid offerId, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var req = await db.HelpRequests.Include(x => x.HelpAssignment).FirstOrDefaultAsync(x => x.RequestId == requestId && x.RequesterId == requesterId, ct) ?? throw AppException.NotFound();
        if (req.Status != "open") throw AppException.Business("HELP_REQUEST_CLOSED", "الطلب ده مبقاش مفتوح.");
        var offer = await db.HelpOffers.FirstOrDefaultAsync(o => o.OfferId == offerId && o.RequestId == requestId && o.Status == "pending", ct) ?? throw AppException.NotFound("العرض غير موجود.");
        var now = clock.UtcNow;

        // Picking another offer replaces a pick that is still waiting for its volunteer.
        if (req.HelpAssignment is { Status: AwaitingVolunteer } previous)
        {
            var previousOffer = await db.HelpOffers.FirstAsync(o => o.OfferId == previous.OfferId, ct);
            previousOffer.Status = "pending";
            db.HelpAssignments.Remove(previous);
            await db.SaveChangesAsync(ct);
        }

        offer.Status = AwaitingConfirmation;
        db.HelpAssignments.Add(new HelpAssignment { RequestId = requestId, OfferId = offerId, RequesterAcceptedAt = now, VolunteerAcceptedAt = null, Status = AwaitingVolunteer });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await notifications.NotifyAsync(offer.VolunteerId, NotificationTypes.HelpOfferAccepted, "صاحب الطلب اختار عرضك. أكّد عشان تفتح المحادثة.", "help_request", requestId, ct);
        return await GetDetailAsync(requesterId, "disabled_user", requestId, ct);
    }

    public async Task<HelpRequestDetailDto> ConfirmAssignmentAsync(Guid volunteerId, Guid requestId, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var req = await db.HelpRequests.Include(x => x.HelpAssignment).ThenInclude(a => a!.Offer).FirstOrDefaultAsync(x => x.RequestId == requestId, ct) ?? throw AppException.NotFound();
        var assignment = AwaitingFor(req, volunteerId);
        if (req.Status != "open") throw AppException.Business("HELP_REQUEST_CLOSED", "الطلب ده مبقاش مفتوح.");
        var now = clock.UtcNow;
        assignment.Status = "active";
        assignment.VolunteerAcceptedAt = now;
        assignment.Offer.Status = "accepted";
        req.Status = "accepted";
        var others = await db.HelpOffers.Where(o => o.RequestId == requestId && o.OfferId != assignment.OfferId && o.Status == "pending").ToListAsync(ct);
        foreach (var o in others) o.Status = "rejected";
        db.HelpConversations.Add(new HelpConversation { ConversationId = Guid.NewGuid(), RequestId = requestId, OpenedAt = now });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await notifications.NotifyAsync(req.RequesterId, NotificationTypes.HelpOfferConfirmed, "المتطوع أكّد. تقدر تبدأ المحادثة.", "help_request", requestId, ct);
        return await GetDetailAsync(volunteerId, "volunteer", requestId, ct);
    }

    public async Task DeclineAssignmentAsync(Guid volunteerId, Guid requestId, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var req = await db.HelpRequests.Include(x => x.HelpAssignment).ThenInclude(a => a!.Offer).FirstOrDefaultAsync(x => x.RequestId == requestId, ct) ?? throw AppException.NotFound();
        var assignment = AwaitingFor(req, volunteerId);
        assignment.Offer.Status = "declined";
        db.HelpAssignments.Remove(assignment);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await notifications.NotifyAsync(req.RequesterId, NotificationTypes.HelpOfferDeclined, "المتطوع اعتذر عن الطلب. اختار عرضًا تانيًا.", "help_request", requestId, ct);
    }

    public async Task StartAsync(Guid userId, Guid requestId, CancellationToken ct = default)
    {
        var req = await db.HelpRequests.Include(x => x.HelpAssignment).ThenInclude(a => a!.Offer).FirstOrDefaultAsync(x => x.RequestId == requestId, ct) ?? throw AppException.NotFound();
        var volunteer = req.HelpAssignment is { Status: not AwaitingVolunteer } a ? a.Offer.VolunteerId : (Guid?)null;
        if (userId != req.RequesterId && userId != volunteer) throw AppException.NotFound();
        if (req.Status == "in_progress") return;
        if (req.Status != "accepted" || volunteer is null) throw AppException.Business("HELP_REQUEST_NOT_ACTIVE", "الطلب لازم يتقبل فيه عرض ويتأكد الأول.");
        req.Status = "in_progress";
        await db.SaveChangesAsync(ct);
        var other = userId == req.RequesterId ? volunteer.Value : req.RequesterId;
        await notifications.NotifyAsync(other, NotificationTypes.HelpStarted, "المساعدة بدأت.", "help_request", requestId, ct);
    }

    public async Task CancelAsync(Guid requesterId, Guid requestId, CancellationToken ct = default)
    {
        var req = await db.HelpRequests.FirstOrDefaultAsync(x => x.RequestId == requestId && x.RequesterId == requesterId, ct) ?? throw AppException.NotFound();
        if (req.Status is "completed" or "cancelled") throw AppException.Business("HELP_REQUEST_CLOSED", "الطلب ده خلص بالفعل.");
        req.Status = "cancelled";
        var pending = await db.HelpOffers.Where(o => o.RequestId == requestId && (o.Status == "pending" || o.Status == AwaitingConfirmation)).ToListAsync(ct);
        foreach (var o in pending) o.Status = "rejected";
        var waiting = await db.HelpAssignments.Where(a => a.RequestId == requestId && a.Status == AwaitingVolunteer).ToListAsync(ct);
        db.HelpAssignments.RemoveRange(waiting);
        await db.SaveChangesAsync(ct);
    }

    public async Task CompleteAsync(Guid requesterId, Guid requestId, CancellationToken ct = default)
    {
        var req = await db.HelpRequests.Include(x => x.HelpAssignment).ThenInclude(a => a!.Offer).FirstOrDefaultAsync(x => x.RequestId == requestId && x.RequesterId == requesterId, ct) ?? throw AppException.NotFound();
        if (req.Status is not ("accepted" or "in_progress")) throw AppException.Business("HELP_REQUEST_NOT_ACTIVE", "الطلب لازم يتقبل فيه عرض الأول.");
        req.Status = "completed";
        req.CompletedAt = clock.UtcNow;
        if (req.HelpAssignment != null) req.HelpAssignment.Status = "completed";
        await db.SaveChangesAsync(ct);
        if (req.HelpAssignment != null)
            await notifications.NotifyAsync(req.HelpAssignment.Offer.VolunteerId, NotificationTypes.HelpCompleted, "تم إنهاء المساعدة. شكرًا ليك.", "help_request", requestId, ct);
    }

    public async Task<IReadOnlyList<HelpMessageDto>> GetMessagesAsync(Guid userId, Guid requestId, CancellationToken ct = default)
    {
        var conv = await RequireConversationAsync(userId, requestId, ct);
        var rows = await db.HelpMessages.Where(m => m.ConversationId == conv.ConversationId).OrderBy(m => m.SentAt).Take(500).ToListAsync(ct);
        var names = await NamesAsync(rows.Select(m => m.SenderId).Distinct().ToList(), ct);
        return rows.Select(m => new HelpMessageDto(m.MessageId, m.SenderId, names.GetValueOrDefault(m.SenderId, ""), m.TextBody ?? "", m.SentAt)).ToList();
    }

    public async Task<HelpMessageDto> SendMessageAsync(Guid userId, Guid requestId, string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 2000) throw Invalid("text", "نص الرسالة مطلوب (حتى 2000 حرف).");
        var conv = await RequireConversationAsync(userId, requestId, ct);
        var req = await db.HelpRequests.Include(x => x.HelpAssignment).ThenInclude(a => a!.Offer).FirstAsync(x => x.RequestId == requestId, ct);
        if (req.Status is "completed" or "cancelled") throw AppException.Business("HELP_REQUEST_CLOSED", "المحادثة اتقفلت.");
        var msg = new HelpMessage { MessageId = Guid.NewGuid(), ConversationId = conv.ConversationId, SenderId = userId, TextBody = text.Trim(), SentAt = clock.UtcNow };
        db.HelpMessages.Add(msg);
        await db.SaveChangesAsync(ct);
        var other = req.RequesterId == userId ? req.HelpAssignment!.Offer.VolunteerId : req.RequesterId;
        await notifications.NotifyAsync(other, NotificationTypes.HelpMessageReceived, "وصلتك رسالة جديدة في طلب المساعدة.", "help_request", requestId, ct);
        return new HelpMessageDto(msg.MessageId, userId, await NameAsync(userId, ct), msg.TextBody!, msg.SentAt);
    }

    public async Task FeedbackAsync(Guid userId, Guid requestId, HelpFeedbackRequest request, CancellationToken ct = default)
    {
        if (request.Rating is < 1 or > 5) throw Invalid("rating", "التقييم من 1 إلى 5.");
        if (request.Comment is { Length: > 1000 }) throw Invalid("comment", "التعليق طويل جدًا.");
        var req = await db.HelpRequests.Include(x => x.HelpAssignment).ThenInclude(a => a!.Offer).FirstOrDefaultAsync(x => x.RequestId == requestId, ct) ?? throw AppException.NotFound();
        var vol = req.HelpAssignment?.Offer.VolunteerId;
        if (req.Status != "completed" || vol is null) throw AppException.Business("HELP_REQUEST_NOT_COMPLETED", "التقييم بعد إنهاء المساعدة.");
        if (userId != req.RequesterId && userId != vol) throw AppException.Forbidden();
        if (await db.HelpFeedbacks.AnyAsync(f => f.RequestId == requestId && f.AuthorId == userId, ct)) throw AppException.Conflict(message: "قيّمت الطلب ده بالفعل.");
        db.HelpFeedbacks.Add(new HelpFeedback { FeedbackId = Guid.NewGuid(), RequestId = requestId, AuthorId = userId, RatedUserId = userId == req.RequesterId ? vol.Value : req.RequesterId, Rating = request.Rating, Comment = request.Comment?.Trim(), CreatedAt = clock.UtcNow });
        await db.SaveChangesAsync(ct);
    }

    public async Task ReportAsync(Guid userId, Guid requestId, HelpSafetyReportRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Description) || request.Description.Length > 2000) throw Invalid("description", "وصف البلاغ مطلوب (حتى 2000 حرف).");
        var req = await db.HelpRequests.Include(x => x.HelpAssignment).ThenInclude(a => a!.Offer).FirstOrDefaultAsync(x => x.RequestId == requestId, ct) ?? throw AppException.NotFound();
        var vol = req.HelpAssignment?.Offer.VolunteerId;
        if (vol is null) throw AppException.Business("HELP_REQUEST_NOT_ACTIVE", "مفيش طرف تاني تبلّغ عنه لسه.");
        if (userId != req.RequesterId && userId != vol) throw AppException.Forbidden();
        db.SafetyReports.Add(new SafetyReport { ReportId = Guid.NewGuid(), ReporterId = userId, ReportedUserId = userId == req.RequesterId ? vol.Value : req.RequesterId, RequestId = requestId, Description = request.Description.Trim(), Status = "open", CreatedAt = clock.UtcNow });
        await db.SaveChangesAsync(ct);
    }

    public async Task<MySafetyReportDto> ReportUserAsync(Guid userId, CreateSafetyReportRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Description) || request.Description.Length > 2000) throw Invalid("description", "وصف البلاغ مطلوب (حتى 2000 حرف).");
        if (request.ReportedUserId == userId) throw Invalid("reportedUserId", "مينفعش تبلّغ عن نفسك.");
        var reported = await db.UserAccounts.Where(a => a.UserId == request.ReportedUserId).Select(a => new { a.UserId, a.AccountStatus }).FirstOrDefaultAsync(ct)
                       ?? throw AppException.NotFound("المستخدم المبلَّغ عنه غير موجود.");
        if (request.RequestId is { } requestId)
        {
            var req = await db.HelpRequests.Include(x => x.HelpAssignment).ThenInclude(a => a!.Offer).FirstOrDefaultAsync(x => x.RequestId == requestId, ct) ?? throw AppException.NotFound();
            var volunteer = req.HelpAssignment?.Offer.VolunteerId;
            var parties = new[] { req.RequesterId, volunteer }.Where(x => x != null).Select(x => x!.Value).ToList();
            if (!parties.Contains(userId) || !parties.Contains(request.ReportedUserId)) throw AppException.Forbidden();
        }

        var report = new SafetyReport
        {
            ReportId = Guid.NewGuid(), ReporterId = userId, ReportedUserId = reported.UserId, RequestId = request.RequestId,
            Description = request.Description.Trim(), Status = "open", CreatedAt = clock.UtcNow
        };
        db.SafetyReports.Add(report);
        await db.SaveChangesAsync(ct);
        return (await ToMyReportsAsync([report], ct))[0];
    }

    public async Task<IReadOnlyList<MySafetyReportDto>> MyReportsAsync(Guid userId, CancellationToken ct = default)
    {
        var rows = await db.SafetyReports.AsNoTracking().Where(r => r.ReporterId == userId).OrderByDescending(r => r.CreatedAt).Take(100).ToListAsync(ct);
        return await ToMyReportsAsync(rows, ct);
    }

    private async Task<IReadOnlyList<MySafetyReportDto>> ToMyReportsAsync(List<SafetyReport> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.ReportedUserId).Distinct().ToList();
        var names = await db.UserProfiles.AsNoTracking().Where(p => ids.Contains(p.UserId)).ToDictionaryAsync(p => p.UserId, p => p.DisplayName, ct);
        return rows.Select(r => new MySafetyReportDto(r.ReportId, r.ReportedUserId, names.GetValueOrDefault(r.ReportedUserId, "مستخدم"), r.RequestId,
            r.Description, r.Status, r.Resolution, r.CreatedAt, r.ResolvedAt)).ToList();
    }

    public async Task<IReadOnlyList<VolunteerOfferMatchDto>> GetOfferMatchesAsync(Guid userId, string role, Guid requestId, CancellationToken ct = default)
    {
        var req = await db.HelpRequests.FirstOrDefaultAsync(x => x.RequestId == requestId, ct) ?? throw AppException.NotFound();
        if (req.RequesterId != userId && role != "admin") throw AppException.Forbidden();

        var offers = await db.HelpOffers.Where(o => o.RequestId == requestId && o.Status != "withdrawn").ToListAsync(ct);
        var offerDtos = await ToOfferDtosAsync(offers, ct);
        var vids = offers.Select(o => o.VolunteerId).Distinct().ToList();
        var profiles = await db.VolunteerProfiles.Where(v => vids.Contains(v.UserId)).Include(v => v.Skills).ToDictionaryAsync(v => v.UserId, ct);

        var request = new VolunteerMatchRequest(req.HelpMode, req.ApproximateArea, req.Description, req.Category, req.SkillId);
        var result = new List<VolunteerOfferMatchDto>();
        foreach (var dto in offerDtos)
        {
            MatchResult match;
            if (profiles.TryGetValue(dto.VolunteerId, out var vp))
            {
                match = MatchScoring.ScoreVolunteer(request, new VolunteerMatchVolunteer(
                    vp.HelpMode, vp.ServiceArea, vp.Governorate, vp.SkillLevel,
                    vp.Skills.Select(s => s.SkillId).ToList(), vp.Skills.Select(s => s.Name).ToList(),
                    dto.AverageRating, dto.RatingsCount));
            }
            else
            {
                match = new MatchResult(0, false, []);
            }

            result.Add(new VolunteerOfferMatchDto(dto, new MatchDto(match.Score, match.Complete,
                match.Reasons.Select(r => new MatchReasonDto(r.Code, r.Matched, r.Points, r.MaxPoints, r.Text)).ToList())));
        }

        return result.OrderByDescending(x => x.Match.Score).ThenBy(x => x.Offer.CreatedAt).ToList();
    }

    // ---- helpers ----
    private static (int, int) Clamp(int page, int pageSize) => (Math.Max(1, page), Math.Clamp(pageSize, 1, 50));

    private const string AwaitingVolunteer = "awaiting_volunteer";
    private const string AwaitingConfirmation = "awaiting_confirmation";

    /// <summary>Any volunteer who was not rejected may work on online requests; field work needs approval.</summary>
    private async Task<VolunteerProfile> RequireVolunteerAsync(Guid id, CancellationToken ct)
    {
        var vol = await db.VolunteerProfiles.FirstOrDefaultAsync(v => v.UserId == id, ct) ?? throw AppException.Forbidden();
        if (vol.VerificationStatus == VerificationStatuses.Rejected) throw AppException.Forbidden(message: "طلب التحقق بتاعك اترفض. مينفعش تتطوع دلوقتي.");
        return vol;
    }

    private async Task<List<string>> AreaTermsAsync(VolunteerProfile vol, CancellationToken ct)
    {
        var terms = new List<string>();
        if (!string.IsNullOrWhiteSpace(vol.Governorate))
        {
            terms.Add(vol.Governorate);
            terms.AddRange(await db.Governorates.Where(g => g.Code == vol.Governorate).Select(g => g.NameAr).ToListAsync(ct));
        }

        if (!string.IsNullOrWhiteSpace(vol.ServiceArea))
        {
            terms.Add(vol.ServiceArea);
            terms.AddRange(await db.Areas.Where(a => a.Code == vol.ServiceArea).Select(a => a.NameAr).ToListAsync(ct));
        }

        return terms;
    }

    private static bool CanDoField(VolunteerProfile vol) =>
        vol.VerificationStatus == VerificationStatuses.Approved && vol.HelpMode == "online_and_field";

    private static bool AreaCovered(string requestArea, IReadOnlyList<string> terms) =>
        terms.Any(t => !string.IsNullOrWhiteSpace(t) &&
            (requestArea.Contains(t.Trim(), StringComparison.OrdinalIgnoreCase) || t.Contains(requestArea.Trim(), StringComparison.OrdinalIgnoreCase)));

    private static HelpAssignment AwaitingFor(HelpRequest req, Guid volunteerId)
    {
        if (req.HelpAssignment is not { Status: AwaitingVolunteer } a || a.Offer.VolunteerId != volunteerId)
            throw AppException.NotFound("مفيش اختيار منتظر تأكيدك على الطلب ده.");
        return a;
    }

    private async Task<HelpConversation> RequireConversationAsync(Guid userId, Guid requestId, CancellationToken ct)
    {
        var req = await db.HelpRequests.Include(x => x.HelpAssignment).ThenInclude(a => a!.Offer).Include(x => x.HelpAssignment).ThenInclude(a => a!.HelpConversation)
                      .FirstOrDefaultAsync(x => x.RequestId == requestId, ct) ?? throw AppException.NotFound();
        if (req.HelpAssignment?.HelpConversation is not { } conv) throw AppException.Business("HELP_CHAT_NOT_OPEN", "المحادثة بتفتح بعد قبول عرض.");
        if (userId != req.RequesterId && userId != req.HelpAssignment.Offer.VolunteerId) throw AppException.Forbidden();
        return conv;
    }

    private async Task<string> NameAsync(Guid id, CancellationToken ct) =>
        await db.UserProfiles.Where(p => p.UserId == id).Select(p => p.DisplayName).FirstOrDefaultAsync(ct) ?? "مستخدم";

    private async Task<Dictionary<Guid, string>> NamesAsync(List<Guid> ids, CancellationToken ct) =>
        await db.UserProfiles.Where(p => ids.Contains(p.UserId)).ToDictionaryAsync(p => p.UserId, p => p.DisplayName, ct);

    private async Task<HelpRequestDto> ToDtoAsync(HelpRequest r, Guid viewer, CancellationToken ct) => (await ToDtosAsync([r], viewer, ct))[0];

    private async Task<List<HelpRequestDto>> ToDtosAsync(List<HelpRequest> rows, Guid viewer, CancellationToken ct)
    {
        var ids = rows.Select(r => r.RequestId).ToList();
        var counts = await db.HelpOffers.Where(o => ids.Contains(o.RequestId) && o.Status != "withdrawn").GroupBy(o => o.RequestId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var mine = (await db.HelpOffers.Where(o => ids.Contains(o.RequestId) && o.VolunteerId == viewer).Select(o => o.RequestId).ToListAsync(ct)).ToHashSet();
        var accepted = await db.HelpAssignments.Where(a => ids.Contains(a.RequestId) && a.Status != AwaitingVolunteer).ToDictionaryAsync(a => a.RequestId, a => a.OfferId, ct);
        var names = await NamesAsync(rows.Select(r => r.RequesterId).Distinct().ToList(), ct);
        return rows.Select(r => new HelpRequestDto(r.RequestId, r.RequesterId, names.GetValueOrDefault(r.RequesterId, "مستخدم"), r.HelpMode, r.Category, r.Description, r.ApproximateArea, r.Urgency, r.ScheduledAt, r.Status,
            counts.GetValueOrDefault(r.RequestId), accepted.TryGetValue(r.RequestId, out var oid) ? oid : null, r.CreatedAt, r.CompletedAt, mine.Contains(r.RequestId), r.SkillId)).ToList();
    }

    private async Task<IReadOnlyList<HelpOfferDto>> ToOfferDtosAsync(List<HelpOffer> rows, CancellationToken ct)
    {
        var vids = rows.Select(o => o.VolunteerId).Distinct().ToList();
        var names = await NamesAsync(vids, ct);
        var ratings = await db.HelpFeedbacks.Where(f => vids.Contains(f.RatedUserId)).GroupBy(f => f.RatedUserId).Select(g => new { g.Key, Avg = g.Average(x => (double)x.Rating), N = g.Count() }).ToDictionaryAsync(x => x.Key, ct);
        return rows.Select(o => new HelpOfferDto(o.OfferId, o.VolunteerId, names.GetValueOrDefault(o.VolunteerId, "متطوع"), o.Message, o.Status,
            ratings.TryGetValue(o.VolunteerId, out var rt) ? Math.Round(rt.Avg, 1) : null, ratings.TryGetValue(o.VolunteerId, out var rt2) ? rt2.N : 0, o.CreatedAt)).ToList();
    }
}
