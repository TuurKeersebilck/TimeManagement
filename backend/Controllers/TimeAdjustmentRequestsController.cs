using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using TimeManagementBackend.Models;
using TimeManagementBackend.Models.DTOs;
using TimeManagementBackend.Services;

namespace TimeManagementBackend.Controllers;

[ApiController]
[Route("api/[controller]")]
public class TimeAdjustmentRequestsController(
    ITimeAdjustmentRequestService service,
    IConfiguration configuration,
    UserManager<User> userManager) : ApiControllerBase(userManager)
{
    private readonly string _appUrl = configuration["AppUrl"] ?? "http://localhost:5173";

    [HttpPost]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    public async Task<ActionResult<AdjustmentRequestDto>> Create(
        [FromBody] CreateAdjustmentRequestDto dto,
        CancellationToken ct)
    {
        var user = await GetCurrentUserAsync();
        if (user == null) return Unauthorized();

        var result = await service.CreateRequestAsync(user.Id, dto, _appUrl, ct);
        return Ok(result);
    }

    [HttpGet("mine")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    public async Task<ActionResult<IEnumerable<AdjustmentRequestDto>>> GetMine(CancellationToken ct)
    {
        var user = await GetCurrentUserAsync();
        if (user == null) return Unauthorized();

        return Ok(await service.GetUserRequestsAsync(user.Id, ct));
    }

    [HttpGet]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = "Admin")]
    public async Task<ActionResult<IEnumerable<AdjustmentRequestDto>>> GetAll(CancellationToken ct)
    {
        return Ok(await service.GetAllRequestsAsync(ct));
    }

    [HttpPost("{id:int}/approve")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = "Admin")]
    public async Task<IActionResult> ApproveById(int id, CancellationToken ct)
    {
        var admin = await GetCurrentUserAsync();
        if (admin == null) return Unauthorized();

        await service.ApproveByIdAsync(id, admin.Id, ct);
        return NoContent();
    }

    /// <summary>
    /// Admin replaces an employee's sessions for one day directly — no request/approval step.
    /// Recorded as an approved adjustment request flagged as an admin edit, for the history.
    /// </summary>
    [HttpPost("admin-edit")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = "Admin")]
    public async Task<IActionResult> EditDayAsAdmin([FromBody] AdminEditDayDto dto, CancellationToken ct)
    {
        var admin = await GetCurrentUserAsync();
        if (admin == null) return Unauthorized();

        await service.EditDayAsAdminAsync(dto, admin.Id, ct);
        return NoContent();
    }

    [HttpPost("{id:int}/reject")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = "Admin")]
    public async Task<IActionResult> Reject(int id, CancellationToken ct)
    {
        var admin = await GetCurrentUserAsync();
        if (admin == null) return Unauthorized();

        await service.RejectAsync(id, admin.Id, ct);
        return NoContent();
    }

    /// <summary>
    /// The request behind an emailed link, for the confirmation page in the app. Reads only; a POST
    /// so the token travels in the body. No authentication: the token itself is the credential.
    /// </summary>
    [HttpPost("email-approval/preview")]
    [AllowAnonymous]
    public async Task<ActionResult<AdjustmentApprovalPreviewDto>> PreviewEmailApproval(
        [FromBody] AdjustmentApprovalTokenDto dto, CancellationToken ct)
        => Ok(await service.GetApprovalPreviewAsync(dto.Token, ct));

    /// <summary>The Approve button on the confirmation page. The token itself is the credential.</summary>
    [HttpPost("email-approval")]
    [AllowAnonymous]
    public async Task<IActionResult> ApproveByEmail([FromBody] AdjustmentApprovalTokenDto dto, CancellationToken ct)
    {
        await service.ApproveByTokenAsync(dto.Token, ct);
        return NoContent();
    }

    /// <summary>
    /// The link in emails sent before the confirmation page existed (valid for 30 days). Only sends
    /// the browser on to that page: a GET must never approve, since mail scanners open every link.
    /// </summary>
    [HttpGet("approve/{token}")]
    [AllowAnonymous]
    public IActionResult RedirectOldApprovalLink(string token)
        => Redirect(TimeAdjustmentRequestService.BuildReviewLink(_appUrl, token));
}
