using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Common;

namespace OrthoFlowAI.Infrastructure.Services;

public interface IAIService
{
    Task<ApiResponse<string>> GenerateTreatmentReportAsync(TreatmentReportRequest request);
    Task<ApiResponse<string>> GenerateTreatmentSummaryAsync(string patientId, List<TreatmentVisitData> visits);
    Task<ApiResponse<string>> AnalyzePainReportAsync(string patientId, List<PainReportData> reports);
    Task<ApiResponse<List<string>>> GenerateRecommendationsAsync(string patientProfile, string? language = null);
    Task<ApiResponse<string>> ClinicalChatAsync(string question, string? language = null);
    /// <summary>Reads a patient's case (built by PatientCaseSummary, nothing that names the patient) and advises the orthodontist.</summary>
    Task<ApiResponse<string>> AnalyzePatientCaseAsync(string caseSummary, string? language = null);
    Task<ApiResponse<string>> GenerateClinicalNotesAsync(string appointmentId, ClinicalNotesRequest request);
}
