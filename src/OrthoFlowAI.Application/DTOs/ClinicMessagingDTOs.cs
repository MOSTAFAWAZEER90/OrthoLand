namespace OrthoFlowAI.Application.DTOs;

/// <summary>A clinic's WhatsApp connection and automatic messages. The access token is never returned.</summary>
public class ClinicMessagingSettingsResponse
{
    public bool WhatsAppEnabled { get; set; }
    public string? WhatsAppPhoneNumberId { get; set; }
    public string? WhatsAppBusinessAccountId { get; set; }
    public string? WhatsAppDisplayNumber { get; set; }
    /// <summary>True when an access token is stored (the token itself stays on the server).</summary>
    public bool HasAccessToken { get; set; }
    /// <summary>True when the clinic's own number will be used to send.</summary>
    public bool IsConnected { get; set; }
    /// <summary>True when the site has a shared WhatsApp provider used for clinics without their own number.</summary>
    public bool SiteProviderAvailable { get; set; }

    public string? AppointmentReminderTemplate { get; set; }
    public string? InstallmentDueSoonTemplate { get; set; }
    public string? InstallmentOverdueTemplate { get; set; }
    public string? PaymentReceivedTemplate { get; set; }

    public DateTime? LastTestAt { get; set; }
    public bool? LastTestSucceeded { get; set; }
    public string? LastTestMessage { get; set; }

    public bool AppointmentReminder7Days { get; set; }
    public bool AppointmentReminder3Days { get; set; }
    public bool AppointmentReminder1Day { get; set; }
    public bool AppointmentReminder2Hours { get; set; }
    public bool InstallmentReminders { get; set; }
    public bool MissedAppointmentFollowUp { get; set; }
    public bool BirthdayGreetings { get; set; }
    public bool WeeklyTreatmentTips { get; set; }
    public bool MonthlyProgressReport { get; set; }
}

public class UpdateClinicWhatsAppRequest
{
    public bool WhatsAppEnabled { get; set; }
    public string? WhatsAppPhoneNumberId { get; set; }
    public string? WhatsAppBusinessAccountId { get; set; }
    public string? WhatsAppDisplayNumber { get; set; }
    /// <summary>New token. Empty keeps the stored one.</summary>
    public string? AccessToken { get; set; }
    /// <summary>Deletes the stored token (disconnects the number).</summary>
    public bool RemoveAccessToken { get; set; }

    public string? AppointmentReminderTemplate { get; set; }
    public string? InstallmentDueSoonTemplate { get; set; }
    public string? InstallmentOverdueTemplate { get; set; }
    public string? PaymentReceivedTemplate { get; set; }
}

public class UpdateClinicNotificationPreferencesRequest
{
    public bool AppointmentReminder7Days { get; set; }
    public bool AppointmentReminder3Days { get; set; }
    public bool AppointmentReminder1Day { get; set; }
    public bool AppointmentReminder2Hours { get; set; }
    public bool InstallmentReminders { get; set; }
    public bool MissedAppointmentFollowUp { get; set; }
    public bool BirthdayGreetings { get; set; }
    public bool WeeklyTreatmentTips { get; set; }
    public bool MonthlyProgressReport { get; set; }
}

public class TestClinicWhatsAppRequest
{
    /// <summary>The number to send the test to, e.g. 01012345678 or +201012345678.</summary>
    public string Phone { get; set; } = string.Empty;
}
