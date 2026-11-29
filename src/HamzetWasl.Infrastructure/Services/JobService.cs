using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Jobs;
using HamzetWasl.Application.Contracts.Match;
using HamzetWasl.Application.Interfaces;
using HamzetWasl.Domain.Constants;
using HamzetWasl.Domain.Entities;
using HamzetWasl.Domain.Rules;
using HamzetWasl.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HamzetWasl.Infrastructure.Services;

public sealed class JobService(HamzetWaslDbContext db, INotificationService notifications, IClock clock) : IJobService
{
    private static readonly string[] Types = ["full_time", "part_time", "internship"];
    private static readonly string[] Arrangements = ["remote", "onsite", "hybrid"];
    private static readonly string[] Reactions = ["like", "support", "thanks"];
    private const string Published = "approved";
    private const string Hidden = "hidden";
    private static readonly string[] Statuses = ["submitted", "reviewing", "interview", "accepted", "rejected"];

    private static AppException Invalid(string field, string message) =>
        AppException.Validation(new Dictionary<string, string[]> { [field] = [message] });

    private async Task<Organization> ApprovedOrgAsync(Guid ownerUserId, CancellationToken ct)
    {
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.OwnerUserId == ownerUserId, ct) ?? throw AppException.Forbidden();
        if (org.ApprovalStatus != "approved") throw AppException.Forbidden(message: "لازم الجهة تتعتمد الأول عشان تنشر وظائف.");
        return org;
    }

    private IQueryable<Job> Live() => db.Jobs.Where(j => j.Status == "published" && (j.ExpiresAt == null || j.ExpiresAt > clock.UtcNow) && j.Organization.ApprovalStatus == "approved");

    public async Task<PagedResult<JobDto>> SearchAsync(Guid? viewerId, string? q, string? employmentType, string? workArrangement, int page, int pageSize, CancellationToken ct = default, string? location = null, bool rank = false)
    {
        page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 50);
        var query = Live();
        if (!string.IsNullOrWhiteSpace(location)) { var l = location.Trim(); query = query.Where(j => j.Location.Contains(l)); }
        if (!string.IsNullOrWhiteSpace(q)) { var t = q.Trim(); query = query.Where(j => j.Title.Contains(t) || j.Description.Contains(t) || j.Location.Contains(t)); }
        if (employmentType is not null && Types.Contains(employmentType)) query = query.Where(j => j.EmploymentType == employmentType);
        if (workArrangement is not null && Arrangements.Contains(workArrangement)) query = query.Where(j => j.WorkArrangement == workArrangement);
        if (rank && viewerId is { } me)
        {
            // Ranked by the compatibility score, each job carries its score and reasons.
            var all = await query.Include(j => j.JobAccommodations).Include(j => j.Skills).OrderByDescending(j => j.PublishedAt).Take(300).ToListAsync(ct);
            var scores = await ScoreAsync(await LoadPersonAsync(me, ct), all, ct);
            var ordered = all.OrderByDescending(j => scores[j.JobId].Score).ThenByDescending(j => j.PublishedAt).ToList();
            var pageRows = ordered.Skip((page - 1) * pageSize).Take(pageSize).ToList();
            var dtos = await ToDtosAsync(pageRows, viewerId, false, ct);
            return new PagedResult<JobDto>(dtos.Select(d => d with { Score = scores[d.JobId].Score, Reasons = scores[d.JobId].Reasons }).ToList(), page, pageSize, ordered.Count);
        }

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(j => j.PublishedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<JobDto>(await ToDtosAsync(rows, viewerId, false, ct), page, pageSize, total);
    }

    public async Task<JobDto> GetAsync(Guid? viewerId, Guid jobId, CancellationToken ct = default)
    {
        var j = await Live().FirstOrDefaultAsync(x => x.JobId == jobId, ct) ?? throw AppException.NotFound();
        return (await ToDtosAsync([j], viewerId, false, ct))[0];
    }

    public async Task<JobDto> CreateAsync(Guid ownerUserId, CreateJobRequest r, CancellationToken ct = default)
    {
        var org = await ApprovedOrgAsync(ownerUserId, ct);
        if (string.IsNullOrWhiteSpace(r.Title) || r.Title.Length > 200) throw Invalid("title", "عنوان الوظيفة مطلوب (حتى 200 حرف).");
        if (string.IsNullOrWhiteSpace(r.Description)) throw Invalid("description", "وصف الوظيفة مطلوب.");
        if (!Types.Contains(r.EmploymentType)) throw Invalid("employmentType", "نوع التوظيف غير صحيح.");
        if (!Arrangements.Contains(r.WorkArrangement)) throw Invalid("workArrangement", "ترتيب العمل غير صحيح.");
        if (string.IsNullOrWhiteSpace(r.Location)) throw Invalid("location", "المكان مطلوب.");
        if (string.IsNullOrWhiteSpace(r.AccessibilityInformation)) throw Invalid("accessibilityInformation", "اكتب معلومات الإتاحة في بيئة العمل.");
        if (r.ExpiresAt is { } ex && ex <= clock.UtcNow) throw Invalid("expiresAt", "تاريخ الانتهاء لازم يكون في المستقبل.");
        var job = new Job
        {
            JobId = Guid.NewGuid(), OrganizationId = org.OrganizationId, Title = r.Title.Trim(), Description = r.Description.Trim(),
            EmploymentType = r.EmploymentType, WorkArrangement = r.WorkArrangement, Location = r.Location.Trim(),
            AccessibilityInformation = r.AccessibilityInformation.Trim(), Status = "published", PublishedAt = clock.UtcNow, ExpiresAt = r.ExpiresAt
        };
        db.Jobs.Add(job);
        var skillIds = (r.SkillIds ?? []).Distinct().ToList();
        if (skillIds.Count > 0)
        {
            var skills = await db.Skills.Where(s => skillIds.Contains(s.SkillId)).ToListAsync(ct);
            if (skills.Count != skillIds.Count) throw Invalid("skillIds", "فيه مهارة غير معروفة.");
            foreach (var s in skills) job.Skills.Add(s);
        }

        var ids = (r.AccommodationIds ?? []).Distinct().ToList();
        if (ids.Count > 0)
        {
            var valid = await db.Accommodations.Where(a => ids.Contains(a.AccommodationId)).Select(a => a.AccommodationId).ToListAsync(ct);
            foreach (var id in valid) db.JobAccommodations.Add(new JobAccommodation { JobId = job.JobId, AccommodationId = id, Active = true });
        }
        await db.SaveChangesAsync(ct);
        return (await ToDtosAsync([job], ownerUserId, true, ct))[0];
    }

    public async Task<IReadOnlyList<JobDto>> MineAsync(Guid ownerUserId, CancellationToken ct = default)
    {
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.OwnerUserId == ownerUserId, ct) ?? throw AppException.Forbidden();
        var rows = await db.Jobs.Where(j => j.OrganizationId == org.OrganizationId).OrderByDescending(j => j.PublishedAt).Take(100).ToListAsync(ct);
        return await ToDtosAsync(rows, ownerUserId, true, ct);
    }

    public async Task<JobDto> UpdateAsync(Guid userId, bool isAdmin, Guid jobId, UpdateJobRequest r, CancellationToken ct = default)
    {
        var j = await db.Jobs.Include(x => x.Organization).Include(x => x.Skills).FirstOrDefaultAsync(x => x.JobId == jobId, ct) ?? throw AppException.NotFound();
        if (!isAdmin && j.Organization.OwnerUserId != userId) throw AppException.Forbidden();
        if (j.Status == "closed" && r.Status != "published") throw AppException.Business("JOB_CLOSED", "الوظيفة مقفولة. ابعت status=published لإعادة فتحها.");
        if (r.Title is not null) { if (string.IsNullOrWhiteSpace(r.Title) || r.Title.Length > 200) throw Invalid("title", "عنوان الوظيفة مطلوب (حتى 200 حرف)."); j.Title = r.Title.Trim(); }
        if (r.Description is not null) { if (string.IsNullOrWhiteSpace(r.Description)) throw Invalid("description", "وصف الوظيفة مطلوب."); j.Description = r.Description.Trim(); }
        if (r.EmploymentType is not null) { if (!Types.Contains(r.EmploymentType)) throw Invalid("employmentType", "نوع التوظيف غير صحيح."); j.EmploymentType = r.EmploymentType; }
        if (r.WorkArrangement is not null) { if (!Arrangements.Contains(r.WorkArrangement)) throw Invalid("workArrangement", "ترتيب العمل غير صحيح."); j.WorkArrangement = r.WorkArrangement; }
        if (r.Location is not null) { if (string.IsNullOrWhiteSpace(r.Location)) throw Invalid("location", "المكان مطلوب."); j.Location = r.Location.Trim(); }
        if (r.AccessibilityInformation is not null) { if (string.IsNullOrWhiteSpace(r.AccessibilityInformation)) throw Invalid("accessibilityInformation", "اكتب معلومات الإتاحة في بيئة العمل."); j.AccessibilityInformation = r.AccessibilityInformation.Trim(); }
        if (r.ExpiresAt is { } ex) { if (ex <= clock.UtcNow) throw Invalid("expiresAt", "تاريخ الانتهاء لازم يكون في المستقبل."); j.ExpiresAt = ex; }
        if (r.Status is not null)
        {
            if (r.Status is not ("published" or "closed")) throw Invalid("status", "الحالة لازم تكون published أو closed.");
            if (r.Status == "published" && j.Organization.ApprovalStatus != "approved") throw AppException.Forbidden(message: "لازم الجهة تتعتمد الأول.");
            j.Status = r.Status;
        }

        if (r.SkillIds is not null)
        {
            var skillIds = r.SkillIds.Distinct().ToList();
            var skills = await db.Skills.Where(s => skillIds.Contains(s.SkillId)).ToListAsync(ct);
            if (skills.Count != skillIds.Count) throw Invalid("skillIds", "فيه مهارة غير معروفة.");
            j.Skills.Clear();
            foreach (var s in skills) j.Skills.Add(s);
        }

        if (r.AccommodationIds is not null)
        {
            var ids = r.AccommodationIds.Distinct().ToList();
            var valid = await db.Accommodations.Where(a => ids.Contains(a.AccommodationId)).Select(a => a.AccommodationId).ToListAsync(ct);
            var current = await db.JobAccommodations.Where(x => x.JobId == jobId).ToListAsync(ct);
            foreach (var c in current) c.Active = valid.Contains(c.AccommodationId);
            foreach (var id in valid.Where(v => current.All(c => c.AccommodationId != v)))
                db.JobAccommodations.Add(new JobAccommodation { JobId = jobId, AccommodationId = id, Active = true });
        }

        await db.SaveChangesAsync(ct);
        return (await ToDtosAsync([j], userId, true, ct))[0];
    }

    public async Task CloseAsync(Guid userId, bool isAdmin, Guid jobId, CancellationToken ct = default)
    {
        var j = await db.Jobs.Include(x => x.Organization).FirstOrDefaultAsync(x => x.JobId == jobId, ct) ?? throw AppException.NotFound();
        if (!isAdmin && j.Organization.OwnerUserId != userId) throw AppException.Forbidden();
        j.Status = "closed";
        await db.SaveChangesAsync(ct);
    }

    public async Task ApplyAsync(Guid userId, Guid jobId, ApplyRequest r, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(r.ApplicationText)) throw Invalid("applicationText", "اكتب رسالة التقديم.");
        if (r.ApplicationText.Length > 4000) throw Invalid("applicationText", "الرسالة طويلة.");
        var job = await Live().Include(j => j.Organization).FirstOrDefaultAsync(j => j.JobId == jobId, ct) ?? throw AppException.NotFound();
        if (await db.JobApplications.AnyAsync(a => a.JobId == jobId && a.ApplicantId == userId, ct)) throw AppException.Conflict(message: "قدمت على الوظيفة دي قبل كده.");
        var app = new JobApplication
        {
            ApplicationId = Guid.NewGuid(), JobId = jobId, ApplicantId = userId, ApplicationText = r.ApplicationText.Trim(),
            VoluntarilySharedNeeds = string.IsNullOrWhiteSpace(r.VoluntarilySharedNeeds) ? null : r.VoluntarilySharedNeeds.Trim(),
            Status = "submitted", SubmittedAt = clock.UtcNow
        };
        db.JobApplications.Add(app);
        await db.SaveChangesAsync(ct);
        await notifications.NotifyAsync(job.Organization.OwnerUserId, NotificationTypes.JobApplicationReceived, "وصل طلب تقديم جديد على وظيفة.", "job", jobId, ct);
    }

    public async Task<IReadOnlyList<ApplicationDto>> MyApplicationsAsync(Guid userId, CancellationToken ct = default)
    {
        var rows = await db.JobApplications.Include(a => a.Job).Where(a => a.ApplicantId == userId).OrderByDescending(a => a.SubmittedAt).Take(100).ToListAsync(ct);
        var ids = rows.Select(a => a.ApplicationId).ToList();
        var changes = (await db.ApplicationStatusChanges.Where(c => ids.Contains(c.ApplicationId)).OrderBy(c => c.ChangedAt).ToListAsync(ct))
            .GroupBy(c => c.ApplicationId).ToDictionary(g => g.Key, g => (IReadOnlyList<ApplicationStatusChangeDto>)g.Select(c => new ApplicationStatusChangeDto(c.PreviousStatus, c.NewStatus, c.ChangedAt)).ToList());
        return rows.Select(a => new ApplicationDto(a.ApplicationId, a.JobId, a.Job.Title, userId, "", a.ApplicationText, a.VoluntarilySharedNeeds, a.Status, a.SubmittedAt,
            changes.GetValueOrDefault(a.ApplicationId, Array.Empty<ApplicationStatusChangeDto>()))).ToList();
    }

    public async Task<IReadOnlyList<ApplicationDto>> JobApplicationsAsync(Guid ownerUserId, Guid jobId, CancellationToken ct = default)
    {
        var job = await db.Jobs.Include(j => j.Organization).FirstOrDefaultAsync(j => j.JobId == jobId, ct) ?? throw AppException.NotFound();
        if (job.Organization.OwnerUserId != ownerUserId) throw AppException.Forbidden();
        var rows = await db.JobApplications.Where(a => a.JobId == jobId).OrderByDescending(a => a.SubmittedAt).ToListAsync(ct);
        var ids = rows.Select(a => a.ApplicantId).ToList();
        var names = await db.UserProfiles.Where(p => ids.Contains(p.UserId)).ToDictionaryAsync(p => p.UserId, p => p.DisplayName, ct);
        return rows.Select(a => new ApplicationDto(a.ApplicationId, jobId, job.Title, a.ApplicantId, names.GetValueOrDefault(a.ApplicantId, "متقدم"), a.ApplicationText, a.VoluntarilySharedNeeds, a.Status, a.SubmittedAt)).ToList();
    }

    public async Task ChangeStatusAsync(Guid ownerUserId, Guid applicationId, string status, CancellationToken ct = default)
    {
        status = NormalizeStatus(status);
        if (!Statuses.Contains(status) || status == "submitted") throw Invalid("status", "الحالة غير صحيحة (reviewing, interview, accepted, rejected).");
        var a = await db.JobApplications.Include(x => x.Job).ThenInclude(j => j.Organization).FirstOrDefaultAsync(x => x.ApplicationId == applicationId, ct) ?? throw AppException.NotFound();
        if (a.Job.Organization.OwnerUserId != ownerUserId) throw AppException.Forbidden();
        if (a.Status == status) return;
        db.ApplicationStatusChanges.Add(new ApplicationStatusChange { ChangeId = Guid.NewGuid(), ApplicationId = a.ApplicationId, ActorUserId = ownerUserId, PreviousStatus = a.Status, NewStatus = status, ChangedAt = clock.UtcNow });
        a.Status = status;
        await db.SaveChangesAsync(ct);
        await notifications.NotifyAsync(a.ApplicantId, NotificationTypes.JobApplicationStatus, "تم تحديث حالة طلب تقديمك على وظيفة.", "job", a.JobId, ct);
    }

    /// <summary>Accepts under_review (and spaced or hyphenated spellings) as an alias of reviewing.</summary>
    private static string NormalizeStatus(string? status)
    {
        var s = (status ?? "").Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
        return s == "under_review" ? "reviewing" : s;
    }

    public async Task<MatchDto> MatchAsync(Guid userId, Guid jobId, CancellationToken ct = default)
    {
        var job = await Live().Include(j => j.JobAccommodations).Include(j => j.Skills).FirstOrDefaultAsync(j => j.JobId == jobId, ct) ?? throw AppException.NotFound();
        var person = await LoadPersonAsync(userId, ct);
        return await ScoreAsync(person, [job], ct) is { } list ? list[job.JobId] : throw AppException.NotFound();
    }

    public async Task<PagedResult<JobMatchDto>> MatchesAsync(Guid userId, int page, int pageSize, CancellationToken ct = default)
    {
        page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 50);
        var jobs = await Live().Include(j => j.JobAccommodations).Include(j => j.Skills).OrderByDescending(j => j.PublishedAt).Take(300).ToListAsync(ct);
        var person = await LoadPersonAsync(userId, ct);
        var scores = await ScoreAsync(person, jobs, ct);
        var ordered = jobs.OrderByDescending(j => scores[j.JobId].Score).ThenByDescending(j => j.PublishedAt).ToList();
        var pageRows = ordered.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        var dtos = await ToDtosAsync(pageRows, userId, false, ct);
        var items = dtos.Select(d => new JobMatchDto(d, scores[d.JobId])).ToList();
        return new PagedResult<JobMatchDto>(items, page, pageSize, ordered.Count);
    }

    private async Task<JobMatchPerson> LoadPersonAsync(Guid userId, CancellationToken ct)
    {
        // Preferences are needs data: they count only while the consent is active.
        var consent = await db.ConsentRecords.AnyAsync(c => c.UserId == userId && c.Purpose == ConsentPurposes.Accessibility && c.WithdrawnAt == null, ct);
        var pref = consent ? await db.EmploymentPreferences.Include(p => p.Accommodations).FirstOrDefaultAsync(p => p.UserId == userId, ct) : null;
        var skillIds = await db.UserAccounts.Where(u => u.UserId == userId).SelectMany(u => u.Skills).Select(s => s.SkillId).ToListAsync(ct);
        return new JobMatchPerson(pref?.WorkArrangement, pref?.EmploymentType,
            pref?.Accommodations.Select(a => a.AccommodationId).ToList() ?? [], skillIds);
    }

    private async Task<Dictionary<Guid, MatchDto>> ScoreAsync(JobMatchPerson person, List<Job> jobs, CancellationToken ct)
    {
        var accNames = await db.Accommodations.ToDictionaryAsync(a => a.AccommodationId, a => a.Name, ct);
        var skillNames = await db.Skills.ToDictionaryAsync(s => s.SkillId, s => s.Name, ct);
        return jobs.ToDictionary(j => j.JobId, j =>
        {
            var m = MatchScoring.ScoreJob(person,
                new JobMatchJob(j.WorkArrangement, j.EmploymentType,
                    j.JobAccommodations.Where(x => x.Active).Select(x => x.AccommodationId).ToList(),
                    j.Skills.Select(s => s.SkillId).ToList()),
                accNames, skillNames);
            return new MatchDto(m.Score, m.Complete, m.Reasons.Select(r => new MatchReasonDto(r.Code, r.Matched, r.Points, r.MaxPoints, r.Text)).ToList());
        });
    }

    public async Task ReactAsync(Guid userId, Guid jobId, string type, CancellationToken ct = default)
    {
        if (!Reactions.Contains(type)) throw Invalid("type", "نوع التفاعل غير صحيح (like أو support أو thanks).");
        if (!await Live().AnyAsync(j => j.JobId == jobId, ct)) throw AppException.NotFound();
        var r = await db.JobReactions.FirstOrDefaultAsync(x => x.JobId == jobId && x.UserId == userId, ct);
        if (r is null) db.JobReactions.Add(new JobReaction { JobId = jobId, UserId = userId, ReactionType = type });
        else r.ReactionType = type;
        await db.SaveChangesAsync(ct);
    }

    public async Task UnreactAsync(Guid userId, Guid jobId, CancellationToken ct = default)
    {
        var r = await db.JobReactions.FirstOrDefaultAsync(x => x.JobId == jobId && x.UserId == userId, ct);
        if (r is null) return;
        db.JobReactions.Remove(r);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<JobCommentDto>> GetCommentsAsync(Guid jobId, CancellationToken ct = default)
    {
        if (!await Live().AnyAsync(j => j.JobId == jobId, ct)) throw AppException.NotFound();
        var rows = await db.JobComments.Where(c => c.JobId == jobId && c.ModerationStatus == Published).OrderBy(c => c.CreatedAt).Take(200).ToListAsync(ct);
        var ids = rows.Select(c => c.AuthorId).Distinct().ToList();
        var names = await db.UserProfiles.Where(p => ids.Contains(p.UserId)).ToDictionaryAsync(p => p.UserId, p => p.DisplayName, ct);
        return rows.Select(c => new JobCommentDto(c.CommentId, c.AuthorId, names.GetValueOrDefault(c.AuthorId, "مستخدم"), c.Body, c.CreatedAt)).ToList();
    }

    public async Task<JobCommentDto> AddCommentAsync(Guid userId, Guid jobId, string body, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(body) || body.Length > 2000) throw Invalid("body", "نص التعليق مطلوب (حتى 2000 حرف).");
        if (!await Live().AnyAsync(j => j.JobId == jobId, ct)) throw AppException.NotFound();
        var c = new JobComment { CommentId = Guid.NewGuid(), JobId = jobId, AuthorId = userId, Body = body.Trim(), ModerationStatus = Published, CreatedAt = clock.UtcNow };
        db.JobComments.Add(c);
        await db.SaveChangesAsync(ct);
        var name = await db.UserProfiles.Where(p => p.UserId == userId).Select(p => p.DisplayName).FirstOrDefaultAsync(ct) ?? "مستخدم";
        return new JobCommentDto(c.CommentId, userId, name, c.Body, c.CreatedAt);
    }

    public async Task DeleteCommentAsync(Guid userId, bool isAdmin, Guid commentId, CancellationToken ct = default)
    {
        var c = await db.JobComments.FirstOrDefaultAsync(x => x.CommentId == commentId && x.ModerationStatus == Published, ct) ?? throw AppException.NotFound();
        if (!isAdmin && c.AuthorId != userId) throw AppException.Forbidden();
        c.ModerationStatus = Hidden;
        await db.SaveChangesAsync(ct);
    }

    public async Task RepostAsync(Guid userId, Guid jobId, string? comment, CancellationToken ct = default)
    {
        var note = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        if (note is { Length: > 1000 }) throw Invalid("comment", "التعليق طويل جدًا (حتى 1000 حرف).");
        if (!await Live().AnyAsync(j => j.JobId == jobId, ct)) throw AppException.NotFound();
        var r = await db.JobReposts.FirstOrDefaultAsync(x => x.JobId == jobId && x.UserId == userId, ct);
        if (r is null) db.JobReposts.Add(new JobRepost { JobId = jobId, UserId = userId, Comment = note, CreatedAt = clock.UtcNow });
        else r.Comment = note;
        await db.SaveChangesAsync(ct);
    }

    public async Task UnrepostAsync(Guid userId, Guid jobId, CancellationToken ct = default)
    {
        var r = await db.JobReposts.FirstOrDefaultAsync(x => x.JobId == jobId && x.UserId == userId, ct);
        if (r is null) return;
        db.JobReposts.Remove(r);
        await db.SaveChangesAsync(ct);
    }

    private async Task<List<JobDto>> ToDtosAsync(List<Job> rows, Guid? viewer, bool withCounts, CancellationToken ct)
    {
        var ids = rows.Select(j => j.JobId).ToList();
        var oids = rows.Select(j => j.OrganizationId).Distinct().ToList();
        var orgs = await db.Organizations.Where(o => oids.Contains(o.OrganizationId)).ToDictionaryAsync(o => o.OrganizationId, o => o.Name, ct);
        var acc = await db.JobAccommodations.Where(x => ids.Contains(x.JobId) && x.Active).Join(db.Accommodations, x => x.AccommodationId, a => a.AccommodationId, (x, a) => new { x.JobId, a.Name }).ToListAsync(ct);
        var accBy = acc.GroupBy(x => x.JobId).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(x => x.Name).ToList());
        var counts = withCounts ? await db.JobApplications.Where(a => ids.Contains(a.JobId)).GroupBy(a => a.JobId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct) : new();
        var applied = viewer is { } v ? (await db.JobApplications.Where(a => ids.Contains(a.JobId) && a.ApplicantId == v).Select(a => a.JobId).ToListAsync(ct)).ToHashSet() : new HashSet<Guid>();
        var skillRows = await db.Jobs.Where(j => ids.Contains(j.JobId)).SelectMany(j => j.Skills.Select(s => new { j.JobId, s.SkillId, s.Name })).ToListAsync(ct);
        var skillsBy = skillRows.GroupBy(x => x.JobId).ToDictionary(g => g.Key, g => (IReadOnlyList<JobSkillDto>)g.OrderBy(x => x.Name).Select(x => new JobSkillDto(x.SkillId, x.Name)).ToList());
        var reactionCounts = await db.JobReactions.Where(r => ids.Contains(r.JobId)).GroupBy(r => r.JobId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var commentCounts = await db.JobComments.Where(c => ids.Contains(c.JobId) && c.ModerationStatus == Published).GroupBy(c => c.JobId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var repostCounts = await db.JobReposts.Where(r => ids.Contains(r.JobId)).GroupBy(r => r.JobId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var myReactions = viewer is { } rv ? await db.JobReactions.Where(r => ids.Contains(r.JobId) && r.UserId == rv).ToDictionaryAsync(r => r.JobId, r => r.ReactionType, ct) : new Dictionary<Guid, string>();
        var myReposts = viewer is { } pv ? (await db.JobReposts.Where(r => ids.Contains(r.JobId) && r.UserId == pv).Select(r => r.JobId).ToListAsync(ct)).ToHashSet() : new HashSet<Guid>();
        return rows.Select(j => new JobDto(j.JobId, j.OrganizationId, orgs.GetValueOrDefault(j.OrganizationId, ""), j.Title, j.Description, j.EmploymentType, j.WorkArrangement, j.Location,
            j.AccessibilityInformation, accBy.TryGetValue(j.JobId, out var l) ? l : [], j.Status, j.PublishedAt, j.ExpiresAt, counts.GetValueOrDefault(j.JobId), applied.Contains(j.JobId),
            skillsBy.GetValueOrDefault(j.JobId, []), reactionCounts.GetValueOrDefault(j.JobId), commentCounts.GetValueOrDefault(j.JobId), repostCounts.GetValueOrDefault(j.JobId),
            myReactions.GetValueOrDefault(j.JobId), myReposts.Contains(j.JobId))).ToList();
    }
}
