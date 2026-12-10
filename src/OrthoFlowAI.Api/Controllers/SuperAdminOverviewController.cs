using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Infrastructure.Services;

namespace OrthoFlowAI.Api.Controllers;

/// <summary>The site owner follows every clinic from here. It only reads, and no answer names a patient.</summary>
[ApiController]
[Route("api/super-admin")]
[Authorize(Roles = "SuperAdmin")]
public class SuperAdminOverviewController(SystemOverviewService overview) : ControllerBase
{
    /// <summary>Today in all the clinics, and the clinics that need attention.</summary>
    [HttpGet("overview")]
    public async Task<IActionResult> Overview(CancellationToken ct) =>
        Ok(ApiResponse<SystemOverview>.SuccessResponse(await overview.OverviewAsync(ct)));

    /// <summary>Money and appointments by month, of one clinic or all.</summary>
    [HttpGet("charts")]
    public async Task<IActionResult> Charts([FromQuery] string? clinicId, CancellationToken ct) =>
        Ok(ApiResponse<SystemCharts>.SuccessResponse(await overview.ChartsAsync(clinicId, ct)));

    /// <summary>Who did what, in every clinic or one.</summary>
    [HttpGet("activity")]
    public async Task<IActionResult> Activity([FromQuery] string? clinicId, [FromQuery] ActivityLogFilter filter, CancellationToken ct) =>
        Ok(ApiResponse<ActivityLogPage>.SuccessResponse(await overview.ActivityAsync(clinicId, filter, ct)));

    /// <summary>One clinic from the inside: its day, its team and its subscription.</summary>
    [HttpGet("clinics/{id}/inside")]
    public async Task<IActionResult> Inside(string id, [FromServices] SubscriptionPaymentService payments, CancellationToken ct)
    {
        if (await overview.InsideAsync(id, ct) is not { } inside) return NotFound(ApiResponse.FailResponse("Clinic not found"));
        inside.Payments = await payments.HistoryAsync(id, 50, ct);
        return Ok(ApiResponse<ClinicInside>.SuccessResponse(inside));
    }
}
