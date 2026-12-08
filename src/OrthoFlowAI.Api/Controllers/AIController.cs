using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Services;

namespace OrthoFlowAI.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
// Clinical team only: every call costs money and sends clinical text to the AI provider.
[Authorize(Roles = "SuperAdmin,ClinicOwner,Doctor")]
public class AIController : ControllerBase
{
    private readonly IAIService _aiService;
    private readonly ILogger<AIController> _logger;
    private readonly ApplicationDbContext _db;

    public AIController(IAIService aiService, ILogger<AIController> logger, ApplicationDbContext db)
    {
        _aiService = aiService;
        _logger = logger;
        _db = db;
    }

    /// <summary>
    /// Reviews one patient's file with AI: reads the visits, pain reports and appointments itself
    /// (this clinic's patients only) and sends them without anything that names the patient.
    /// </summary>
    [HttpPost("patients/{patientId}/analysis")]
    [ProducesResponseType(typeof(ApiResponse<PatientAnalysisResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AnalyzePatient(string patientId, [FromBody] PatientAnalysisRequest request)
    {
        // The clinic filter on the DbContext keeps other clinics' patients out (404).
        var patient = await _db.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.Id == patientId && !p.IsDeleted);
        if (patient is null)
            return NotFound(ApiResponse.FailResponse("Patient not found"));

        var visits = await _db.TreatmentVisits.AsNoTracking()
            .Where(v => v.PatientId == patientId && !v.IsDeleted)
            .OrderByDescending(v => v.VisitDate).Take(PatientCaseSummary.MaxVisits).ToListAsync();
        var pains = await _db.PainReports.AsNoTracking()
            .Where(r => r.PatientId == patientId && !r.IsDeleted)
            .OrderByDescending(r => r.ReportDate).Take(PatientCaseSummary.MaxPainReports).ToListAsync();
        var appointments = await _db.Appointments.AsNoTracking()
            .Where(a => a.PatientId == patientId && !a.IsDeleted).ToListAsync();

        var summary = PatientCaseSummary.Build(patient, visits, pains, appointments, DateTime.UtcNow);
        _logger.LogInformation("AI patient review requested for {PatientId}", patientId);

        var result = await _aiService.AnalyzePatientCaseAsync(summary, request.Language);
        if (!result.Success)
            return BadRequest(ApiResponse.FailResponse(result.Message));

        return Ok(ApiResponse<PatientAnalysisResponse>.SuccessResponse(new PatientAnalysisResponse
        {
            Analysis = result.Data!,
            SentToAi = summary,
            GeneratedAt = DateTime.UtcNow,
        }));
    }

    /// <summary>
    /// Generate an AI-powered treatment report
    /// </summary>
    [HttpPost("generate-report")]
    [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GenerateReport([FromBody] TreatmentReportRequest request)
    {
        _logger.LogInformation("Generating AI treatment report for patient: {PatientName}", request.PatientName);
        var result = await _aiService.GenerateTreatmentReportAsync(request);

        if (!result.Success)
        {
            return BadRequest(result);
        }

        return Ok(result);
    }

    /// <summary>
    /// Generate an AI-powered treatment summary
    /// </summary>
    [HttpPost("generate-summary")]
    [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GenerateSummary([FromBody] TreatmentSummaryRequest request)
    {
        _logger.LogInformation("Generating AI treatment summary for patient: {PatientId}", request.PatientId);
        var result = await _aiService.GenerateTreatmentSummaryAsync(request.PatientId, request.Visits);

        if (!result.Success)
        {
            return BadRequest(result);
        }

        return Ok(result);
    }

    /// <summary>
    /// Generate AI-powered treatment recommendations
    /// </summary>
    [HttpPost("generate-recommendations")]
    [ProducesResponseType(typeof(ApiResponse<List<string>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GenerateRecommendations([FromBody] RecommendationsRequest request)
    {
        _logger.LogInformation("Generating AI recommendations for patient profile");
        var result = await _aiService.GenerateRecommendationsAsync(request.PatientProfile, request.Language);

        if (!result.Success)
        {
            return BadRequest(result);
        }

        return Ok(result);
    }

    /// <summary>
    /// Clinical chat - ask AI clinical questions
    /// </summary>
    [HttpPost("chat")]
    [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ClinicalChat([FromBody] ClinicalChatRequest request)
    {
        var result = await _aiService.ClinicalChatAsync(request.Message, request.Language);
        return result.Success ? Ok(result) : BadRequest(result);
    }
}
