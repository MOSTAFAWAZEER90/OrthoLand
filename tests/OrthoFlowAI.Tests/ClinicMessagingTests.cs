using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrthoFlowAI.Application.Messaging;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Infrastructure.Security;
using OrthoFlowAI.Infrastructure.WhatsApp;

namespace OrthoFlowAI.Tests;

public class SecretProtectorTests
{
    private readonly AesGcmSecretProtector _protector = new("a-long-random-encryption-key-used-only-by-these-tests");

    [Fact]
    public void Round_trips_and_does_not_store_plaintext()
    {
        var stored = _protector.Protect("EAAG-secret-token");

        Assert.DoesNotContain("EAAG-secret-token", stored);
        Assert.Equal("EAAG-secret-token", _protector.Unprotect(stored));
    }

    [Fact]
    public void Same_value_encrypts_differently_each_time()
    {
        Assert.NotEqual(_protector.Protect("x"), _protector.Protect("x"));
    }

    [Fact]
    public void Wrong_key_or_tampering_returns_null()
    {
        var stored = _protector.Protect("token");
        Assert.Null(new AesGcmSecretProtector("a-different-key-that-is-also-long-enough-000").Unprotect(stored));

        var bytes = Convert.FromBase64String(stored[3..]);
        bytes[^1] ^= 1;
        Assert.Null(_protector.Unprotect("v1:" + Convert.ToBase64String(bytes)));
        Assert.Null(_protector.Unprotect("not-encrypted"));
    }

    [Fact]
    public void Missing_key_cannot_store_but_does_not_crash_reads()
    {
        var none = new AesGcmSecretProtector((string?)null);
        Assert.False(none.IsConfigured);
        Assert.Null(none.Unprotect(_protector.Protect("token")));
        Assert.Throws<InvalidOperationException>(() => none.Protect("token"));
    }
}

public class ClinicMessagingTests
{
    private readonly TestDb _db = new();
    private readonly AesGcmSecretProtector _protector = new("a-long-random-encryption-key-used-only-by-these-tests");
    private readonly FakeSiteSender _site = new();
    private readonly RecordingHandler _http = new();

    private ClinicMessaging Create() => new(_db.Create(), _site, Options.Create(new WhatsAppSettings()), _protector,
        new HttpFactory(_http), NullLogger<ClinicMessaging>.Instance);

    private async Task SaveAsync(ClinicMessagingSettings settings)
    {
        await using var db = _db.Create();
        db.ClinicMessagingSettings.Add(settings);
        await db.SaveChangesAsync();
    }

    private ClinicMessagingSettings Connected(string clinicId, bool enabled = true) => new()
    {
        ClinicId = clinicId,
        WhatsAppEnabled = enabled,
        WhatsAppPhoneNumberId = "123456789012345",
        WhatsAppAccessTokenEncrypted = _protector.Protect("clinic-a-token"),
        AppointmentReminderTemplate = "appointment_reminder_ar",
    };

    [Fact]
    public async Task Clinic_without_settings_gets_defaults_and_the_site_sender()
    {
        var messaging = Create();

        var settings = await messaging.GetSettingsAsync(TestDb.ClinicA);
        Assert.True(settings.AppointmentReminder1Day);
        Assert.True(settings.AppointmentReminder2Hours);
        Assert.False(settings.AppointmentReminder7Days);
        Assert.False(settings.WeeklyTreatmentTips);

        Assert.Same(_site, await messaging.GetSenderAsync(TestDb.ClinicA));
    }

    [Fact]
    public async Task Connected_clinic_sends_from_its_own_number_with_its_own_token()
    {
        await SaveAsync(Connected(TestDb.ClinicA));
        var sender = await Create().GetSenderAsync(TestDb.ClinicA);

        Assert.NotSame(_site, sender);
        var msg = PatientMessages.AppointmentReminder("Omar", "Smile", null, DateTime.UtcNow.AddDays(1), "ar");
        var result = await sender.SendAsync("201012345678", msg);

        Assert.True(result.Success);
        var request = Assert.Single(_http.Requests);
        Assert.Contains("/123456789012345/messages", request.Url);
        Assert.Equal("Bearer clinic-a-token", request.Authorization);
        Assert.Contains("appointment_reminder_ar", request.Body);
        Assert.Empty(_site.Sent);
    }

    [Fact]
    public async Task Other_clinics_and_disabled_or_unreadable_accounts_fall_back_to_the_site_sender()
    {
        await SaveAsync(Connected(TestDb.ClinicA, enabled: false));
        var broken = Connected(TestDb.ClinicB);
        broken.WhatsAppAccessTokenEncrypted = new AesGcmSecretProtector("some-other-key-from-another-installation-0000").Protect("t");
        await SaveAsync(broken);

        var messaging = Create();
        Assert.Same(_site, await messaging.GetSenderAsync(TestDb.ClinicA));
        Assert.Same(_site, await messaging.GetSenderAsync(TestDb.ClinicB));
        Assert.Same(_site, await messaging.GetSenderAsync("clinic-without-settings"));
    }

    [Fact]
    public async Task Notification_channel_routes_by_clinic_id()
    {
        await SaveAsync(Connected(TestDb.ClinicA));
        var channel = new WhatsAppNotificationChannel(_site, Create(), Options.Create(new WhatsAppSettings()));
        var msg = PatientMessages.AppointmentReminder("Omar", "Smile", null, DateTime.UtcNow.AddDays(1), "ar");

        await channel.SendAsync("01012345678", msg.Subject, msg.Text, WhatsAppNotificationChannel.ToMetadata(msg, TestDb.ClinicA));
        await channel.SendAsync("01012345679", msg.Subject, msg.Text, WhatsAppNotificationChannel.ToMetadata(msg, TestDb.ClinicB));

        Assert.Single(_http.Requests);              // clinic A: its own number
        Assert.Equal("201012345679", Assert.Single(_site.Sent)); // clinic B: site-wide provider
    }

    [Fact]
    public void Template_without_parameters_is_sent_without_components()
    {
        var meta = new MetaWhatsAppSettings { Templates = ClinicMessaging.Templates(new ClinicMessagingSettings()) };
        var payload = JsonSerializer.Serialize(MetaWhatsAppSender.BuildPayload("201012345678",
            ClinicMessaging.ConnectionTestMessage("Smile"), meta));

        Assert.Contains("\"name\":\"hello_world\"", payload);
        Assert.Contains("\"code\":\"en_US\"", payload);
        Assert.DoesNotContain("components", payload);
    }

    [Fact]
    public void Meta_error_reason_is_extracted()
    {
        Assert.Equal("Invalid OAuth access token.",
            MetaWhatsAppSender.MetaErrorMessage("{\"error\":{\"message\":\"Invalid OAuth access token.\",\"code\":190}}"));
        Assert.Null(MetaWhatsAppSender.MetaErrorMessage("<html>bad gateway</html>"));
    }

    private sealed class FakeSiteSender : IWhatsAppSender
    {
        public List<string> Sent { get; } = new();
        public bool IsConfigured => true;
        public Task<ApiResponse> SendAsync(string to, PatientMessage message, CancellationToken ct = default)
        {
            Sent.Add(to);
            return Task.FromResult(ApiResponse.SuccessResponse("site"));
        }
    }

    private sealed record Captured(string Url, string? Authorization, string Body);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<Captured> Requests { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(new Captured(request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(),
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }

    private sealed class HttpFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
