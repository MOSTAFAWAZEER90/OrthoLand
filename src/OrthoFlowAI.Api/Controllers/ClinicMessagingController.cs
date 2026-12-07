using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Application.Messaging;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Security;
using OrthoFlowAI.Infrastructure.WhatsApp;

namespace OrthoFlowAI.Api.Controllers;

/// <summary>
/// The current clinic's own WhatsApp Business connection and its automatic patient
/// messages. Only the clinic owner can see or change them; the access token is stored
/// encrypted and never sent back.
/// </summary>
[ApiController]
[Route("api/clinic-messaging")]
[Authorize(Roles = "ClinicOwner")]
public class ClinicMessagingController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IClinicMessaging _messaging;
    private readonly ISecretProtector _protector;
    private readonly IWhatsAppSender _siteSender;
    private readonly WhatsAppSettings _whatsApp;
    private readonly ILogger<ClinicMessagingController> _logger;

    public ClinicMessagingController(ApplicationDbContext db, IClinicMessaging messaging, ISecretProtector protector,
        IWhatsAppSender siteSender, IOptions<WhatsAppSettings> whatsApp, ILogger<ClinicMessagingController> logger)
    {
        _db = db;
        _messaging = messaging;
        _protector = protector;
        _siteSender = siteSender;
        _whatsApp = whatsApp.Value;
        _logger = logger;
    }

    private string? ClinicId => HttpContext.Items["ClinicId"]?.ToString() is { Length: > 0 } c ? c : null;

    [HttpGet]
    public async Task<IActionResult> Get()
    {
        if (ClinicId is not { } clinicId) return NotFound(ApiResponse.FailResponse("No clinic for this user"));
        var settings = await FindAsync(clinicId) ?? new ClinicMessagingSettings { ClinicId = clinicId };
        return Ok(ApiResponse<ClinicMessagingSettingsResponse>.SuccessResponse(ToResponse(settings)));
    }

    [HttpPut("whatsapp")]
    public async Task<IActionResult> UpdateWhatsApp([FromBody] UpdateClinicWhatsAppRequest request)
    {
        if (ClinicId is not { } clinicId) return NotFound(ApiResponse.FailResponse("No clinic for this user"));

        var phoneNumberId = Clean(request.WhatsAppPhoneNumberId);
        if (phoneNumberId != null && !phoneNumberId.All(char.IsDigit))
            return BadRequest(ApiResponse.FailResponse("Phone Number ID must contain digits only (it is not the phone number)."));

        var token = Clean(request.AccessToken);
        if (token != null && !_protector.IsConfigured)
            return BadRequest(ApiResponse.FailResponse("The server cannot store tokens yet (Security:EncryptionKey is not set)."));

        var settings = await GetOrCreateAsync(clinicId);
        var numberChanged = phoneNumberId != settings.WhatsAppPhoneNumberId;
        settings.WhatsAppPhoneNumberId = phoneNumberId;
        settings.WhatsAppBusinessAccountId = Clean(request.WhatsAppBusinessAccountId);
        settings.WhatsAppDisplayNumber = Clean(request.WhatsAppDisplayNumber);
        settings.AppointmentReminderTemplate = Clean(request.AppointmentReminderTemplate);
        settings.InstallmentDueSoonTemplate = Clean(request.InstallmentDueSoonTemplate);
        settings.InstallmentOverdueTemplate = Clean(request.InstallmentOverdueTemplate);
        settings.PaymentReceivedTemplate = Clean(request.PaymentReceivedTemplate);

        if (request.RemoveAccessToken) settings.WhatsAppAccessTokenEncrypted = null;
        else if (token != null) settings.WhatsAppAccessTokenEncrypted = _protector.Protect(token);

        if (token != null || request.RemoveAccessToken || numberChanged)
        {
            settings.LastTestAt = null;
            settings.LastTestSucceeded = null;
            settings.LastTestMessage = null;
        }

        if (request.WhatsAppEnabled && (phoneNumberId == null || settings.WhatsAppAccessTokenEncrypted == null))
            return BadRequest(ApiResponse.FailResponse("Enter the Phone Number ID and the access token before turning WhatsApp on."));
        settings.WhatsAppEnabled = request.WhatsAppEnabled;

        await _db.SaveChangesAsync();
        _logger.LogInformation("Clinic {ClinicId} updated its WhatsApp connection (enabled: {Enabled})", clinicId, settings.WhatsAppEnabled);
        return Ok(ApiResponse<ClinicMessagingSettingsResponse>.SuccessResponse(ToResponse(settings), "Saved"));
    }

    [HttpPut("notifications")]
    public async Task<IActionResult> UpdateNotifications([FromBody] UpdateClinicNotificationPreferencesRequest request)
    {
        if (ClinicId is not { } clinicId) return NotFound(ApiResponse.FailResponse("No clinic for this user"));

        var s = await GetOrCreateAsync(clinicId);
        s.AppointmentReminder7Days = request.AppointmentReminder7Days;
        s.AppointmentReminder3Days = request.AppointmentReminder3Days;
        s.AppointmentReminder1Day = request.AppointmentReminder1Day;
        s.AppointmentReminder2Hours = request.AppointmentReminder2Hours;
        s.InstallmentReminders = request.InstallmentReminders;
        s.MissedAppointmentFollowUp = request.MissedAppointmentFollowUp;
        s.BirthdayGreetings = request.BirthdayGreetings;
        s.WeeklyTreatmentTips = request.WeeklyTreatmentTips;
        s.MonthlyProgressReport = request.MonthlyProgressReport;

        await _db.SaveChangesAsync();
        return Ok(ApiResponse<ClinicMessagingSettingsResponse>.SuccessResponse(ToResponse(s), "Saved"));
    }

    /// <summary>Sends Meta's hello_world template from the clinic's own number to check the connection.</summary>
    [HttpPost("whatsapp/test")]
    public async Task<IActionResult> Test([FromBody] TestClinicWhatsAppRequest request)
    {
        if (ClinicId is not { } clinicId) return NotFound(ApiResponse.FailResponse("No clinic for this user"));

        var settings = await FindAsync(clinicId);
        if (settings is null) return BadRequest(ApiResponse.FailResponse("Save the WhatsApp settings first."));

        var to = PhoneNumbers.ToInternationalDigits(request.Phone, _whatsApp.DefaultCountryCode);
        if (to is null) return BadRequest(ApiResponse.FailResponse("Enter a valid mobile number."));

        // Test the clinic's own account even before WhatsApp is switched on.
        var sender = _messaging.BuildClinicSender(new ClinicMessagingSettings
        {
            ClinicId = clinicId,
            WhatsAppEnabled = true,
            WhatsAppPhoneNumberId = settings.WhatsAppPhoneNumberId,
            WhatsAppAccessTokenEncrypted = settings.WhatsAppAccessTokenEncrypted,
        });
        if (sender is null) return BadRequest(ApiResponse.FailResponse("Enter the Phone Number ID and the access token first."));

        var clinicName = await _db.Clinics.Where(c => c.Id == clinicId).Select(c => c.Name).FirstOrDefaultAsync() ?? "";
        var result = await sender.SendAsync(to, ClinicMessaging.ConnectionTestMessage(clinicName), HttpContext.RequestAborted);

        settings.LastTestAt = DateTime.UtcNow;
        settings.LastTestSucceeded = result.Success;
        settings.LastTestMessage = result.Message?.Length > 500 ? result.Message[..500] : result.Message;
        await _db.SaveChangesAsync();

        _logger.LogInformation("WhatsApp connection test for clinic {ClinicId}: {Success}", clinicId, result.Success);
        return result.Success
            ? Ok(ApiResponse<ClinicMessagingSettingsResponse>.SuccessResponse(ToResponse(settings), "Test message sent"))
            : BadRequest(ApiResponse.FailResponse(result.Message ?? "WhatsApp test failed"));
    }

    // The tenant query filter limits this to the caller's clinic.
    private Task<ClinicMessagingSettings?> FindAsync(string clinicId) =>
        _db.ClinicMessagingSettings.FirstOrDefaultAsync(s => s.ClinicId == clinicId);

    private async Task<ClinicMessagingSettings> GetOrCreateAsync(string clinicId)
    {
        var settings = await FindAsync(clinicId);
        if (settings != null) return settings;
        settings = new ClinicMessagingSettings { ClinicId = clinicId };
        _db.ClinicMessagingSettings.Add(settings);
        return settings;
    }

    private ClinicMessagingSettingsResponse ToResponse(ClinicMessagingSettings s) => new()
    {
        WhatsAppEnabled = s.WhatsAppEnabled,
        WhatsAppPhoneNumberId = s.WhatsAppPhoneNumberId,
        WhatsAppBusinessAccountId = s.WhatsAppBusinessAccountId,
        WhatsAppDisplayNumber = s.WhatsAppDisplayNumber,
        HasAccessToken = !string.IsNullOrEmpty(s.WhatsAppAccessTokenEncrypted),
        IsConnected = _messaging.BuildClinicSender(s) != null,
        SiteProviderAvailable = _siteSender.IsConfigured,
        AppointmentReminderTemplate = s.AppointmentReminderTemplate,
        InstallmentDueSoonTemplate = s.InstallmentDueSoonTemplate,
        InstallmentOverdueTemplate = s.InstallmentOverdueTemplate,
        PaymentReceivedTemplate = s.PaymentReceivedTemplate,
        LastTestAt = s.LastTestAt,
        LastTestSucceeded = s.LastTestSucceeded,
        LastTestMessage = s.LastTestMessage,
        AppointmentReminder7Days = s.AppointmentReminder7Days,
        AppointmentReminder3Days = s.AppointmentReminder3Days,
        AppointmentReminder1Day = s.AppointmentReminder1Day,
        AppointmentReminder2Hours = s.AppointmentReminder2Hours,
        InstallmentReminders = s.InstallmentReminders,
        MissedAppointmentFollowUp = s.MissedAppointmentFollowUp,
        BirthdayGreetings = s.BirthdayGreetings,
        WeeklyTreatmentTips = s.WeeklyTreatmentTips,
        MonthlyProgressReport = s.MonthlyProgressReport,
    };

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
