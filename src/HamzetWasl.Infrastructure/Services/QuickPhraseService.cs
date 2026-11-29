using HamzetWasl.Application.Common;
using HamzetWasl.Application.Interfaces;
using HamzetWasl.Domain.Entities;
using HamzetWasl.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HamzetWasl.Infrastructure.Services;

public sealed class QuickPhraseService(HamzetWaslDbContext db, IClock clock) : IQuickPhraseService
{
    private const int MaxPerUser = 50;

    public async Task<IReadOnlyList<QuickPhraseDto>> ListAsync(Guid userId, CancellationToken ct = default) =>
        (await db.QuickPhrases.Where(p => p.OwnerUserId == userId).OrderByDescending(p => p.CreatedAt).ToListAsync(ct))
        .Select(p => new QuickPhraseDto(p.PhraseId, p.PhraseText, p.CreatedAt)).ToList();

    public async Task<QuickPhraseDto> AddAsync(Guid userId, string text, CancellationToken ct = default)
    {
        text = (text ?? string.Empty).Trim();
        if (text.Length is 0 or > 300)
            throw AppException.Validation(new Dictionary<string, string[]> { ["text"] = ["العبارة مطلوبة وبحد أقصى 300 حرف."] });
        if (await db.QuickPhrases.CountAsync(p => p.OwnerUserId == userId, ct) >= MaxPerUser)
            throw new AppException(409, ErrorCodes.Conflict, "وصلت للحد الأقصى من العبارات المحفوظة.");
        var row = new QuickPhrase { PhraseId = Guid.NewGuid(), OwnerUserId = userId, PhraseText = text, CreatedAt = clock.UtcNow };
        db.QuickPhrases.Add(row);
        await db.SaveChangesAsync(ct);
        return new QuickPhraseDto(row.PhraseId, row.PhraseText, row.CreatedAt);
    }

    public async Task DeleteAsync(Guid userId, Guid phraseId, CancellationToken ct = default)
    {
        var row = await db.QuickPhrases.FirstOrDefaultAsync(p => p.PhraseId == phraseId && p.OwnerUserId == userId, ct) ?? throw AppException.NotFound();
        db.QuickPhrases.Remove(row);
        await db.SaveChangesAsync(ct);
    }
}
