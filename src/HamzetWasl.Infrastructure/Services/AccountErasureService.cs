using HamzetWasl.Application.Common;
using HamzetWasl.Application.Interfaces;
using HamzetWasl.Domain.Constants;
using HamzetWasl.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HamzetWasl.Infrastructure.Services;

/// <inheritdoc />
public sealed class AccountErasureService(
    HamzetWaslDbContext db,
    IFileStorage storage,
    StorageKeyProtector protector,
    IClock clock) : IAccountErasureService
{
    public const string DeletedDisplayName = "حساب محذوف";
    public const string DeletedOrganizationName = "مؤسسة محذوفة";

    public async Task EraseAsync(Guid userId, Action? withinTransaction = null, CancellationToken ct = default)
    {
        var account = await db.UserAccounts
            .Include(a => a.Role)
            .Include(a => a.UserProfile)
            .Include(a => a.AccessibilityProfile)
            .Include(a => a.VolunteerProfile).ThenInclude(v => v!.VerificationReviews).ThenInclude(r => r.VerificationEvidences)
            .Include(a => a.Organization).ThenInclude(o => o!.OrganizationDocuments)
            .FirstOrDefaultAsync(a => a.UserId == userId, ct)
            ?? throw AppException.NotFound("المستخدم غير موجود.");

        if (account.Role.RoleName == RoleNames.Admin)
        {
            throw AppException.Forbidden(ErrorCodes.Forbidden);
        }

        if (account.AccountStatus == AccountStatuses.Deleted)
        {
            throw AppException.Conflict(ErrorCodes.InvalidState, "الحساب محذوف بالفعل.");
        }

        var files = new List<string>();

        // Database steps share one transaction: a failure in the middle can never leave a
        // half-erased account. Files are deleted after the commit (storage is not transactional).
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        await EraseOwnContentAsync(userId, files, ct);
        await EraseSocialAsync(userId, files, ct);
        await EraseJobsAsync(userId, files, ct);
        await EraseHelpAsync(userId, files, ct);

        if (account.VolunteerProfile is not null) await EraseVolunteerAsync(account, files, ct);
        if (account.Organization is not null) await EraseOrganizationAsync(account.Organization, files, ct);

        if (account.AccessibilityProfile is not null) db.AccessibilityProfiles.Remove(account.AccessibilityProfile);
        await db.SaveChangesAsync(ct);
        // The accessibility profile points at a consent record, so consent goes after it.
        await db.ConsentRecords.Where(c => c.UserId == userId).ExecuteDeleteAsync(ct);

        await TombstoneAsync(account, files, ct);

        var pending = await db.DeletionRequests
            .Where(r => r.UserId == userId && r.Status == DeletionRequestStatuses.Pending).ToListAsync(ct);
        foreach (var request in pending)
        {
            request.Status = DeletionRequestStatuses.Completed;
            request.ResolvedAt = clock.UtcNow;
        }

        withinTransaction?.Invoke();
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        foreach (var key in files.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct())
        {
            try { await storage.DeleteAsync(key, ct); }
            catch (Exception) { /* Best-effort: a leftover file is bounded to this failure. */ }
        }
    }

    /// <summary>Things that only ever concerned this person.</summary>
    private async Task EraseOwnContentAsync(Guid userId, List<string> files, CancellationToken ct)
    {
        await db.UserTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Notifications.Where(n => n.RecipientId == userId).ExecuteDeleteAsync(ct);
        await db.EmailVerifications.Where(v => v.UserId == userId).ExecuteDeleteAsync(ct);
        await db.PhoneVerifications.Where(v => v.UserId == userId).ExecuteDeleteAsync(ct);
        await db.AssistantLogs.Where(l => l.UserId == userId).ExecuteDeleteAsync(ct);
        await db.PlaceReviews.Where(r => r.UserId == userId).ExecuteDeleteAsync(ct);
        await db.UserFollows.Where(f => f.FollowerId == userId || f.FollowedId == userId).ExecuteDeleteAsync(ct);
        await db.CommunityMemberships.Where(m => m.UserId == userId).ExecuteDeleteAsync(ct);

        await db.SosDeliveries
            .Where(d => db.EmergencyContacts.Any(c => c.ContactId == d.ContactId && c.OwnerUserId == userId) ||
                        db.SosAlerts.Any(a => a.AlertId == d.AlertId && a.UserId == userId))
            .ExecuteDeleteAsync(ct);
        await db.EmergencyContacts.Where(c => c.OwnerUserId == userId).ExecuteDeleteAsync(ct);
        await db.QuickPhrases.Where(c => c.OwnerUserId == userId).ExecuteDeleteAsync(ct);
        await db.SosAlerts.Where(a => a.UserId == userId).ExecuteDeleteAsync(ct);

        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM dbo.USER_INTEREST WHERE user_id = {userId}", ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM dbo.USER_SKILL WHERE user_id = {userId}", ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM dbo.EMPLOYMENT_PREFERENCE_ACCOMMODATION WHERE user_id = {userId}", ct);
        await db.EmploymentPreferences.Where(p => p.UserId == userId).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// The person's posts go with everything hanging on them (comments, reactions, reports,
    /// media). Their comments, reactions and reports on other people's posts go too.
    /// </summary>
    private async Task EraseSocialAsync(Guid userId, List<string> files, CancellationToken ct)
    {
        var postIds = await db.Posts.Where(p => p.AuthorId == userId).Select(p => p.PostId).ToListAsync(ct);

        var media = await db.PostMedia.Where(m => postIds.Contains(m.PostId))
            .Select(m => new { m.StorageKey, m.CaptionsStorageKey }).ToListAsync(ct);
        foreach (var m in media)
        {
            files.Add(m.StorageKey);
            if (m.CaptionsStorageKey is not null) files.Add(m.CaptionsStorageKey);
        }

        await db.ContentReports
            .Where(r => (r.PostId != null && postIds.Contains(r.PostId.Value)) ||
                        (r.CommentId != null &&
                         db.Comments.Any(c => c.CommentId == r.CommentId && (c.AuthorId == userId || postIds.Contains(c.PostId)))))
            .ExecuteDeleteAsync(ct);
        await db.Comments.Where(c => c.AuthorId == userId || postIds.Contains(c.PostId)).ExecuteDeleteAsync(ct);
        await db.PostReactions.Where(r => r.UserId == userId || postIds.Contains(r.PostId)).ExecuteDeleteAsync(ct);
        await db.PostReposts.Where(r => r.UserId == userId || postIds.Contains(r.PostId)).ExecuteDeleteAsync(ct);
        await db.PostMedia.Where(m => postIds.Contains(m.PostId)).ExecuteDeleteAsync(ct);
        await db.Posts.Where(p => p.AuthorId == userId).ExecuteDeleteAsync(ct);
    }

    private async Task EraseJobsAsync(Guid userId, List<string> files, CancellationToken ct)
    {
        await db.JobReactions.Where(r => r.UserId == userId).ExecuteDeleteAsync(ct);
        await db.JobComments.Where(c => c.AuthorId == userId).ExecuteDeleteAsync(ct);
        await db.JobReposts.Where(r => r.UserId == userId).ExecuteDeleteAsync(ct);

        var cvKeys = await db.JobApplications
            .Where(a => a.ApplicantId == userId && a.CvStorageKey != null)
            .Select(a => a.CvStorageKey!).ToListAsync(ct);
        files.AddRange(cvKeys);
        await db.ApplicationStatusChanges
            .Where(c => db.JobApplications.Any(a => a.ApplicationId == c.ApplicationId && a.ApplicantId == userId))
            .ExecuteDeleteAsync(ct);
        await db.JobApplications.Where(a => a.ApplicantId == userId).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// Help: open requests are cancelled and their voice note removed; pending offers are
    /// rejected. Requests, offers, messages and feedback other people took part in stay,
    /// attributed to the anonymous account.
    /// </summary>
    private async Task EraseHelpAsync(Guid userId, List<string> files, CancellationToken ct)
    {
        var requests = await db.HelpRequests.Where(r => r.RequesterId == userId).ToListAsync(ct);
        foreach (var request in requests)
        {
            if (request.VoiceStorageKey is not null)
            {
                files.Add(request.VoiceStorageKey);
                request.VoiceStorageKey = null;
            }

            if (request.Status is "open" or "accepted" or "in_progress") request.Status = "cancelled";
        }

        var openOffers = await db.HelpOffers.Where(o => o.VolunteerId == userId && (o.Status == "pending" || o.Status == "awaiting_confirmation")).ToListAsync(ct);
        foreach (var offer in openOffers) offer.Status = "rejected";

        // A pick still waiting for confirmation disappears with either side: the requester's request
        // is cancelled, and a deleted volunteer can never confirm, so the request goes back to open.
        var waiting = await db.HelpAssignments
            .Where(a => a.Status == "awaiting_volunteer" && (a.Offer.VolunteerId == userId || a.Request.RequesterId == userId))
            .ToListAsync(ct);
        db.HelpAssignments.RemoveRange(waiting);

        var audio = await db.HelpMessages.Where(m => m.SenderId == userId && m.AudioStorageKey != null).ToListAsync(ct);
        foreach (var message in audio)
        {
            files.Add(message.AudioStorageKey!);
            message.AudioStorageKey = null;
        }
    }

    private async Task EraseVolunteerAsync(HamzetWasl.Domain.Entities.UserAccount account, List<string> files, CancellationToken ct)
    {
        var volunteer = account.VolunteerProfile!;
        var userId = account.UserId;

        foreach (var evidence in volunteer.VerificationReviews.SelectMany(r => r.VerificationEvidences))
        {
            try { files.Add(protector.Unprotect(evidence.EncryptedStorageKey)); }
            catch (Exception) { /* Key corruption must not block the erasure. */ }
        }

        var reviewIds = volunteer.VerificationReviews.Select(r => r.ReviewId).ToList();
        var slotIds = volunteer.VerificationReviews
            .Where(r => r.InterviewSlotId.HasValue).Select(r => r.InterviewSlotId!.Value).ToList();
        if (slotIds.Count > 0)
        {
            await db.InterviewSlots.Where(s => slotIds.Contains(s.InterviewSlotId) && s.Status == InterviewSlotStatuses.Booked)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, InterviewSlotStatuses.Available), ct);
        }

        if (reviewIds.Count > 0)
        {
            await db.VerificationEvidences.Where(e => reviewIds.Contains(e.ReviewId)).ExecuteDeleteAsync(ct);
            await db.VerificationReviews.Where(r => reviewIds.Contains(r.ReviewId)).ExecuteDeleteAsync(ct);
        }

        await db.VolunteerSocialLinks.Where(l => l.VolunteerId == userId).ExecuteDeleteAsync(ct);
        await db.AvailabilitySlots.Where(s => s.VolunteerId == userId).ExecuteDeleteAsync(ct);
        await db.TrainingAttempts.Where(a => a.VolunteerId == userId).ExecuteDeleteAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM dbo.VOLUNTEER_SKILL WHERE volunteer_id = {userId}", ct);

        // Offers and assignments other people rely on point at this row, so it stays,
        // emptied of everything personal.
        volunteer.Introduction = null;
        volunteer.ExperienceNotes = null;
        volunteer.Latitude = null;
        volunteer.Longitude = null;
        volunteer.Governorate = null;
        volunteer.VerificationStatus = VerificationStatuses.Suspended;
    }

    private async Task EraseOrganizationAsync(HamzetWasl.Domain.Entities.Organization org, List<string> files, CancellationToken ct)
    {
        foreach (var doc in org.OrganizationDocuments)
        {
            if (!string.IsNullOrWhiteSpace(doc.StorageKey)) files.Add(doc.StorageKey);
        }

        if (!string.IsNullOrWhiteSpace(org.LogoStorageKey)) files.Add(org.LogoStorageKey);
        if (!string.IsNullOrWhiteSpace(org.CoverStorageKey)) files.Add(org.CoverStorageKey);

        await db.OrganizationDocuments.Where(d => d.OrganizationId == org.OrganizationId).ExecuteDeleteAsync(ct);
        await db.ShopProducts.Where(p => p.OrganizationId == org.OrganizationId).ExecuteDeleteAsync(ct);

        // Jobs and directory items have applications and inquiries from other people attached,
        // so they are closed and archived (gone from every public list) rather than removed.
        await db.Jobs.Where(j => j.OrganizationId == org.OrganizationId && j.Status != "closed")
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, "closed"), ct);
        await db.DirectoryItems.Where(i => i.OrganizationId == org.OrganizationId)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.PublicationStatus, "archived"), ct);

        org.Name = DeletedOrganizationName;
        org.Field = null;
        org.Description = null;
        org.Governorate = null;
        org.City = null;
        org.Website = null;
        org.ContactInformation = null;
        org.LogoStorageKey = null;
        org.CoverStorageKey = null;
        org.EmployeeCountRange = null;
        org.ApprovalStatus = OrganizationApprovalStatuses.Rejected;
    }

    /// <summary>Strips identity from the account row and locks the login for good.</summary>
    private async Task TombstoneAsync(HamzetWasl.Domain.Entities.UserAccount account, List<string> files, CancellationToken ct)
    {
        var userId = account.UserId;
        var anonymizedEmail = $"deleted-{userId:N}@deleted.local";

        account.Email = anonymizedEmail;
        account.EmailVerified = false;
        account.Phone = null;
        account.PhoneVerified = false;
        account.AccountStatus = AccountStatuses.Deleted;

        if (account.UserProfile is not null)
        {
            if (!string.IsNullOrWhiteSpace(account.UserProfile.AvatarStorageKey))
            {
                files.Add(account.UserProfile.AvatarStorageKey);
            }

            account.UserProfile.DisplayName = DeletedDisplayName;
            account.UserProfile.Bio = null;
            account.UserProfile.City = null;
            account.UserProfile.AvatarStorageKey = null;
            account.UserProfile.Visibility = "private";
        }

        var appUser = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (appUser is not null)
        {
            appUser.UserName = anonymizedEmail;
            appUser.NormalizedUserName = anonymizedEmail.ToUpperInvariant();
            appUser.Email = anonymizedEmail;
            appUser.NormalizedEmail = anonymizedEmail.ToUpperInvariant();
            appUser.EmailConfirmed = false;
            appUser.PhoneNumber = null;
            appUser.PhoneNumberConfirmed = false;
            appUser.PasswordHash = null;
            appUser.TwoFactorEnabled = false;
            appUser.SecurityStamp = Guid.NewGuid().ToString();
            appUser.LockoutEnabled = true;
            appUser.LockoutEnd = DateTimeOffset.MaxValue;
        }
    }
}
