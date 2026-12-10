using System.ComponentModel.DataAnnotations;

namespace OrthoFlowAI.Application.DTOs;

public class PatientFileRequestsPage
{
    /// <summary>What other doctors type to send this clinic a request.</summary>
    public string ClinicCode { get; set; } = "";
    public List<PatientFileRequestRow> Incoming { get; set; } = new();
    public List<PatientFileRequestRow> Outgoing { get; set; } = new();
}

public class PatientFileRequestRow
{
    public string Id { get; set; } = "";
    /// <summary>The other side's clinic.</summary>
    public string ClinicName { get; set; } = "";
    public string RequesterName { get; set; } = "";
    public string PatientName { get; set; } = "";
    public string PatientPhone { get; set; } = "";
    public string? Reason { get; set; }
    public string Status { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public string? DeclineReason { get; set; }
    /// <summary>The received file, for the asking clinic only.</summary>
    public string? ImportedPatientId { get; set; }
    /// <summary>This clinic's patients that look like the one asked for; the source clinic only.</summary>
    public List<FileRequestCandidate> Candidates { get; set; } = new();
}

public class FileRequestCandidate
{
    public string PatientId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Phone { get; set; }
    public bool SamePhone { get; set; }
}

/// <summary>What exactly would leave the clinic, shown before approving.</summary>
public class FileSharePreview
{
    public string PatientName { get; set; } = "";
    public string? Phone { get; set; }
    public bool SamePhone { get; set; }
    public int Visits { get; set; }
    public int Photos { get; set; }
    public int Documents { get; set; }
}

public class CreatePatientFileRequest
{
    [Required(ErrorMessage = "Type the other clinic's code."), MaxLength(20)]
    public string ClinicCode { get; set; } = "";
    [Required(ErrorMessage = "Type the patient's name."), MaxLength(200)]
    public string PatientName { get; set; } = "";
    [Required(ErrorMessage = "Type the patient's mobile number."), MaxLength(50)]
    public string PatientPhone { get; set; } = "";
    [MaxLength(500)] public string? Reason { get; set; }
    /// <summary>The patient asked for, or agreed to, the transfer.</summary>
    public bool PatientAgreed { get; set; }
}

public class ApprovePatientFileRequest
{
    [Required] public string PatientId { get; set; } = "";
    public bool PatientAgreed { get; set; }
}

public class DeclinePatientFileRequest
{
    [MaxLength(500)] public string? Reason { get; set; }
}

public class ReceivePatientFileRequest
{
    /// <summary>Add to this patient of mine instead of creating a new file.</summary>
    public string? ExistingPatientId { get; set; }
}
