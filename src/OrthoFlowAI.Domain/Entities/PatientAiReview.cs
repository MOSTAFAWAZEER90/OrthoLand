using OrthoFlowAI.Domain.Common;

namespace OrthoFlowAI.Domain.Entities;

/// <summary>A saved AI review of a patient's file, so it can be read again without paying for a new one.</summary>
public class PatientAiReview : TenantEntity
{
    public string PatientId { get; set; } = string.Empty;
    /// <summary>The AI's answer.</summary>
    public string Analysis { get; set; } = string.Empty;
    /// <summary>Exactly what was sent to the AI (no name or contact details).</summary>
    public string SentToAi { get; set; } = string.Empty;
    public string? Language { get; set; }
    public string? Model { get; set; }
    /// <summary>The user who asked for it.</summary>
    public string? RequestedByUserId { get; set; }

    public Patient Patient { get; set; } = null!;
}
