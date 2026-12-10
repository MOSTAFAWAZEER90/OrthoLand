using OrthoFlowAI.Domain.Enums;

namespace OrthoFlowAI.Web.Components.Shared;

/// <summary>The same colour for the same appointment status on every page.</summary>
public static class AppointmentLook
{
    public static string Status(AppointmentStatus status) => status switch
    {
        AppointmentStatus.Scheduled or AppointmentStatus.InProgress => "background:var(--info-light);color:var(--info);font-weight:600;",
        AppointmentStatus.Confirmed => "background:rgba(14,116,144,0.12);color:var(--accent-primary);font-weight:600;",
        AppointmentStatus.Completed => "background:var(--success-light);color:var(--success);font-weight:600;",
        AppointmentStatus.Cancelled => "background:var(--danger-light);color:var(--danger);font-weight:600;",
        AppointmentStatus.NoShow or AppointmentStatus.Rescheduled => "background:var(--warning-light);color:var(--warning);font-weight:600;",
        _ => "background:var(--bg-tertiary);font-weight:600;",
    };
}
