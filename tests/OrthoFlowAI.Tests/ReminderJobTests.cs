using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using OrthoFlowAI.Application.Messaging;
using OrthoFlowAI.Application.Services;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Repositories;
using OrthoFlowAI.Infrastructure.Services;
using OrthoFlowAI.Infrastructure.WhatsApp;

namespace OrthoFlowAI.Tests;

/// <summary>Runs the real appointment reminder job over a test database with a recording WhatsApp channel.</summary>
public class ReminderJobTests
{
    private sealed class RecordingChannel(bool works) : INotificationChannel
    {
        public List<(string To, string Body)> Sent { get; } = new();
        public NotificationChannel Channel => NotificationChannel.WhatsApp;
        public Task<bool> IsAvailableAsync() => Task.FromResult(true);
        public Task<ApiResponse> SendAsync(string recipient, string subject, string body, Dictionary<string, string>? metadata = null)
        {
            if (!works) return Task.FromResult(ApiResponse.FailResponse("WhatsApp is not connected for this clinic."));
            Sent.Add((recipient, body));
            return Task.FromResult(ApiResponse.SuccessResponse("sent"));
        }
    }

    private sealed class Factory(INotificationChannel channel) : INotificationChannelFactory
    {
        public INotificationChannel GetChannel(NotificationChannel c) => channel;
        public IEnumerable<INotificationChannel> GetAvailableChannels() => [channel];
    }

    private sealed class Sender(bool configured) : IWhatsAppSender
    {
        public bool IsConfigured => configured;
        public Task<ApiResponse> SendAsync(string to, PatientMessage message, CancellationToken ct = default) =>
            Task.FromResult(ApiResponse.SuccessResponse("ok"));
    }

    private sealed class Messaging(bool whatsApp, ClinicMessagingSettings? settings = null) : IClinicMessaging
    {
        public Task<ClinicMessagingSettings> GetSettingsAsync(string clinicId, CancellationToken ct = default) =>
            Task.FromResult(settings ?? new ClinicMessagingSettings { ClinicId = clinicId });
        public Task<IWhatsAppSender> GetSenderAsync(string clinicId, CancellationToken ct = default) =>
            Task.FromResult<IWhatsAppSender>(new Sender(whatsApp));
        public IWhatsAppSender? BuildClinicSender(ClinicMessagingSettings settings) => null;
    }

    private static async Task<(TestDb Db, string AppointmentId)> SeedAsync(TimeSpan startsIn, string subscription = "Active")
    {
        var db = new TestDb();
        await using var ctx = db.Create();
        ctx.Clinics.Add(new Clinic { Id = TestDb.ClinicA, Name = "عيادة النور", Language = "Arabic", SubscriptionStatus = subscription });
        ctx.ApplicationUsers.Add(new ApplicationUser { Id = "u1", FirstName = "Omar", LastName = "Ali" });
        ctx.Doctors.Add(new Doctor { Id = "d1", ClinicId = TestDb.ClinicA, UserId = "u1" });
        ctx.Patients.Add(new Patient { Id = "p1", ClinicId = TestDb.ClinicA, FirstName = "Mona", LastName = "X", Phone = "01012345678" });
        var appt = new Appointment
        {
            Id = "a1", ClinicId = TestDb.ClinicA, PatientId = "p1", DoctorId = "d1",
            AppointmentDate = DateTime.UtcNow + startsIn, Duration = 30, Status = AppointmentStatus.Scheduled,
        };
        ctx.Appointments.Add(appt);
        await ctx.SaveChangesAsync();
        return (db, appt.Id);
    }

    private static async Task<(ApiResponse Result, RecordingChannel Channel, Appointment After, int InApp)> RunAsync(
        TestDb db, bool whatsAppWorks, ClinicMessagingSettings? settings = null)
    {
        var channel = new RecordingChannel(whatsAppWorks);
        await using (var ctx = db.Create())
        {
            var service = new ReminderService(new UnitOfWork(ctx, new HttpContextAccessor()), new Factory(channel),
                NullLogger<ReminderService>.Instance, ctx, new Messaging(whatsAppWorks, settings));
            var result = await service.SendAppointmentRemindersAsync();
            await using var check = db.Create();
            return (result, channel, check.Appointments.Single(), check.Notifications.Count());
        }
    }

    private static bool Night => ReminderSchedule.IsQuietHours(DateTime.UtcNow);

    [Fact]
    public async Task Two_hour_reminder_goes_out_once_in_arabic()
    {
        var (db, _) = await SeedAsync(TimeSpan.FromMinutes(100));
        var first = await RunAsync(db, whatsAppWorks: true);
        if (Night) { Assert.Empty(first.Channel.Sent); return; }

        var (to, body) = Assert.Single(first.Channel.Sent);
        Assert.Equal("01012345678", to);
        Assert.Contains("عيادة النور", body);
        Assert.True(first.After.Reminder2HoursSent);
        Assert.True(first.After.Reminder1DaySent); // earlier reminders are pointless now

        var second = await RunAsync(db, whatsAppWorks: true);
        Assert.Empty(second.Channel.Sent);
        Assert.Equal(1, second.InApp);
    }

    [Fact]
    public async Task Without_whatsapp_one_in_app_notification_not_one_every_15_minutes()
    {
        var (db, _) = await SeedAsync(TimeSpan.FromMinutes(100));
        await RunAsync(db, whatsAppWorks: false);
        var again = await RunAsync(db, whatsAppWorks: false);
        if (Night) return;
        Assert.Equal(1, again.InApp);
        Assert.True(again.After.Reminder2HoursSent);
    }

    [Fact]
    public async Task Ended_subscription_sends_nothing()
    {
        var (db, _) = await SeedAsync(TimeSpan.FromMinutes(100), subscription: "Expired");
        var run = await RunAsync(db, whatsAppWorks: true);
        Assert.Empty(run.Channel.Sent);
        Assert.False(run.After.Reminder2HoursSent);
    }

    [Fact]
    public async Task Clinic_that_turned_a_reminder_off_gets_none()
    {
        var (db, _) = await SeedAsync(TimeSpan.FromMinutes(100));
        var run = await RunAsync(db, whatsAppWorks: true, new ClinicMessagingSettings { ClinicId = TestDb.ClinicA, AppointmentReminder2Hours = false });
        Assert.Empty(run.Channel.Sent);
    }
}
