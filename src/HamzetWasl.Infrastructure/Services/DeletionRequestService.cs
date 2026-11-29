using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Profile;
using HamzetWasl.Application.Interfaces;
using HamzetWasl.Domain.Constants;
using HamzetWasl.Domain.Entities;
using HamzetWasl.Infrastructure.Persistence;
using HamzetWasl.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HamzetWasl.Infrastructure.Services;

/// <summary>
/// Writes the requester-side half of the account deletion flow. The admin side
/// (<c>AdminService.GetDeletionRequestsAsync</c> / <c>ResolveDeletionRequestAsync</c>)
/// already reads and resolves these rows.
/// </summary>
public sealed class DeletionRequestService(
    HamzetWaslDbContext db,
    IClock clock,
    IAccountErasureService erasure,
    UserManager<AppUser> users) : IDeletionRequestService
{
    public async Task DeleteOwnAccountAsync(Guid userId, string? password, CancellationToken ct = default)
    {
        var account = await db.UserAccounts.Include(a => a.Role).FirstOrDefaultAsync(a => a.UserId == userId, ct)
                      ?? throw AppException.NotFound("المستخدم غير موجود.");

        if (account.Role.RoleName == RoleNames.Admin)
        {
            throw AppException.Forbidden();
        }

        var appUser = await users.FindByIdAsync(userId.ToString());
        if (appUser is not null && await users.HasPasswordAsync(appUser))
        {
            if (string.IsNullOrEmpty(password) || !await users.CheckPasswordAsync(appUser, password))
            {
                if (!string.IsNullOrEmpty(password)) await users.AccessFailedAsync(appUser);
                throw new AppException(401, ErrorCodes.InvalidCredentials);
            }
        }

        var now = clock.UtcNow;
        await erasure.EraseAsync(userId, () => db.AdminAudits.Add(new AdminAudit
        {
            AuditId = Guid.NewGuid(),
            ActorUserId = userId,
            Action = AdminActions.DeleteOwnAccount,
            TargetType = "user_account",
            TargetId = userId,
            Outcome = AuditOutcomes.Success,
            OccurredAt = now
        }), ct);
    }

    public async Task<DeletionRequestResponse> RequestAsync(Guid userId, CancellationToken ct = default)
    {
        // One pending request per user: the mobile screen can be retried safely
        // and the admin queue never contains duplicates for the same account.
        var hasPending = await db.DeletionRequests
            .AnyAsync(r => r.UserId == userId && r.Status == DeletionRequestStatuses.Pending, ct);

        if (hasPending)
        {
            throw AppException.Conflict(ErrorCodes.DeletionRequestAlreadyPending);
        }

        var request = new DeletionRequest
        {
            // The schema default is NEWSEQUENTIALID; assigning explicitly keeps this
            // service consistent with the other services that create rows.
            DeletionRequestId = Guid.NewGuid(),
            UserId = userId,
            Status = DeletionRequestStatuses.Pending,
            RequestedAt = clock.UtcNow
        };

        db.DeletionRequests.Add(request);
        await db.SaveChangesAsync(ct);

        return new DeletionRequestResponse(
            request.DeletionRequestId,
            request.Status,
            request.RequestedAt);
    }
}
