using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Infrastructure.Data;

namespace OrthoFlowAI.Tests;

/// <summary>A doctor sees only their own patients and those patients' records.</summary>
public class DoctorScopeTests
{
    private const string DrOmar = "doc-omar", DrSara = "doc-sara";

    private static async Task<TestDb> SeedAsync()
    {
        var db = new TestDb();
        await using var ctx = db.Create();
        ctx.Doctors.AddRange(
            new Doctor { Id = DrOmar, ClinicId = TestDb.ClinicA, UserId = "user-omar" },
            new Doctor { Id = DrSara, ClinicId = TestDb.ClinicA, UserId = "user-sara" });

        Patient P(string id, string? doctor) => new() { Id = id, ClinicId = TestDb.ClinicA, FirstName = id, AssignedDoctorId = doctor };
        ctx.Patients.AddRange(
            P("omar-assigned", DrOmar),
            P("sara-assigned", DrSara),
            P("unassigned-booked-with-omar", null),
            P("unassigned-nobody", null));

        ctx.Appointments.AddRange(
            new Appointment { ClinicId = TestDb.ClinicA, PatientId = "unassigned-booked-with-omar", DoctorId = DrOmar, AppointmentDate = DateTime.UtcNow.AddDays(1) },
            new Appointment { ClinicId = TestDb.ClinicA, PatientId = "sara-assigned", DoctorId = DrSara, AppointmentDate = DateTime.UtcNow.AddDays(1) });
        ctx.Invoices.AddRange(
            new Invoice { ClinicId = TestDb.ClinicA, PatientId = "omar-assigned", InvoiceNumber = "1" },
            new Invoice { ClinicId = TestDb.ClinicA, PatientId = "sara-assigned", InvoiceNumber = "2" });
        await ctx.SaveChangesAsync();
        return db;
    }

    private static async Task<ApplicationDbContext> AsDoctorAsync(TestDb db, string userId)
    {
        var ctx = db.Create(TestDb.ClinicA);
        await ctx.ApplyDoctorScopeAsync(userId);
        return ctx;
    }

    [Fact]
    public async Task Doctor_sees_assigned_and_booked_patients_only()
    {
        var db = await SeedAsync();
        await using var omar = await AsDoctorAsync(db, "user-omar");
        var ids = await omar.Patients.Select(p => p.Id).OrderBy(x => x).ToListAsync();
        Assert.Equal(["omar-assigned", "unassigned-booked-with-omar"], ids);
    }

    [Fact]
    public async Task Another_doctors_patient_cannot_be_opened_by_id()
    {
        var db = await SeedAsync();
        await using var omar = await AsDoctorAsync(db, "user-omar");
        Assert.Null(await omar.Patients.FirstOrDefaultAsync(p => p.Id == "sara-assigned"));
    }

    [Fact]
    public async Task Records_of_other_doctors_patients_are_hidden()
    {
        var db = await SeedAsync();
        await using var omar = await AsDoctorAsync(db, "user-omar");
        Assert.All(await omar.Appointments.ToListAsync(), a => Assert.NotEqual("sara-assigned", a.PatientId));
        Assert.Equal("omar-assigned", (await omar.Invoices.SingleAsync()).PatientId);
    }

    [Fact]
    public async Task Owner_and_reception_still_see_everyone()
    {
        var db = await SeedAsync();
        await using var owner = db.Create(TestDb.ClinicA); // no doctor scope
        Assert.Equal(4, await owner.Patients.CountAsync());
        Assert.Equal(2, await owner.Invoices.CountAsync());
    }

    [Fact]
    public async Task Doctor_user_without_a_doctor_profile_sees_no_patients()
    {
        var db = await SeedAsync();
        await using var stranger = await AsDoctorAsync(db, "user-without-profile");
        Assert.Equal(0, await stranger.Patients.CountAsync());
    }

    [Fact]
    public async Task Patient_added_by_a_doctor_is_assigned_to_them_and_stays_visible()
    {
        var db = await SeedAsync();
        await using var omar = await AsDoctorAsync(db, "user-omar");
        var added = TestDb.Patient(TestDb.ClinicA, "New");
        omar.Patients.Add(added);
        await omar.SaveChangesAsync();

        Assert.Equal(DrOmar, added.AssignedDoctorId);
        Assert.NotNull(await omar.Patients.FirstOrDefaultAsync(p => p.Id == added.Id));
    }
}
