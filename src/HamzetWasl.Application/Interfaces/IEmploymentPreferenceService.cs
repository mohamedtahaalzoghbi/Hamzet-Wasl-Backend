using HamzetWasl.Application.Contracts.Employment;

namespace HamzetWasl.Application.Interfaces;

public interface IEmploymentPreferenceService
{
    Task<EmploymentPreferenceDto> GetAsync(Guid userId, CancellationToken ct = default);
    Task<EmploymentPreferenceDto> UpsertAsync(Guid userId, UpsertEmploymentPreferenceRequest request, CancellationToken ct = default);
    Task DeleteAsync(Guid userId, CancellationToken ct = default);
}
