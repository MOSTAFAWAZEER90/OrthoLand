using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Infrastructure.Services;

namespace OrthoFlowAI.Api.Controllers;

/// <summary>
/// The clinic's activity log: who created, changed, deleted or opened what. Only the
/// clinic owner reads it (a super admin may pass a clinicId). One clinic never sees another's.
/// </summary>
[ApiController]
[Route("api/activity")]
[Authorize(Roles = "ClinicOwner,SuperAdmin")]
public class ActivityLogController : ControllerBase
{
    private readonly ActivityLogService _activity;

    public ActivityLogController(ActivityLogService activity) => _activity = activity;

    /// <summary>The caller's clinic; only a super admin without a clinic may name one.</summary>
    private string? ClinicFor(string? requested)
    {
        var own = HttpContext.Items["ClinicId"]?.ToString();
        if (!string.IsNullOrEmpty(own)) return own;
        return User.IsInRole("SuperAdmin") && !string.IsNullOrWhiteSpace(requested) ? requested : null;
    }

    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<ActivityLogPage>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Get([FromQuery] ActivityLogFilter filter, [FromQuery] string? clinicId, CancellationToken ct)
    {
        var clinic = ClinicFor(clinicId);
        if (clinic is null) return BadRequest(ApiResponse.FailResponse("No clinic selected."));
        return Ok(ApiResponse<ActivityLogPage>.SuccessResponse(await _activity.GetAsync(clinic, filter, ct)));
    }

    [HttpGet("users")]
    [ProducesResponseType(typeof(ApiResponse<List<ActivityUser>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Users([FromQuery] string? clinicId, CancellationToken ct)
    {
        var clinic = ClinicFor(clinicId);
        if (clinic is null) return BadRequest(ApiResponse.FailResponse("No clinic selected."));
        return Ok(ApiResponse<List<ActivityUser>>.SuccessResponse(await _activity.GetUsersAsync(clinic, ct)));
    }
}
