using TimeManagementBackend.Models.DTOs;

namespace TimeManagementBackend.Services;

public interface ITimeAdjustmentRequestService
{
    Task<AdjustmentRequestDto> CreateRequestAsync(string userId, CreateAdjustmentRequestDto dto, string appUrl, CancellationToken ct = default);
    Task<IEnumerable<AdjustmentRequestDto>> GetAllRequestsAsync(CancellationToken ct = default);
    Task<IEnumerable<AdjustmentRequestDto>> GetUserRequestsAsync(string userId, CancellationToken ct = default);
    /// <summary>What the page behind the emailed link shows. Changes nothing.</summary>
    Task<AdjustmentApprovalPreviewDto> GetApprovalPreviewAsync(string rawToken, CancellationToken ct = default);

    /// <summary>Approves with the emailed token as the credential, once.</summary>
    Task ApproveByTokenAsync(string rawToken, CancellationToken ct = default);

    Task ApproveByIdAsync(int requestId, string adminUserId, CancellationToken ct = default);
    Task RejectAsync(int requestId, string adminUserId, CancellationToken ct = default);
    Task EditDayAsAdminAsync(AdminEditDayDto dto, string adminUserId, CancellationToken ct = default);
}
