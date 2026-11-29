using HamzetWasl.Application.Common;
using HamzetWasl.Application.Contracts.Jobs;
using HamzetWasl.Application.Contracts.Match;

namespace HamzetWasl.Application.Interfaces;

public interface IJobService
{
    Task<PagedResult<JobDto>> SearchAsync(Guid? viewerId, string? q, string? employmentType, string? workArrangement, int page, int pageSize, CancellationToken ct = default, string? location = null, bool rank = false);
    Task<JobDto> GetAsync(Guid? viewerId, Guid jobId, CancellationToken ct = default);
    Task<JobDto> CreateAsync(Guid ownerUserId, CreateJobRequest r, CancellationToken ct = default);
    Task<IReadOnlyList<JobDto>> MineAsync(Guid ownerUserId, CancellationToken ct = default);
    Task<JobDto> UpdateAsync(Guid userId, bool isAdmin, Guid jobId, UpdateJobRequest r, CancellationToken ct = default);
    Task CloseAsync(Guid userId, bool isAdmin, Guid jobId, CancellationToken ct = default);
    Task ApplyAsync(Guid userId, Guid jobId, ApplyRequest r, CancellationToken ct = default);
    Task<IReadOnlyList<ApplicationDto>> MyApplicationsAsync(Guid userId, CancellationToken ct = default);
    Task<IReadOnlyList<ApplicationDto>> JobApplicationsAsync(Guid ownerUserId, Guid jobId, CancellationToken ct = default);
    Task<MatchDto> MatchAsync(Guid userId, Guid jobId, CancellationToken ct = default);
    Task<PagedResult<JobMatchDto>> MatchesAsync(Guid userId, int page, int pageSize, CancellationToken ct = default);
    Task ReactAsync(Guid userId, Guid jobId, string type, CancellationToken ct = default);
    Task UnreactAsync(Guid userId, Guid jobId, CancellationToken ct = default);
    Task<IReadOnlyList<JobCommentDto>> GetCommentsAsync(Guid jobId, CancellationToken ct = default);
    Task<JobCommentDto> AddCommentAsync(Guid userId, Guid jobId, string body, CancellationToken ct = default);
    Task DeleteCommentAsync(Guid userId, bool isAdmin, Guid commentId, CancellationToken ct = default);
    Task RepostAsync(Guid userId, Guid jobId, string? comment, CancellationToken ct = default);
    Task UnrepostAsync(Guid userId, Guid jobId, CancellationToken ct = default);
    Task ChangeStatusAsync(Guid ownerUserId, Guid applicationId, string status, CancellationToken ct = default);
}
