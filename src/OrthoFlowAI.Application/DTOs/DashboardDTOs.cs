using System.ComponentModel.DataAnnotations;

namespace OrthoFlowAI.Application.DTOs;

public class DashboardResponse
{
    public int TotalPatients { get; set; }
    public int ActivePatients { get; set; }
    public int TodayAppointments { get; set; }
    public int UpcomingAppointments { get; set; }
    public int MissedAppointments { get; set; }
    // The API sends these under different names (see DashboardService); map them.
    [System.Text.Json.Serialization.JsonPropertyName("monthRevenue")]
    public decimal MonthlyRevenue { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("pendingPayments")]
    public decimal OutstandingBalance { get; set; }
    public int CompletedTreatments { get; set; }
    public double TreatmentCompletionRate { get; set; }
    public double? PatientSatisfaction { get; set; }
}

public class DashboardFilterRequest
{
    [MaxLength(50)]
    public string? BranchId { get; set; }

    public DateTime? DateFrom { get; set; }

    public DateTime? DateTo { get; set; }

    [MaxLength(50)]
    public string? DoctorId { get; set; }
}
