using Microsoft.Extensions.Options;
using OrthoFlowAI.Application.Messaging;
using OrthoFlowAI.Application.Services;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Enums;

namespace OrthoFlowAI.Infrastructure.WhatsApp;

/// <summary>
/// The WhatsApp notification channel. Sends from the clinic's own WhatsApp Business number
/// when the clinic connected one (metadata "clinic_id"), otherwise from the site-wide provider
/// (Meta Cloud API, Twilio or Log), and normalises Egyptian phone numbers.
/// </summary>
public sealed class WhatsAppNotificationChannel(IWhatsAppSender siteSender, IClinicMessaging clinics,
    IOptions<WhatsAppSettings> options) : INotificationChannel
{
    public const string ClinicIdKey = "clinic_id";
    // Metadata keys used to carry the structured message (needed for WhatsApp templates).
    public const string KindKey = "message_kind";
    public const string LanguageKey = "message_language";
    public const string ParamsKey = "template_params";
    private const char ParamSeparator = '\u001F';

    public NotificationChannel Channel => NotificationChannel.WhatsApp;

    // Clinics may have their own number even when no site-wide provider is configured;
    // SendAsync decides per clinic.
    public Task<bool> IsAvailableAsync() => Task.FromResult(true);

    public async Task<ApiResponse> SendAsync(string recipient, string subject, string body, Dictionary<string, string>? metadata = null)
    {
        var to = PhoneNumbers.ToInternationalDigits(recipient, options.Value.DefaultCountryCode);
        if (to is null)
            return ApiResponse.FailResponse($"Invalid phone number for WhatsApp: {recipient}");

        var sender = metadata != null && metadata.TryGetValue(ClinicIdKey, out var clinicId) && !string.IsNullOrEmpty(clinicId)
            ? await clinics.GetSenderAsync(clinicId)
            : siteSender;
        if (!sender.IsConfigured)
            return ApiResponse.FailResponse("WhatsApp is not connected for this clinic.");

        return await sender.SendAsync(to, FromMetadata(subject, body, metadata));
    }

    public static Dictionary<string, string> ToMetadata(PatientMessage message, string? clinicId = null) => new()
    {
        ["channel"] = "whatsapp",
        [ClinicIdKey] = clinicId ?? string.Empty,
        [KindKey] = message.Kind.ToString(),
        [LanguageKey] = message.Language,
        [ParamsKey] = string.Join(ParamSeparator, message.TemplateParameters),
    };

    public static PatientMessage FromMetadata(string subject, string body, Dictionary<string, string>? metadata)
    {
        var kind = metadata != null && metadata.TryGetValue(KindKey, out var k) && Enum.TryParse<PatientMessageKind>(k, out var parsed)
            ? parsed
            : PatientMessageKind.AppointmentReminder;
        var language = metadata != null && metadata.TryGetValue(LanguageKey, out var l) ? l : "ar";
        var parameters = metadata != null && metadata.TryGetValue(ParamsKey, out var p) && p.Length > 0
            ? p.Split(ParamSeparator)
            : Array.Empty<string>();
        return new PatientMessage(kind, language, subject, body, parameters);
    }
}
