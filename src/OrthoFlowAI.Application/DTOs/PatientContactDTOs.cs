using System.ComponentModel.DataAnnotations;

namespace OrthoFlowAI.Application.DTOs;

/// <summary>What a patient sent from their own portal: messages, pain reports and emergencies.</summary>
public class PatientContactResponse
{
    /// <summary>False when the patient has no portal login yet, so nobody could read a reply.</summary>
    public bool HasAccount { get; set; }
    public List<PatientContactMessage> Messages { get; set; } = new();
    public List<PortalPainReportResponse> PainReports { get; set; } = new();
    public List<PatientEmergency> Emergencies { get; set; } = new();
}

public class PatientContactMessage
{
    public string Id { get; set; } = string.Empty;
    public bool FromPatient { get; set; }
    public string SenderName { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}

public class PatientEmergency : PortalEmergencyResponse
{
    public DateTime? ResolvedAt { get; set; }
}

public class StaffMessageRequest
{
    [Required]
    [MaxLength(2000)]
    public string Message { get; set; } = string.Empty;
}
