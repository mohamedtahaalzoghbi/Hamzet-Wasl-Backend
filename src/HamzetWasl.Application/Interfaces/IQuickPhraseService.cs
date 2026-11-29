namespace HamzetWasl.Application.Interfaces;

public sealed record QuickPhraseDto(Guid PhraseId, string Text, DateTime CreatedAt);

public interface IQuickPhraseService
{
    Task<IReadOnlyList<QuickPhraseDto>> ListAsync(Guid userId, CancellationToken ct = default);
    Task<QuickPhraseDto> AddAsync(Guid userId, string text, CancellationToken ct = default);
    Task DeleteAsync(Guid userId, Guid phraseId, CancellationToken ct = default);
}
