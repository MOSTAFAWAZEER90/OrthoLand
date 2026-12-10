using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Services;
using OrthoFlowAI.Web.Components.Shared;
using OrthoFlowAI.Web.Localization;

namespace OrthoFlowAI.Tests;

public class ActivityLogTests
{
    private static readonly AuditActor Owner = new("owner-a");

    private static ApplicationDbContext As(TestDb db, string clinic, AuditActor? actor)
    {
        var ctx = db.Create(clinic);
        ctx.SetAuditActor(actor);
        return ctx;
    }

    private static async Task<(TestDb Db, string PatientId, string AppointmentId)> SeedAsync()
    {
        var db = new TestDb();
        await using var ctx = db.Create();
        ctx.ApplicationUsers.Add(new ApplicationUser { Id = "owner-a", FirstName = "Sara", LastName = "Owner", Role = UserRole.ClinicOwner, ClinicId = TestDb.ClinicA });
        var patient = TestDb.Patient(TestDb.ClinicA, "Mona");
        patient.Phone = "01012345678";
        ctx.Patients.Add(patient);
        var appt = new Appointment { ClinicId = TestDb.ClinicA, PatientId = patient.Id, AppointmentDate = DateTime.UtcNow.AddDays(2), Status = AppointmentStatus.Scheduled };
        ctx.Appointments.Add(appt);
        await ctx.SaveChangesAsync(); // no actor: seeding is not audited
        return (db, patient.Id, appt.Id);
    }

    [Fact]
    public async Task Saves_without_a_person_are_not_logged()
    {
        var (db, _, _) = await SeedAsync();
        await using var check = db.Create();
        Assert.Empty(check.AuditLogs);
    }

    [Fact]
    public async Task Edit_keeps_status_values_but_never_copies_personal_text()
    {
        var (db, patientId, apptId) = await SeedAsync();
        await using (var ctx = As(db, TestDb.ClinicA, Owner))
        {
            var p = await ctx.Patients.SingleAsync(x => x.Id == patientId);
            p.Phone = "01099999999";
            p.Status = PatientStatus.OnHold;
            var a = await ctx.Appointments.SingleAsync(x => x.Id == apptId);
            a.Status = AppointmentStatus.Cancelled;
            await ctx.SaveChangesAsync();
        }

        await using var check = db.Create();
        var logs = await check.AuditLogs.ToListAsync();
        Assert.Equal(2, logs.Count);
        Assert.All(logs, l => Assert.Equal(AuditActions.Updated, l.Action));
        Assert.All(logs, l => Assert.Equal(TestDb.ClinicA, l.ClinicId));
        Assert.All(logs, l => Assert.Equal(patientId, l.PatientId)); // the appointment is filed under its patient too

        var patientLog = logs.Single(l => l.EntityName == nameof(Patient));
        Assert.DoesNotContain("0109999", patientLog.NewValuesJson);
        Assert.DoesNotContain("0101234", patientLog.OldValuesJson);
        var changes = ActivityLogService.ParseChanges(patientLog.OldValuesJson, patientLog.NewValuesJson);
        Assert.Contains(changes, c => c.Field == "Phone" && c.From == null && c.To == null);
        Assert.Contains(changes, c => c.Field == "Status" && c.From == "Active" && c.To == "OnHold");
        Assert.DoesNotContain(changes, c => c.Field is "UpdatedAt" or "UpdatedBy");
    }

    [Fact]
    public async Task Adding_and_soft_deleting_are_logged_as_such()
    {
        var (db, patientId, _) = await SeedAsync();
        await using (var ctx = As(db, TestDb.ClinicA, Owner))
        {
            ctx.Patients.Add(TestDb.Patient(TestDb.ClinicA, "New"));
            (await ctx.Patients.SingleAsync(x => x.Id == patientId)).IsDeleted = true;
            await ctx.SaveChangesAsync();
        }

        await using var check = db.Create();
        var actions = await check.AuditLogs.Select(l => l.Action).OrderBy(a => a).ToListAsync();
        Assert.Equal([AuditActions.Created, AuditActions.Deleted], actions);
    }

    [Fact]
    public async Task Touching_only_reminder_flags_logs_nothing()
    {
        var (db, _, apptId) = await SeedAsync();
        await using (var ctx = As(db, TestDb.ClinicA, Owner))
        {
            (await ctx.Appointments.SingleAsync(x => x.Id == apptId)).Reminder1DaySent = true;
            await ctx.SaveChangesAsync();
        }
        await using var check = db.Create();
        Assert.Empty(check.AuditLogs);
    }

    [Fact]
    public async Task The_clinics_first_code_makes_itself_but_a_new_one_is_logged()
    {
        var db = new TestDb();
        await using (var seed = db.Create())
        {
            seed.Clinics.Add(new Clinic { Id = "code-clinic", Name = "A", Email = "a@x.com" });
            await seed.SaveChangesAsync();
        }
        foreach (var (code, logged) in new[] { ("AAAA2222", 0), ("BBBB3333", 1) })
        {
            await using (var ctx = As(db, "code-clinic", Owner))
            {
                (await ctx.Clinics.SingleAsync(c => c.Id == "code-clinic")).ShareCode = code;
                await ctx.SaveChangesAsync();
            }
            await using var check = db.Create();
            Assert.Equal(logged, await check.AuditLogs.CountAsync());
        }
    }

    [Fact]
    public async Task A_clinic_reads_only_its_own_log_with_names()
    {
        var (db, patientId, apptId) = await SeedAsync();
        await using (var ctx = As(db, TestDb.ClinicA, Owner))
        {
            (await ctx.Appointments.SingleAsync(x => x.Id == apptId)).Status = AppointmentStatus.Confirmed;
            await ctx.SaveChangesAsync();
        }

        await using (var b = db.Create(TestDb.ClinicB))
        {
            var other = await new ActivityLogService(b).GetAsync(TestDb.ClinicB, new ActivityLogFilter());
            Assert.Empty(other.Items);
        }

        await using var a = db.Create(TestDb.ClinicA);
        var page = await new ActivityLogService(a).GetAsync(TestDb.ClinicA, new ActivityLogFilter { PatientId = patientId });
        var entry = Assert.Single(page.Items);
        Assert.Equal("Sara Owner", entry.UserName);
        Assert.Equal("Mona Test", entry.PatientName);
        Assert.Equal("ClinicOwner", entry.UserRole);
    }

    [Fact]
    public async Task Opening_a_file_twice_in_half_an_hour_is_one_entry()
    {
        var (db, patientId, _) = await SeedAsync();
        for (var i = 0; i < 2; i++)
        {
            await using var ctx = As(db, TestDb.ClinicA, Owner);
            await new ActivityLogService(ctx).RecordPatientViewAsync(patientId, TestDb.ClinicA);
        }
        await using var check = db.Create();
        var log = Assert.Single(check.AuditLogs);
        Assert.Equal(AuditActions.Viewed, log.Action);
    }

    [Fact]
    public void Secret_fields_are_recognised() =>
        Assert.True(AuditRecorder.IsSecret("WhatsAppAccessTokenEncrypted"));

    [Fact]
    public void Every_activity_word_has_an_arabic_translation()
    {
        var keys = ActivityView.Verbs.Values.Concat(ActivityView.Things.Values).Concat(ActivityView.Fields.Values);
        var missing = keys.Where(k => !Arabic.Texts.ContainsKey(k)).ToList();
        Assert.Empty(missing);
    }
}
