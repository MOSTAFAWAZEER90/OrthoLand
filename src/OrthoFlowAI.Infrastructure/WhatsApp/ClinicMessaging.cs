using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OrthoFlowAI.Application.Messaging;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Security;

namespace OrthoFlowAI.Infrastructure.WhatsApp;

/// <summary>
/// Per-clinic messaging: which automatic messages a clinic wants, and which WhatsApp
/// account sends them. A clinic that connected its own WhatsApp Business number sends
/// from it; otherwise the site-wide provider (WhatsApp:Provider) is used.
/// </summary>
public interface IClinicMessaging
{
    /// <summary>The clinic's settings, or the defaults when it never saved any (not tracked).</summary>
    Task<ClinicMessagingSettings> GetSettingsAsync(string clinicId, CancellationToken ct = default);

    Task<IWhatsAppSender> GetSenderAsync(string clinicId, CancellationToken ct = default);

    /// <summary>The clinic's own sender, or null when it has not connected a complete account.</summary>
    IWhatsAppSender? BuildClinicSender(ClinicMessagingSettings settings);
}

public sealed class ClinicMessaging(
    ApplicationDbContext db,
    IWhatsAppSender siteSender,
    IOptions<WhatsAppSettings> siteSettings,
    ISecretProtector protector,
    IHttpClientFactory httpClientFactory,
    ILogger<ClinicMessaging> logger) : IClinicMessaging
{
    public const string HttpClientName = "whatsapp-clinic";

    // A reminder job touches many patients of the same clinic: load each clinic once.
    private readonly Dictionary<string, ClinicMessagingSettings> _settings = new();
    private readonly Dictionary<string, IWhatsAppSender> _senders = new();

    public async Task<ClinicMessagingSettings> GetSettingsAsync(string clinicId, CancellationToken ct = default)
    {
        if (_settings.TryGetValue(clinicId, out var cached)) return cached;

        // Explicit clinic id; also works in background jobs, which have no tenant.
        var settings = await db.ClinicMessagingSettings.AsNoTracking().IgnoreQueryFilters()
                           .FirstOrDefaultAsync(s => s.ClinicId == clinicId && !s.IsDeleted, ct)
                       ?? new ClinicMessagingSettings { ClinicId = clinicId };
        _settings[clinicId] = settings;
        return settings;
    }

    public async Task<IWhatsAppSender> GetSenderAsync(string clinicId, CancellationToken ct = default)
    {
        if (_senders.TryGetValue(clinicId, out var cached)) return cached;

        var settings = await GetSettingsAsync(clinicId, ct);
        var sender = BuildClinicSender(settings) ?? siteSender;
        _senders[clinicId] = sender;
        return sender;
    }

    /// <summary>The clinic's own Meta sender, or null when it has not connected a complete account.</summary>
    public IWhatsAppSender? BuildClinicSender(ClinicMessagingSettings settings)
    {
        if (!settings.WhatsAppEnabled
            || string.IsNullOrWhiteSpace(settings.WhatsAppPhoneNumberId)
            || string.IsNullOrWhiteSpace(settings.WhatsAppAccessTokenEncrypted))
            return null;

        var token = protector.Unprotect(settings.WhatsAppAccessTokenEncrypted);
        if (string.IsNullOrEmpty(token))
        {
            logger.LogWarning("WhatsApp token of clinic {ClinicId} cannot be decrypted (Security:EncryptionKey changed?)", settings.ClinicId);
            return null;
        }

        var site = siteSettings.Value.Meta;
        var meta = new MetaWhatsAppSettings
        {
            PhoneNumberId = settings.WhatsAppPhoneNumberId.Trim(),
            AccessToken = token,
            ApiVersion = site.ApiVersion,
            BaseUrl = site.BaseUrl,
            Templates = Templates(settings),
        };
        return MetaWhatsAppSender.ForAccount(httpClientFactory.CreateClient(HttpClientName), meta, logger);
    }

    public static Dictionary<string, string> Templates(ClinicMessagingSettings s)
    {
        var templates = new Dictionary<string, string>
        {
            // Every WhatsApp Business account has this approved template; used to test the connection.
            [nameof(PatientMessageKind.ConnectionTest)] = "hello_world",
        };
        void Add(PatientMessageKind kind, string? name)
        {
            if (!string.IsNullOrWhiteSpace(name)) templates[kind.ToString()] = name.Trim();
        }
        Add(PatientMessageKind.AppointmentReminder, s.AppointmentReminderTemplate);
        Add(PatientMessageKind.InstallmentDueSoon, s.InstallmentDueSoonTemplate);
        Add(PatientMessageKind.InstallmentOverdue, s.InstallmentOverdueTemplate);
        Add(PatientMessageKind.PaymentReceived, s.PaymentReceivedTemplate);
        return templates;
    }

    /// <summary>The message sent by "test connection": Meta's hello_world template (English, no parameters).</summary>
    public static PatientMessage ConnectionTestMessage(string clinicName) =>
        new(PatientMessageKind.ConnectionTest, "en_US", "WhatsApp test",
            $"OrthoFlowAI: WhatsApp is connected for {clinicName}.", Array.Empty<string>());
}
