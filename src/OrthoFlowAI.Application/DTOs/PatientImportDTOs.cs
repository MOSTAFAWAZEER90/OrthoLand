using OrthoFlowAI.Domain.Enums;

namespace OrthoFlowAI.Application.DTOs;

/// <summary>One patient read from an uploaded Excel or CSV file, shown for review before anything is saved.</summary>
public class PatientImportRow
{
    /// <summary>The line in the file, so the user can find it.</summary>
    public int Line { get; set; }
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public DateTime? DateOfBirth { get; set; }
    public Gender? Gender { get; set; }
    public string? Address { get; set; }
    public string? City { get; set; }
    public string? Diagnosis { get; set; }
    public TreatmentType? TreatmentType { get; set; }
    public DateTime? TreatmentStartDate { get; set; }
    public decimal TotalTreatmentCost { get; set; }
    public decimal AmountPaid { get; set; }
    public string? Notes { get; set; }

    /// <summary>Why this row can't be saved (English texts, translated on screen).</summary>
    public List<string> Problems { get; set; } = new();
    /// <summary>Worth a look, but may be saved.</summary>
    public List<string> Warnings { get; set; } = new();
    /// <summary>Probably in the clinic already.</summary>
    public bool Duplicate { get; set; }
}

public class PatientImportPreview
{
    public List<PatientImportRow> Rows { get; set; } = new();
    /// <summary>Headings in the file that match nothing here, so nobody thinks they were saved.</summary>
    public List<string> IgnoredColumns { get; set; } = new();
}

public class PatientImportRequest
{
    public List<PatientImportRow> Rows { get; set; } = new();
    public string? AssignedDoctorId { get; set; }
}

public class PatientImportResult
{
    public int Saved { get; set; }
    public List<PatientImportRow> Refused { get; set; } = new();
}
