using OrthoFlowAI.Domain.Common;

namespace OrthoFlowAI.Domain.Entities;

/// <summary>
/// A clinic's own WhatsApp Business connection and which automatic patient messages it
/// wants. One row per clinic; a clinic without a row uses the defaults below.
/// </summary>
public class ClinicMessagingSettings : TenantEntity
{
    // ---- WhatsApp Business (Meta Cloud API) ----
    public bool WhatsAppEnabled { get; set; }
    public string? WhatsAppPhoneNumberId { get; set; }
    public string? WhatsAppBusinessAccountId { get; set; }
    /// <summary>The number patients see, for display only (e.g. +20 100 000 0000).</summary>
    public string? WhatsAppDisplayNumber { get; set; }
    /// <summary>Access token, encrypted. Never returned by the API.</summary>
    public string? WhatsAppAccessTokenEncrypted { get; set; }

    /// <summary>Approved Meta template names (empty = send as plain text).</summary>
    public string? AppointmentReminderTemplate { get; set; }
    public string? InstallmentDueSoonTemplate { get; set; }
    public string? InstallmentOverdueTemplate { get; set; }
    public string? PaymentReceivedTemplate { get; set; }

    public DateTime? LastTestAt { get; set; }
    public bool? LastTestSucceeded { get; set; }
    public string? LastTestMessage { get; set; }

    // ---- Automatic patient messages ----
    public bool AppointmentReminder7Days { get; set; }
    public bool AppointmentReminder3Days { get; set; }
    public bool AppointmentReminder1Day { get; set; } = true;
    public bool AppointmentReminder2Hours { get; set; } = true;
    public bool InstallmentReminders { get; set; } = true;
    /// <summary>Off by default: it relies on reception marking attended visits, or patients who came get "you missed it".</summary>
    public bool MissedAppointmentFollowUp { get; set; }
    public bool BirthdayGreetings { get; set; } = true;
    public bool WeeklyTreatmentTips { get; set; }
    public bool MonthlyProgressReport { get; set; }
}
