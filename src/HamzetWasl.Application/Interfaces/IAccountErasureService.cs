namespace HamzetWasl.Application.Interfaces;

/// <summary>
/// Permanently erases an account. One code path serves the user's own deletion, the admin's
/// deletion and the approval of a deletion request, so all three behave the same.
/// </summary>
public interface IAccountErasureService
{
    /// <summary>
    /// Erases the account in one transaction. Personal data and content that is clearly the
    /// person's own is deleted; what other people depend on stays, attributed to an
    /// anonymous "deleted account". The account row itself stays as that anonymous
    /// tombstone with status <c>deleted</c>, so no foreign key is orphaned. Irreversible.
    /// <paramref name="withinTransaction"/> runs before the commit so the caller can add its
    /// own rows (audit, request status) atomically with the erasure.
    /// Throws 403 for an admin account and 409 when the account is already deleted.
    /// </summary>
    Task EraseAsync(Guid userId, Action? withinTransaction = null, CancellationToken ct = default);
}
