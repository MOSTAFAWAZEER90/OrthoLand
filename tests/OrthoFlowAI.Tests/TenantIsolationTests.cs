using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Domain.Entities;

namespace OrthoFlowAI.Tests;

/// <summary>
/// Regression tests for clinic (tenant) data isolation. Before the fix, the
/// soft-delete query filter silently replaced the tenant filter, so every clinic
/// could read every other clinic's patients.
/// </summary>
public class TenantIsolationTests
{
    [Fact]
    public async Task Clinic_user_only_sees_own_clinic_patients()
    {
        var db = new TestDb();
        await db.SeedTwoClinicsAsync();

        await using var clinicA = db.Create(TestDb.ClinicA);
        var names = await clinicA.Patients.Select(p => p.FirstName).OrderBy(n => n).ToListAsync();

        Assert.Equal(new[] { "A1", "A2" }, names);
    }

    [Fact]
    public async Task Clinic_user_cannot_load_other_clinic_patient_by_id()
    {
        var db = new TestDb();
        await db.SeedTwoClinicsAsync();

        string bId;
        await using (var admin = db.Create())
            bId = (await admin.Patients.SingleAsync(p => p.FirstName == "B1")).Id;

        await using var clinicA = db.Create(TestDb.ClinicA);
        Assert.Null(await clinicA.Patients.FirstOrDefaultAsync(p => p.Id == bId));
    }

    [Fact]
    public async Task Soft_deleted_rows_stay_hidden_together_with_tenant_filter()
    {
        var db = new TestDb();
        await db.SeedTwoClinicsAsync();

        await using var clinicA = db.Create(TestDb.ClinicA);
        Assert.DoesNotContain(await clinicA.Patients.ToListAsync(), p => p.IsDeleted);

        await using var noTenant = db.Create();
        Assert.DoesNotContain(await noTenant.Patients.ToListAsync(), p => p.IsDeleted);
    }

    [Fact]
    public async Task Without_tenant_all_clinics_are_visible_for_admin_and_background_jobs()
    {
        var db = new TestDb();
        await db.SeedTwoClinicsAsync();

        await using var noTenant = db.Create();
        Assert.Equal(3, await noTenant.Patients.CountAsync());
    }

    [Fact]
    public async Task Filter_uses_each_context_instance_own_tenant()
    {
        // EF caches the model (and the filter) once per context type; make sure the
        // tenant value is still read from the current instance, not the first one.
        var db = new TestDb();
        await db.SeedTwoClinicsAsync();

        await using var a = db.Create(TestDb.ClinicA);
        await using var b = db.Create(TestDb.ClinicB);

        Assert.Equal(2, await a.Patients.CountAsync());
        Assert.Equal(1, await b.Patients.CountAsync());
    }

    [Fact]
    public async Task New_rows_without_clinic_are_stamped_with_current_tenant()
    {
        var db = new TestDb();
        await using (var clinicA = db.Create(TestDb.ClinicA))
        {
            clinicA.Patients.Add(TestDb.Patient(clinicId: "", name: "New"));
            await clinicA.SaveChangesAsync();
        }

        await using var noTenant = db.Create();
        var saved = await noTenant.Patients.SingleAsync(p => p.FirstName == "New");
        Assert.Equal(TestDb.ClinicA, saved.ClinicId);
    }

    [Fact]
    public async Task Writing_another_clinics_row_is_rejected()
    {
        var db = new TestDb();
        await using var clinicA = db.Create(TestDb.ClinicA);
        clinicA.Patients.Add(TestDb.Patient(TestDb.ClinicB, "Intruder"));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => clinicA.SaveChangesAsync());
    }

    [Fact]
    public async Task Cannot_create_a_record_pointing_at_another_clinics_patient()
    {
        var db = new TestDb();
        var patientA = TestDb.Patient(TestDb.ClinicA, "A1");
        await using (var setup = db.Create())
        {
            setup.Patients.Add(patientA);
            await setup.SaveChangesAsync();
        }

        // Clinic B creates an invoice for clinic A's patient.
        await using var clinicB = db.Create(TestDb.ClinicB);
        clinicB.Invoices.Add(new Invoice { PatientId = patientA.Id, InvoiceNumber = "X-1", TotalAmount = 100 });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => clinicB.SaveChangesAsync());
    }

    [Fact]
    public async Task Cannot_move_a_record_to_another_clinics_patient()
    {
        var db = new TestDb();
        var patientA = TestDb.Patient(TestDb.ClinicA, "A1");
        var patientB = TestDb.Patient(TestDb.ClinicB, "B1");
        var invoiceB = new Invoice { ClinicId = TestDb.ClinicB, PatientId = patientB.Id, InvoiceNumber = "B-1", TotalAmount = 50 };
        await using (var setup = db.Create())
        {
            setup.Patients.AddRange(patientA, patientB);
            setup.Invoices.Add(invoiceB);
            await setup.SaveChangesAsync();
        }

        await using var clinicB = db.Create(TestDb.ClinicB);
        var invoice = await clinicB.Invoices.SingleAsync(i => i.Id == invoiceB.Id);
        invoice.PatientId = patientA.Id;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => clinicB.SaveChangesAsync());
    }

    [Fact]
    public async Task Same_clinic_references_and_unchanged_references_are_allowed()
    {
        var db = new TestDb();
        var patientB = TestDb.Patient(TestDb.ClinicB, "B1");
        await using (var setup = db.Create())
        {
            setup.Patients.Add(patientB);
            await setup.SaveChangesAsync();
        }

        await using var clinicB = db.Create(TestDb.ClinicB);
        var invoice = new Invoice { PatientId = patientB.Id, InvoiceNumber = "B-2", TotalAmount = 10 };
        clinicB.Invoices.Add(invoice);
        await clinicB.SaveChangesAsync();

        invoice.TotalAmount = 20; // edit without touching the patient link
        await clinicB.SaveChangesAsync();
        Assert.Equal(TestDb.ClinicB, invoice.ClinicId);
    }

    [Fact]
    public async Task Background_jobs_without_tenant_also_cannot_mix_clinics()
    {
        var db = new TestDb();
        var patientA = TestDb.Patient(TestDb.ClinicA, "A1");
        await using var noTenant = db.Create();
        noTenant.Patients.Add(patientA);
        await noTenant.SaveChangesAsync();

        noTenant.Invoices.Add(new Invoice { ClinicId = TestDb.ClinicB, PatientId = patientA.Id, InvoiceNumber = "X-2", TotalAmount = 1 });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => noTenant.SaveChangesAsync());
    }

    [Fact]
    public void Blank_clinic_id_means_no_tenant()
    {
        var db = new TestDb();
        using var context = db.Create("  ");
        Assert.Null(context.CurrentClinicId);
    }
}
