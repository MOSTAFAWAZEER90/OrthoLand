using Microsoft.AspNetCore.Http;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Application.Messaging;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Repositories;
using OrthoFlowAI.Infrastructure.Services;

namespace OrthoFlowAI.Tests;

public class AppointmentAndMoneyTests
{
    private static readonly DateTime Ten = DateTime.UtcNow.Date.AddDays(3).AddHours(10);

    private static UnitOfWork Work(ApplicationDbContext ctx) => new(ctx, new HttpContextAccessor());

    private static async Task<TestDb> TwoAppointmentsAsync(AppointmentStatus secondStatus = AppointmentStatus.Scheduled)
    {
        var db = new TestDb();
        await using var ctx = db.Create();
        ctx.ApplicationUsers.Add(new ApplicationUser { Id = "u1", FirstName = "Omar", LastName = "Ali" });
        ctx.Doctors.Add(new Doctor { Id = "d1", ClinicId = TestDb.ClinicA, UserId = "u1" });
        ctx.Patients.Add(new Patient { Id = "p1", ClinicId = TestDb.ClinicA, FirstName = "Mona", LastName = "X", TotalTreatmentCost = 1000, AmountRemaining = 1000 });
        Appointment At(string id, DateTime when, AppointmentStatus status) => new()
        {
            Id = id, ClinicId = TestDb.ClinicA, PatientId = "p1", DoctorId = "d1", AppointmentDate = when, EndTime = when.AddMinutes(30),
            Duration = 30, Status = status, Reminder1DaySent = true, Reminder2HoursSent = true,
        };
        ctx.Appointments.AddRange(At("a1", Ten, AppointmentStatus.Scheduled), At("a2", Ten.AddHours(1), secondStatus));
        await ctx.SaveChangesAsync();
        return db;
    }

    [Fact]
    public async Task Moving_onto_a_busy_time_is_refused()
    {
        var db = await TwoAppointmentsAsync();
        await using var ctx = db.Create(TestDb.ClinicA);
        var result = await new AppointmentService(Work(ctx)).UpdateAsync("a1", new UpdateAppointmentRequest { AppointmentDate = Ten.AddMinutes(45) });
        Assert.False(result.Success);
        Assert.Equal("The selected time slot is not available.", result.Message);
    }

    [Fact]
    public async Task Moving_within_its_own_time_works_and_the_patient_is_reminded_again()
    {
        var db = await TwoAppointmentsAsync();
        await using var ctx = db.Create(TestDb.ClinicA);
        // Overlaps only with itself.
        var result = await new AppointmentService(Work(ctx)).UpdateAsync("a1", new UpdateAppointmentRequest { AppointmentDate = Ten.AddMinutes(15) });
        Assert.True(result.Success, result.Message);
        Assert.Equal(Ten.AddMinutes(45), result.Data!.EndTime);
        Assert.False(result.Data.Reminder1DaySent || result.Data.Reminder2HoursSent);
    }

    [Fact]
    public async Task A_missed_patients_time_can_be_used_again()
    {
        var db = await TwoAppointmentsAsync(AppointmentStatus.NoShow);
        await using var ctx = db.Create(TestDb.ClinicA);
        Assert.True((await new AppointmentService(Work(ctx)).CheckAvailabilityAsync("d1", Ten.AddHours(1), 30)).Data);
    }

    [Fact]
    public async Task Status_and_notes_can_be_changed_without_touching_the_time()
    {
        var db = await TwoAppointmentsAsync();
        await using var ctx = db.Create(TestDb.ClinicA);
        var result = await new AppointmentService(Work(ctx)).UpdateAsync("a1", new UpdateAppointmentRequest { Status = AppointmentStatus.Completed, Notes = "ok" });
        Assert.True(result.Success, result.Message);
        Assert.Equal(AppointmentStatus.Completed, result.Data!.Status);
        Assert.True(result.Data.Reminder1DaySent);
    }

    [Fact]
    public async Task A_payment_updates_the_patients_balance_and_protects_the_invoice()
    {
        var db = await TwoAppointmentsAsync();
        await using (var seed = db.Create())
        {
            seed.Invoices.Add(new Invoice { Id = "i1", ClinicId = TestDb.ClinicA, PatientId = "p1", InvoiceNumber = "1", TotalAmount = 1000, RemainingAmount = 1000 });
            await seed.SaveChangesAsync();
        }
        await using var ctx = db.Create(TestDb.ClinicA);
        var service = new InvoiceService(Work(ctx));
        var paid = await service.AddPaymentAsync(new Payment { InvoiceId = "i1", ClinicId = TestDb.ClinicA, PatientId = "p1", Amount = 400 });
        Assert.True(paid.Success, paid.Message);

        var patient = ctx.Patients.Single();
        Assert.Equal((400m, 600m), (patient.AmountPaid, patient.AmountRemaining));
        Assert.Equal(PaymentStatus.Partial, ctx.Invoices.Single().PaymentStatus);
        Assert.False((await service.DeleteAsync("i1")).Success); // the money would disappear from the books
    }

    // ── "You have a follow-up tomorrow at 5" ──

    [Theory]
    [InlineData(1, "بكرة")]
    [InlineData(0, "النهاردة")]
    [InlineData(2, "بعد بكرة")]
    public void The_reminder_says_the_day_the_way_people_say_it(int days, string word)
    {
        var now = new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);
        var msg = PatientMessages.AppointmentReminder("منى", "عيادة النور", "أحمد", new DateTime(2026, 12, 10, 15, 0, 0, DateTimeKind.Utc).AddDays(days),
            "Arabic", type: AppointmentType.FollowUp, nowUtc: now);
        Assert.Contains($"عندك إعادة كشف {word} (", msg.Text);
        Assert.Contains("5:00", msg.Text);
        Assert.Contains(word, msg.Subject);
        Assert.Equal(4, msg.TemplateParameters.Count); // the WhatsApp template's fields stay the same
    }

    [Fact]
    public void Tomorrow_is_counted_in_clinic_time_not_utc()
    {
        // 23:30 in Cairo is still the same evening; 22:30 UTC is already after midnight there.
        var now = new DateTime(2026, 12, 10, 21, 30, 0, DateTimeKind.Utc);
        var msg = PatientMessages.AppointmentReminder("Mona", "Smile", null, new DateTime(2026, 12, 10, 22, 30, 0, DateTimeKind.Utc), "en", nowUtc: now);
        Assert.Contains("tomorrow", msg.Text);
    }
}
