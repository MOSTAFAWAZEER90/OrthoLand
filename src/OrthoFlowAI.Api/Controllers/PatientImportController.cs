using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Infrastructure.Imports;

namespace OrthoFlowAI.Api.Controllers;

/// <summary>Moving a clinic's patients in from Excel: read and check the file, then save what the clinic confirmed.</summary>
[ApiController]
[Route("api/patient-import")]
[Authorize(Roles = "ClinicOwner,Doctor,Receptionist")]
public class PatientImportController(PatientImport import) : ControllerBase
{
    public const int MaxFileBytes = 5 * 1024 * 1024;

    private string ClinicId => HttpContext.Items["ClinicId"]?.ToString() is { Length: > 0 } id ? id : throw new UnauthorizedAccessException();

    [HttpGet("template")]
    public IActionResult Template([FromQuery] bool arabic = true) =>
        File(PatientImport.Template(arabic), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "patients.xlsx");

    /// <summary>Reads the file and says what would be saved. Saves nothing.</summary>
    [HttpPost("preview")]
    [RequestSizeLimit(MaxFileBytes + 64 * 1024)]
    public async Task<IActionResult> Preview(IFormFile file, CancellationToken ct)
    {
        if (file.Length > MaxFileBytes) return BadRequest(ApiResponse.FailResponse("The file is too big."));
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        try
        {
            return Ok(ApiResponse<PatientImportPreview>.SuccessResponse(await import.PreviewAsync(buffer.ToArray(), ClinicId, ct)));
        }
        catch (SpreadsheetException ex)
        {
            return BadRequest(ApiResponse.FailResponse(ex.Message));
        }
    }

    [HttpPost]
    public async Task<IActionResult> Save([FromBody] PatientImportRequest request, CancellationToken ct)
    {
        try
        {
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
            return Ok(ApiResponse<PatientImportResult>.SuccessResponse(await import.SaveAsync(request, ClinicId, userId, ct)));
        }
        catch (SpreadsheetException ex)
        {
            return BadRequest(ApiResponse.FailResponse(ex.Message));
        }
    }
}
