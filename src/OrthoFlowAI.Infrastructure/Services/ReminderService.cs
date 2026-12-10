using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Application.Messaging;
using OrthoFlowAI.Infrastructure.WhatsApp;
using OrthoFlowAI.Application.Services;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Domain.Interfaces;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Settings;

namespace OrthoFlowAI.Infrastructure.Services;

public class ReminderService : IReminderService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly INotificationChannelFactory _channelFactory;
    private readonly ILogger<ReminderService> _logger;
    private readonly ApplicationDbContext _context;
    private readonly IClinicMessaging _clinicMessaging;

    public ReminderService(
        IUnitOfWork unitOfWork,
        INotificationChannelFactory channelFactory,
        ILogger<ReminderService> logger,
        ApplicationDbContext context,
        IClinicMessaging clinicMessaging)
    {
        _clinicMessaging = clinicMessaging;
        _unitOfWork = unitOfWork;
        _channelFactory = channelFactory;
        _logger = logger;
        _context = context;
    }

    public async Task<ApiResponse> SendAppointmentRemindersAsync()
    {
        try
        {
            var now = DateTime.UtcNow;
            // Runs every 15 minutes, every day (Egyptian clinics work Saturday and Sunday,
            // and late evenings); nobody gets a message at night.
            if (ReminderSchedule.IsQuietHours(now))
                return ApiResponse.SuccessResponse("Quiet hours: no reminders sent");

            var horizon = now.AddDays(7);
            var appointments = await _context.Appointments
                .Include(a => a.Patient)
                .Include(a => a.Doctor)
                    .ThenInclude(d => d.User)
                .Where(a => !a.IsDeleted
                    && a.AppointmentDate > now && a.AppointmentDate <= horizon
                    && (a.Status == AppointmentStatus.Scheduled
                        || a.Status == AppointmentStatus.Confirmed
                        || a.Status == AppointmentStatus.Rescheduled))
                .ToListAsync();

            var sentCount = 0;
            var failedCount = 0;

            foreach (var appointment in appointments)
            {
                await OneAsync(appointment.Id, async () =>
                {
                    var slot = ReminderSchedule.Due(appointment.AppointmentDate, now, appointment.Reminder7DaysSent,
                        appointment.Reminder3DaysSent, appointment.Reminder1DaySent, appointment.Reminder2HoursSent);
                    if (slot == ReminderSlot.None || appointment.Patient == null) return;

                    var clinic = await GetClinicAsync(appointment.ClinicId);
                    if (!ClinicCanMessage(clinic)) return;

                    // Each clinic chooses which appointment reminders it sends.
                    var prefs = await _clinicMessaging.GetSettingsAsync(appointment.ClinicId);
                    var wanted = slot switch
                    {
                        ReminderSlot.Days7 => prefs.AppointmentReminder7Days,
                        ReminderSlot.Days3 => prefs.AppointmentReminder3Days,
                        ReminderSlot.Day1 => prefs.AppointmentReminder1Day,
                        _ => prefs.AppointmentReminder2Hours,
                    };
                    if (!wanted) return;

                    var patient = appointment.Patient;
                    var doctorName = appointment.Doctor?.User != null
                        ? $"{appointment.Doctor.User.FirstName} {appointment.Doctor.User.LastName}"
                        : null;

                    // Arabic by default and in Cairo time (dates are stored in UTC).
                    var msg = PatientMessages.AppointmentReminder(patient.FirstName, clinic!.Name, doctorName,
                        appointment.AppointmentDate, clinic.Language, type: appointment.Type, nowUtc: now);

                    // Without a WhatsApp number the reminder only goes to the in-app notifications:
                    // do that once instead of retrying every 15 minutes.
                    var whatsAppReady = (await _clinicMessaging.GetSenderAsync(appointment.ClinicId)).IsConfigured;
                    var result = await SendMultiChannelNotificationAsync(patient, msg.Subject, msg.Text, appointment, msg,
                        inAppEvenIfNotSent: !whatsAppReady);

                    if (result.Success || !whatsAppReady)
                    {
                        if (result.Success) sentCount++;
                        switch (slot)
                        {
                            case ReminderSlot.Days7: appointment.Reminder7DaysSent = true; break;
                            case ReminderSlot.Days3: appointment.Reminder3DaysSent = true; break;
                            case ReminderSlot.Day1: appointment.Reminder1DaySent = true; break;
                            case ReminderSlot.Hours2: appointment.Reminder2HoursSent = true; break;
                        }
                        // A later reminder makes the earlier ones pointless (e.g. booked 2 days ahead).
                        if (slot >= ReminderSlot.Days3) appointment.Reminder7DaysSent = true;
                        if (slot >= ReminderSlot.Day1) appointment.Reminder3DaysSent = true;
                        if (slot >= ReminderSlot.Hours2) appointment.Reminder1DaySent = true;
                        appointment.UpdatedAt = DateTime.UtcNow;
                        await _context.SaveChangesAsync();
                    }
                    else
                    {
                        failedCount++; // tried again at the next run while the window is open
                    }
                });
            }

            _logger.LogInformation("Appointment reminders: sent {Sent}, failed {Failed}", sentCount, failedCount);
            return ApiResponse.SuccessResponse($"Appointment reminders sent: {sentCount}, Failed: {failedCount}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in appointment reminders job");
            return ApiResponse.FailResponse("Something went wrong. Try again.");
        }
    }

    public async Task<ApiResponse> SendMissedAppointmentNotificationsAsync()
    {
        try
        {
            var now = DateTime.UtcNow;
            // Left for the morning run (the look-back covers it), so nobody is messaged at night.
            if (ReminderSchedule.IsQuietHours(now))
                return ApiResponse.SuccessResponse("Quiet hours: nothing done");

            var from = now - ReminderSchedule.MissedLookBack;
            var to = now - ReminderSchedule.MissedAfter;
            var candidates = await _context.Appointments
                .Include(a => a.Patient)
                .Where(a => !a.IsDeleted
                    && a.AppointmentDate >= from && a.AppointmentDate < to
                    && (a.Status == AppointmentStatus.Scheduled || a.Status == AppointmentStatus.Confirmed
                        || a.Status == AppointmentStatus.Rescheduled))
                .ToListAsync();

            var sentCount = 0;
            var failedCount = 0;

            foreach (var appointment in candidates.Where(a => ReminderSchedule.LooksMissed(a.AppointmentDate, a.Duration, now)))
            {
                await OneAsync(appointment.Id, async () =>
                {
                    var clinic = await GetClinicAsync(appointment.ClinicId);
                    // Nobody marked it as attended hours after it ended: count it as a no-show.
                    // (In a demo clinic there is nobody to mark it, and a clinic where nobody ever comes shows nothing.)
                    appointment.Status = clinic?.CreatedBy == DemoClinics.Marker ? AppointmentStatus.Completed : AppointmentStatus.NoShow;
                    appointment.UpdatedAt = DateTime.UtcNow;
                    await _context.SaveChangesAsync();

                    if (appointment.Patient == null || !ClinicCanMessage(clinic)
                        || !(await _clinicMessaging.GetSettingsAsync(appointment.ClinicId)).MissedAppointmentFollowUp)
                        return;

                    var msg = PatientMessages.MissedAppointment(appointment.Patient.FirstName, clinic!.Name,
                        appointment.AppointmentDate, clinic.Language);
                    var result = await SendMultiChannelNotificationAsync(appointment.Patient, msg.Subject, msg.Text, appointment, msg);
                    if (result.Success) sentCount++; else failedCount++;
                });
            }

            _logger.LogInformation("Missed appointment follow-ups: sent {Sent}, failed {Failed}", sentCount, failedCount);
            return ApiResponse.SuccessResponse($"Missed appointment notifications sent: {sentCount}, Failed: {failedCount}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in missed appointment notifications job");
            return ApiResponse.FailResponse("Something went wrong. Try again.");
        }
    }

    /// <summary>Stopped clinics and ended subscriptions don't message their patients.</summary>
    private static bool ClinicCanMessage(Clinic? clinic) =>
        clinic is { IsActive: true, IsDeleted: false }
        && clinic.SubscriptionStatus is not (nameof(SubscriptionStatus.Expired) or nameof(SubscriptionStatus.Cancelled) or nameof(SubscriptionStatus.Suspended));

    public async Task<ApiResponse> SendMonthlyReportNotificationsAsync()
    {
        try
        {
            _logger.LogInformation("Starting monthly report notifications job");
            
            var patients = await _context.Patients
                .Where(p => !p.IsDeleted && p.Status == PatientStatus.Active)
                .ToListAsync();

            var sentCount = 0;
            var failedCount = 0;

            foreach (var patient in ClinicClock.Today.Day == 1 ? patients : [])
            {
                await OneAsync(patient.Id, async () =>
                {
                    var clinic = await GetClinicAsync(patient.ClinicId);
                    if (!ClinicCanMessage(clinic) || !(await _clinicMessaging.GetSettingsAsync(patient.ClinicId)).MonthlyProgressReport) return;
                    var (subject, message) = PatientMessages.MonthlyReport(patient.FirstName, clinic!.Name, clinic.Language);
                    var result = await SendMultiChannelNotificationAsync(patient, subject, message, null);
                    if (result.Success) sentCount++; else failedCount++;
                });
            }

            _logger.LogInformation("Monthly report notifications completed. Sent: {Sent}, Failed: {Failed}", sentCount, failedCount);
            return ApiResponse.SuccessResponse($"Monthly reports sent: {sentCount}, Failed: {failedCount}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in monthly report notifications job");
            return ApiResponse.FailResponse("Something went wrong. Try again.");
        }
    }

    /// <summary>
    /// Instalment reminders: one "due soon" message 3 days before each instalment and one
    /// "overdue" message after it is missed. Each is sent once (tracked on the instalment),
    /// so running the job repeatedly never spams patients.
    /// Invoices without an instalment plan get at most one reminder per 7 days.
    /// </summary>
    public async Task<ApiResponse> SendPaymentDueRemindersAsync()
    {
        try
        {
            _logger.LogInformation("Starting payment due reminders job");
            var now = DateTime.UtcNow;
            var today = ClinicClock.ToUtc(ClinicClock.Today);
            var soon = now.AddDays(3);
            var sentCount = 0;
            var failedCount = 0;

            var installments = await _context.Installments
                .Include(i => i.Invoice).ThenInclude(inv => inv.Patient)
                .Where(i => i.Status != InstallmentStatus.Paid
                    && ((i.DueSoonReminderSentAt == null && i.DueDate <= soon && i.DueDate >= today)
                        || (i.OverdueReminderSentAt == null && i.DueDate < today)))
                .ToListAsync();

            foreach (var inst in installments)
            {
                await OneAsync(inst.Id, async () =>
                {
                    var patient = inst.Invoice?.Patient;
                    if (patient == null) return;
                    if (!(await _clinicMessaging.GetSettingsAsync(inst.ClinicId)).InstallmentReminders) return;
                    var clinic = await GetClinicAsync(patient.ClinicId);
                    if (!ClinicCanMessage(clinic)) return;
                    var overdue = inst.DueDate < today;

                    var msg = overdue
                        ? PatientMessages.InstallmentOverdue(patient.FirstName, clinic?.Name ?? "", inst.Number,
                            inst.Amount - inst.PaidAmount, inst.DueDate, clinic?.Language)
                        : PatientMessages.InstallmentDueSoon(patient.FirstName, clinic?.Name ?? "", inst.Number,
                            inst.Amount - inst.PaidAmount, inst.DueDate, clinic?.Language);

                    // Without a WhatsApp number the patient sees it once on the site, not again every day.
                    var whatsAppReady = (await _clinicMessaging.GetSenderAsync(patient.ClinicId)).IsConfigured;
                    var result = await SendMultiChannelNotificationAsync(patient, msg.Subject, msg.Text, null, msg,
                        inst.InvoiceId, "Invoice", NotificationType.PaymentDue, inAppEvenIfNotSent: !whatsAppReady);

                    if (result.Success || !whatsAppReady)
                    {
                        if (result.Success) sentCount++;
                        if (overdue)
                        {
                            inst.OverdueReminderSentAt = now;
                            inst.Status = InstallmentStatus.Overdue;
                        }
                        else
                        {
                            inst.DueSoonReminderSentAt = now;
                        }
                    }
                    else
                    {
                        failedCount++;
                    }
                });
            }
            await _context.SaveChangesAsync();

            // Invoices that are NOT on an instalment plan.
            var weekAgo = now.AddDays(-7);
            var invoices = await _context.Invoices
                .Include(i => i.Patient)
                .Where(i => (i.PaymentStatus == PaymentStatus.Pending
                        || i.PaymentStatus == PaymentStatus.Partial
                        || i.PaymentStatus == PaymentStatus.Overdue)
                    && i.Status != InvoiceStatus.Cancelled
                    && i.DueDate != null && i.DueDate <= soon
                    && !_context.Installments.Any(x => x.InvoiceId == i.Id))
                .ToListAsync();

            foreach (var invoice in invoices)
            {
                await OneAsync(invoice.Id, async () =>
                {
                    if (invoice.Patient == null) return;
                    if (!(await _clinicMessaging.GetSettingsAsync(invoice.ClinicId)).InstallmentReminders) return;

                    var recentlyReminded = await _context.Notifications.AnyAsync(n =>
                        n.RelatedEntityId == invoice.Id && n.Type == NotificationType.PaymentDue && n.CreatedAt >= weekAgo);
                    if (recentlyReminded) return;

                    var clinic = await GetClinicAsync(invoice.ClinicId);
                    if (!ClinicCanMessage(clinic)) return;
                    var remaining = InstallmentService.NetTotal(invoice) - invoice.PaidAmount;
                    var due = invoice.DueDate!.Value;
                    var msg = due < today
                        ? PatientMessages.InstallmentOverdue(invoice.Patient.FirstName, clinic?.Name ?? "", 1, remaining, due, clinic?.Language)
                        : PatientMessages.InstallmentDueSoon(invoice.Patient.FirstName, clinic?.Name ?? "", 1, remaining, due, clinic?.Language);

                    var result = await SendMultiChannelNotificationAsync(invoice.Patient, msg.Subject, msg.Text, null, msg,
                        invoice.Id, "Invoice", NotificationType.PaymentDue);
                    if (result.Success) sentCount++; else failedCount++;
                });
            }

            _logger.LogInformation("Payment due reminders completed. Sent: {Sent}, Failed: {Failed}", sentCount, failedCount);
            return ApiResponse.SuccessResponse($"Payment reminders sent: {sentCount}, Failed: {failedCount}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in payment due reminders job");
            return ApiResponse.FailResponse("Something went wrong. Try again.");
        }
    }

    /// <summary>One patient's problem (a bad number, a row that can't be saved) must not stop everyone else's reminders.</summary>
    private async Task OneAsync(string id, Func<Task> send)
    {
        try
        {
            await send();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Reminder for {Id} failed; going on with the next one", id);
            foreach (var entry in _context.ChangeTracker.Entries().Where(e => e.State != EntityState.Unchanged).ToList())
                entry.State = entry.State == EntityState.Added ? EntityState.Detached : EntityState.Unchanged;
        }
    }

    private readonly Dictionary<string, Clinic?> _clinicCache = new();

    private async Task<Clinic?> GetClinicAsync(string clinicId)
    {
        if (!_clinicCache.TryGetValue(clinicId, out var clinic))
        {
            clinic = await _context.Clinics.AsNoTracking().FirstOrDefaultAsync(c => c.Id == clinicId);
            _clinicCache[clinicId] = clinic;
        }
        return clinic;
    }

    public async Task<ApiResponse> SendBirthdayGreetingsAsync()
    {
        try
        {
            _logger.LogInformation("Starting birthday greetings job");
            
            // A birth date is saved as midnight in Cairo, which in UTC is the evening before: take both
            // days from the database and compare in clinic time.
            var today = ClinicClock.Today;
            var before = today.AddDays(-1);
            var patients = (await _context.Patients
                .Where(p => !p.IsDeleted
                    && p.DateOfBirth.HasValue
                    && ((p.DateOfBirth.Value.Month == today.Month && p.DateOfBirth.Value.Day == today.Day)
                        || (p.DateOfBirth.Value.Month == before.Month && p.DateOfBirth.Value.Day == before.Day))
                    && p.Status == PatientStatus.Active)
                .ToListAsync())
                .Where(p => ClinicClock.ToLocal(p.DateOfBirth!.Value) is var born && born.Month == today.Month && born.Day == today.Day)
                .ToList();

            var sentCount = 0;
            var failedCount = 0;

            foreach (var patient in patients)
            {
                await OneAsync(patient.Id, async () =>
                {
                    var clinic = await GetClinicAsync(patient.ClinicId);
                    if (!ClinicCanMessage(clinic) || !(await _clinicMessaging.GetSettingsAsync(patient.ClinicId)).BirthdayGreetings) return;
                    var (subject, message) = PatientMessages.BirthdayGreeting(patient.FirstName, clinic!.Name, clinic.Language);
                    var result = await SendMultiChannelNotificationAsync(patient, subject, message, null);
                    if (result.Success) sentCount++; else failedCount++;
                });
            }

            _logger.LogInformation("Birthday greetings completed. Sent: {Sent}, Failed: {Failed}", sentCount, failedCount);
            return ApiResponse.SuccessResponse($"Birthday greetings sent: {sentCount}, Failed: {failedCount}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in birthday greetings job");
            return ApiResponse.FailResponse("Something went wrong. Try again.");
        }
    }

    public async Task<ApiResponse> SendHolidayGreetingsAsync()
    {
        // Placeholder for holiday greetings - implement based on clinic's calendar
        return ApiResponse.SuccessResponse("Holiday greetings job completed");
    }

    public async Task<ApiResponse> SendTreatmentRemindersAsync()
    {
        try
        {
            _logger.LogInformation("Starting treatment reminders job");
            
            // Remind patients about rubber bands, cleaning, etc.
            var patients = await _context.Patients
                .Where(p => !p.IsDeleted && p.Status == PatientStatus.Active)
                .ToListAsync();

            var sentCount = 0;
            var failedCount = 0;

            foreach (var patient in ClinicClock.Today.DayOfWeek == DayOfWeek.Monday ? patients : [])
            {
                await OneAsync(patient.Id, async () =>
                {
                    var clinic = await GetClinicAsync(patient.ClinicId);
                    if (!ClinicCanMessage(clinic) || !(await _clinicMessaging.GetSettingsAsync(patient.ClinicId)).WeeklyTreatmentTips) return;
                    var (subject, message) = PatientMessages.WeeklyTip(patient.FirstName, clinic!.Name, clinic.Language);
                    var result = await SendMultiChannelNotificationAsync(patient, subject, message, null);
                    if (result.Success) sentCount++; else failedCount++;
                });
            }

            _logger.LogInformation("Treatment reminders completed. Sent: {Sent}, Failed: {Failed}", sentCount, failedCount);
            return ApiResponse.SuccessResponse($"Treatment reminders sent: {sentCount}, Failed: {failedCount}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in treatment reminders job");
            return ApiResponse.FailResponse("Something went wrong. Try again.");
        }
    }

    public async Task<ApiResponse> ProcessAllRemindersAsync()
    {
        var results = new List<ApiResponse>
        {
            await SendAppointmentRemindersAsync(),
            await SendMissedAppointmentNotificationsAsync(),
            await SendPaymentDueRemindersAsync(),
            await SendTreatmentRemindersAsync()
        };

        // Only run monthly/birthday on specific days
        if (DateTime.UtcNow.Day == 1)
        {
            results.Add(await SendMonthlyReportNotificationsAsync());
        }

        results.Add(await SendBirthdayGreetingsAsync());

        var totalSent = results.Where(r => r.Success).Count();
        return ApiResponse.SuccessResponse($"All reminders processed. Successful jobs: {totalSent}/{results.Count}");
    }

    private async Task<ApiResponse> SendMultiChannelNotificationAsync(Patient patient, string subject, string message,
        Appointment? appointment, PatientMessage? structured = null,
        string? relatedEntityId = null, string? relatedEntityType = null, NotificationType? type = null,
        bool inAppEvenIfNotSent = true)
    {
        var channels = _channelFactory.GetAvailableChannels().ToList();
        var results = new List<ApiResponse>();

        foreach (var channel in channels)
        {
            try
            {
                string recipient = "";
                var metadata = new Dictionary<string, string>();

                switch (channel.Channel)
                {
                    case NotificationChannel.Email:
                        if (!string.IsNullOrEmpty(patient.Email))
                        {
                            recipient = patient.Email;
                            metadata["channel"] = "email";
                        }
                        break;
                    case NotificationChannel.WhatsApp:
                        if (!string.IsNullOrEmpty(patient.Phone))
                        {
                            recipient = patient.Phone;
                            // clinic_id: sent from the clinic's own WhatsApp number when it connected one.
                            metadata = structured != null
                                ? WhatsAppNotificationChannel.ToMetadata(structured, patient.ClinicId)
                                : new Dictionary<string, string>
                                {
                                    ["channel"] = "whatsapp",
                                    [WhatsAppNotificationChannel.ClinicIdKey] = patient.ClinicId,
                                };
                        }
                        break;
                    case NotificationChannel.SMS:
                        if (!string.IsNullOrEmpty(patient.Phone))
                        {
                            recipient = patient.Phone;
                            metadata["channel"] = "sms";
                        }
                        break;
                    case NotificationChannel.Push:
                        if (!string.IsNullOrEmpty(patient.DeviceToken))
                        {
                            recipient = patient.DeviceToken;
                        }
                        break;
                }

                if (!string.IsNullOrEmpty(recipient))
                {
                    var result = await channel.SendAsync(recipient, subject, message, metadata);
                    results.Add(result);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending via {Channel}", channel.Channel);
                results.Add(ApiResponse.FailResponse($"{channel.Channel} failed"));
            }
        }

        // A failed send that will be retried shouldn't add a new in-app notification each time.
        if (!inAppEvenIfNotSent && results.Count > 0 && !results.Any(r => r.Success))
            return ApiResponse.FailResponse("All channels failed");

        // Create in-app notification
        var inAppNotification = new Notification
        {
            // Patients without a portal account have no UserId; notifications.user_id is
            // NOT NULL, so saving failed and aborted the whole reminder job.
            UserId = patient.UserId ?? $"patient:{patient.Id}",
            ClinicId = patient.ClinicId,
            Title = subject,
            Message = message,
            Type = type ?? (appointment != null ? NotificationType.AppointmentReminder : NotificationType.General),
            Channel = NotificationChannel.InApp,
            IsRead = false,
            RelatedEntityId = relatedEntityId ?? appointment?.Id,
            RelatedEntityType = relatedEntityType ?? (appointment != null ? "Appointment" : null)
        };
        inAppNotification.CreatedBy = "system";
        await _unitOfWork.Notifications.AddAsync(inAppNotification);
        await _unitOfWork.CommitAsync();

        return results.Any(r => r.Success) 
            ? ApiResponse.SuccessResponse("Notification sent via at least one channel")
            : ApiResponse.FailResponse("All channels failed");
    }
}