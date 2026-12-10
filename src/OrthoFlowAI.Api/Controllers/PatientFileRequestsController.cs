using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrthoFlowAI.Api.Services;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Common;

namespace OrthoFlowAI.Api.Controllers;

/// <summary>Asking another clinic's doctor for a patient's file, and answering such requests.</summary>
[ApiController]
[Route("api/patient-file-requests")]
[Authorize(Roles = "ClinicOwner,Doctor")]
public class PatientFileRequestsController(PatientFileExchange exchange) : ControllerBase
{
    private FileExchangeUser Me => new(
        User.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new UnauthorizedAccessException(),
        HttpContext.Items["ClinicId"]?.ToString() is { Length: > 0 } clinic ? clinic : throw new UnauthorizedAccessException(),
        User.IsInRole("ClinicOwner"));

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        Ok(ApiResponse<PatientFileRequestsPage>.SuccessResponse(await exchange.GetAsync(Me, ct)));

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreatePatientFileRequest request, CancellationToken ct) =>
        Answer(await exchange.CreateAsync(Me, request, ct));

    /// <summary>A new code for this clinic; the old one stops working.</summary>
    [HttpPost("code")]
    [Authorize(Roles = "ClinicOwner")]
    public async Task<IActionResult> NewCode(CancellationToken ct) =>
        Ok(ApiResponse<string>.SuccessResponse(await exchange.NewCodeAsync(Me.ClinicId, ct)));

    [HttpPost("{id}/cancel")]
    public async Task<IActionResult> Cancel(string id, CancellationToken ct) => Answer(await exchange.CancelAsync(Me, id, ct));

    [HttpGet("{id}/preview")]
    public async Task<IActionResult> Preview(string id, [FromQuery] string patientId, CancellationToken ct) =>
        Answer(await exchange.PreviewAsync(Me, id, patientId, ct));

    [HttpPost("{id}/approve")]
    public async Task<IActionResult> Approve(string id, [FromBody] ApprovePatientFileRequest request, CancellationToken ct) =>
        Answer(await exchange.ApproveAsync(Me, id, request, ct));

    [HttpPost("{id}/decline")]
    public async Task<IActionResult> Decline(string id, [FromBody] DeclinePatientFileRequest request, CancellationToken ct) =>
        Answer(await exchange.DeclineAsync(Me, id, request.Reason, ct));

    [HttpPost("{id}/receive")]
    public async Task<IActionResult> Receive(string id, [FromBody] ReceivePatientFileRequest request, CancellationToken ct) =>
        Answer(await exchange.ReceiveAsync(Me, id, request.ExistingPatientId, ct));

    private IActionResult Answer<T>(ApiResponse<T> result) => result.Success ? Ok(result) : BadRequest(result);
}
