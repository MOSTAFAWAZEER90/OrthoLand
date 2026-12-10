using OrthoFlowAI.Domain.Common;

namespace OrthoFlowAI.Domain.Entities;

public enum PatientFileRequestStatus
{
    Pending,
    Approved,
    Declined,
    Cancelled,
    Received,
    Expired,
}

/// <summary>
/// A doctor asking another clinic for one patient's file. It links two clinics, so it is not a
/// <see cref="TenantEntity"/>: no automatic clinic filter applies and every query must name the clinic.
/// </summary>
public class PatientFileRequest : BaseEntity
{
    /// <summary>The clinic asking for the file.</summary>
    public string RequesterClinicId { get; set; } = string.Empty;
    public string RequesterUserId { get; set; } = string.Empty;
    public string RequesterName { get; set; } = string.Empty;

    /// <summary>The clinic that has the file.</summary>
    public string SourceClinicId { get; set; } = string.Empty;

    public string PatientName { get; set; } = string.Empty;
    public string PatientPhone { get; set; } = string.Empty;
    public string? Reason { get; set; }

    public PatientFileRequestStatus Status { get; set; } = PatientFileRequestStatus.Pending;
    /// <summary>Last day to answer; after approval, last day to receive.</summary>
    public DateTime ExpiresAt { get; set; }
    public string? DecidedByUserId { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DeclineReason { get; set; }
    /// <summary>The one patient the source clinic agreed to share.</summary>
    public string? SourcePatientId { get; set; }
    public DateTime? ReceivedAt { get; set; }
    /// <summary>The new (or completed) file in the asking clinic.</summary>
    public string? ImportedPatientId { get; set; }
}
