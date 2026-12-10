using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OrthoFlowAI.Api.Services;
using OrthoFlowAI.Api.Storage;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;

namespace OrthoFlowAI.Tests;

/// <summary>A patient's file goes to another clinic only when its own clinic says yes, and only that file.</summary>
public sealed class PatientFileExchangeTests : IDisposable
{
    private const string ClinicC = "clinic-c";
    private static readonly FileExchangeUser OwnerA = new("owner-a", TestDb.ClinicA, true);   // has the file
    private static readonly FileExchangeUser DoctorA2 = new("doctor-a2", TestDb.ClinicA, false); // another doctor there
    private static readonly FileExchangeUser OwnerB = new("owner-b", TestDb.ClinicB, true);   // asks
    private static readonly FileExchangeUser OwnerC = new("owner-c", ClinicC, true);          // a stranger

    private readonly string _root = Path.Combine(Path.GetTempPath(), "orthoflow-tests-" + Guid.NewGuid().ToString("N"));
    private readonly PrivateFileStore _files;
    private readonly TestDb _db = new();

    public PatientFileExchangeTests() => _files = new PrivateFileStore(_root, _root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private async Task<T> AsAsync<T>(FileExchangeUser who, Func<PatientFileExchange, Task<T>> act)
    {
        await using var ctx = _db.Create(who.ClinicId);
        if (!who.IsOwner) await ctx.ApplyDoctorScopeAsync(who.UserId);
        var services = new ServiceCollection().AddScoped(_ => _db.Create()).BuildServiceProvider();
        return await act(new PatientFileExchange(ctx, services.GetRequiredService<IServiceScopeFactory>(), _files, NullLogger<PatientFileExchange>.Instance));
    }

    private async Task SeedAsync()
    {
        await using var ctx = _db.Create();
        foreach (var (clinic, n) in new[] { (TestDb.ClinicA, "a"), (TestDb.ClinicB, "b"), (ClinicC, "c") })
        {
            ctx.Clinics.Add(new Clinic { Id = clinic, Name = "Clinic " + n, ShareCode = "CODE222" + n.ToUpperInvariant(), Language = "English" });
            ctx.Users.Add(ClinicSecurityTests.Login("owner-" + n, clinic, UserRole.ClinicOwner));
            ctx.ApplicationUsers.Add(new ApplicationUser { Id = "owner-" + n, FirstName = "Owner", LastName = n, ClinicId = clinic });
            ctx.Doctors.Add(new Doctor { Id = "d-" + n, ClinicId = clinic, UserId = "owner-" + n });
        }
        ctx.ApplicationUsers.Add(new ApplicationUser { Id = "doctor-a2", FirstName = "Second", LastName = "A", ClinicId = TestDb.ClinicA });
        ctx.Doctors.Add(new Doctor { Id = "d-a2", ClinicId = TestDb.ClinicA, UserId = "doctor-a2" });

        ctx.Patients.AddRange(
            new Patient { Id = "mona", ClinicId = TestDb.ClinicA, FirstName = "Mona", LastName = "Ali", Phone = "0101 234 5678", AssignedDoctorId = "d-a",
                Diagnosis = "Crowding", Notes = "owes us money", UserId = "login-mona", TotalTreatmentCost = 9000, AmountPaid = 1000, AmountRemaining = 8000 },
            new Patient { Id = "other", ClinicId = TestDb.ClinicA, FirstName = "Other", LastName = "Person", Phone = "01099999999", AssignedDoctorId = "d-a" });
        ctx.TreatmentVisits.AddRange(
            new TreatmentVisit { ClinicId = TestDb.ClinicA, PatientId = "mona", DoctorId = "d-a", VisitDate = DateTime.UtcNow.AddDays(-30), DoctorNotes = "wire 14" },
            new TreatmentVisit { ClinicId = TestDb.ClinicA, PatientId = "other", DoctorId = "d-a", VisitDate = DateTime.UtcNow.AddDays(-30), DoctorNotes = "not yours" });
        ctx.Invoices.Add(new Invoice { ClinicId = TestDb.ClinicA, PatientId = "mona", InvoiceNumber = "1", TotalAmount = 9000 });

        var key = await _files.SaveAsync(new MemoryStream([1, 2, 3]), "photos", TestDb.ClinicA, ".jpg");
        ctx.Photos.Add(new Photo { ClinicId = TestDb.ClinicA, PatientId = "mona", Url = key, FileName = "smile.jpg" });
        foreach (var type in new[] { DocumentType.XRay, DocumentType.Invoice, DocumentType.ConsentForm })
        {
            var doc = await _files.SaveAsync(new MemoryStream([4]), "documents", TestDb.ClinicA, ".pdf");
            ctx.Documents.Add(new Document { ClinicId = TestDb.ClinicA, PatientId = "mona", FileUrl = doc, FileName = type + ".pdf", Type = type, UploadedById = "owner-a" });
        }
        await ctx.SaveChangesAsync();
    }

    private static CreatePatientFileRequest Ask(string phone = "+201012345678", bool agreed = true, string code = "code-222a") =>
        new() { ClinicCode = code, PatientName = "Mona Ali", PatientPhone = phone, PatientAgreed = agreed };

    private async Task<string> AskedAsync()
    {
        await SeedAsync();
        var sent = await AsAsync(OwnerB, x => x.CreateAsync(OwnerB, Ask()));
        Assert.True(sent.Success, sent.Message);
        await using var ctx = _db.Create();
        return ctx.PatientFileRequests.Single().Id;
    }

    private Task<ApiResponse> ApproveAsync(FileExchangeUser who, string id, string patient = "mona", bool agreed = true) =>
        AsAsync(who, x => x.ApproveAsync(who, id, new ApprovePatientFileRequest { PatientId = patient, PatientAgreed = agreed }));

    private Task<ApiResponse<string>> ReceiveAsync(FileExchangeUser who, string id, string? into = null) =>
        AsAsync(who, x => x.ReceiveAsync(who, id, into));

    [Fact]
    public async Task The_whole_way_copies_the_medical_file_and_nothing_else()
    {
        var id = await AskedAsync();

        var incoming = Assert.Single((await AsAsync(OwnerA, x => x.GetAsync(OwnerA))).Incoming);
        Assert.Equal("mona", Assert.Single(incoming.Candidates).PatientId); // found by phone, written differently
        Assert.True((await ApproveAsync(OwnerA, id)).Success);

        var received = await ReceiveAsync(OwnerB, id);
        Assert.True(received.Success, received.Message);

        await using var b = _db.Create(TestDb.ClinicB);
        var copy = Assert.Single(b.Patients);
        Assert.Equal((received.Data, "Mona", "Crowding"), (copy.Id, copy.FirstName, copy.Diagnosis));
        Assert.NotEqual("mona", copy.Id);
        Assert.Null(copy.UserId);
        Assert.Null(copy.Notes);
        Assert.Equal(0, copy.TotalTreatmentCost + copy.AmountPaid + copy.AmountRemaining);
        Assert.Empty(b.Invoices);

        Assert.Equal("[Clinic a - Owner a] wire 14", Assert.Single(b.TreatmentVisits).DoctorNotes);
        var photo = Assert.Single(b.Photos);
        Assert.StartsWith("photos/" + TestDb.ClinicB, photo.Url); // its own copy of the file
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(_files.ResolvePath(photo.Url)!));
        Assert.Equal(DocumentType.XRay, Assert.Single(b.Documents).Type); // not the invoice, not the consent form

        // The first clinic's file is untouched.
        await using var a = _db.Create(TestDb.ClinicA);
        Assert.Equal("owes us money", a.Patients.Single(p => p.Id == "mona").Notes);
        Assert.Equal(2, a.Patients.Count());
    }

    [Fact]
    public async Task Nothing_can_be_received_before_the_other_doctor_agrees()
    {
        var id = await AskedAsync();
        Assert.False((await ReceiveAsync(OwnerB, id)).Success);
        await using var b = _db.Create(TestDb.ClinicB);
        Assert.Empty(b.Patients);
    }

    [Fact]
    public async Task The_asking_clinic_cant_approve_its_own_request_and_a_stranger_can_do_nothing()
    {
        var id = await AskedAsync();
        Assert.False((await ApproveAsync(OwnerB, id)).Success);
        Assert.False((await ApproveAsync(OwnerC, id)).Success);
        Assert.False((await AsAsync(OwnerC, x => x.PreviewAsync(OwnerC, id, "mona"))).Success);
        Assert.False((await AsAsync(OwnerB, x => x.PreviewAsync(OwnerB, id, "mona"))).Success);
        Assert.False((await AsAsync(OwnerC, x => x.DeclineAsync(OwnerC, id, null))).Success);
        Assert.False((await AsAsync(OwnerC, x => x.CancelAsync(OwnerC, id))).Success);

        Assert.True((await ApproveAsync(OwnerA, id)).Success);
        Assert.False((await ReceiveAsync(OwnerC, id)).Success);
        Assert.False((await ReceiveAsync(OwnerA, id)).Success);
        var page = await AsAsync(OwnerC, x => x.GetAsync(OwnerC));
        Assert.Empty(page.Incoming);
        Assert.Empty(page.Outgoing);
    }

    [Fact]
    public async Task A_file_is_received_once()
    {
        var id = await AskedAsync();
        await ApproveAsync(OwnerA, id);
        Assert.True((await ReceiveAsync(OwnerB, id)).Success);
        Assert.False((await ReceiveAsync(OwnerB, id)).Success);
        await using var b = _db.Create(TestDb.ClinicB);
        Assert.Single(b.Patients);
    }

    [Fact]
    public async Task An_approval_can_be_taken_back_and_old_ones_expire()
    {
        var id = await AskedAsync();
        await ApproveAsync(OwnerA, id);
        Assert.True((await AsAsync(OwnerA, x => x.DeclineAsync(OwnerA, id, "changed my mind"))).Success);
        Assert.False((await ReceiveAsync(OwnerB, id)).Success);

        Assert.True((await AsAsync(OwnerB, x => x.CreateAsync(OwnerB, Ask()))).Success);
        string second;
        await using (var ctx = _db.Create())
        {
            var row = ctx.PatientFileRequests.Single(r => r.Status == PatientFileRequestStatus.Pending);
            second = row.Id;
        }
        await ApproveAsync(OwnerA, second);
        await using (var ctx = _db.Create())
        {
            ctx.PatientFileRequests.Single(r => r.Id == second).ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
            await ctx.SaveChangesAsync();
        }
        Assert.False((await ReceiveAsync(OwnerB, second)).Success);
    }

    [Fact]
    public async Task The_answer_doesnt_say_whether_the_patient_exists_there()
    {
        await SeedAsync();
        var known = await AsAsync(OwnerB, x => x.CreateAsync(OwnerB, Ask()));
        var unknown = await AsAsync(OwnerB, x => x.CreateAsync(OwnerB, Ask(phone: "01155555555")));
        Assert.Equal((known.Success, known.Message), (unknown.Success, unknown.Message));
        Assert.All((await AsAsync(OwnerB, x => x.GetAsync(OwnerB))).Outgoing, r => Assert.Empty(r.Candidates));
    }

    [Fact]
    public async Task Another_doctor_of_the_clinic_neither_sees_the_request_nor_can_approve_it()
    {
        var id = await AskedAsync(); // Mona is the owner's patient, not doctor-a2's
        Assert.Empty((await AsAsync(DoctorA2, x => x.GetAsync(DoctorA2))).Incoming);
        Assert.False((await ApproveAsync(DoctorA2, id)).Success);
    }

    [Fact]
    public async Task The_patients_agreement_a_real_code_and_another_clinic_are_required()
    {
        await SeedAsync();
        Assert.False((await AsAsync(OwnerB, x => x.CreateAsync(OwnerB, Ask(agreed: false)))).Success);
        Assert.False((await AsAsync(OwnerB, x => x.CreateAsync(OwnerB, Ask(code: "WRONG")))).Success);
        Assert.False((await AsAsync(OwnerB, x => x.CreateAsync(OwnerB, Ask(code: "CODE222B")))).Success);
        Assert.True((await AsAsync(OwnerB, x => x.CreateAsync(OwnerB, Ask()))).Success);
        Assert.False((await AsAsync(OwnerB, x => x.CreateAsync(OwnerB, Ask()))).Success); // already asked
    }

    [Fact]
    public async Task Adding_to_an_existing_patient_keeps_what_was_written_and_refuses_other_clinics_patients()
    {
        var id = await AskedAsync();
        await using (var ctx = _db.Create())
        {
            ctx.Patients.Add(new Patient { Id = "my-mona", ClinicId = TestDb.ClinicB, FirstName = "Mona", LastName = "A.", Diagnosis = "Mine" });
            await ctx.SaveChangesAsync();
        }
        await ApproveAsync(OwnerA, id);
        Assert.False((await ReceiveAsync(OwnerB, id, into: "other")).Success);
        Assert.True((await ReceiveAsync(OwnerB, id, into: "my-mona")).Success);
        await using var b = _db.Create(TestDb.ClinicB);
        var mine = Assert.Single(b.Patients);
        Assert.Equal(("Mine", "0101 234 5678"), (mine.Diagnosis, mine.Phone));
    }

    [Fact]
    public async Task Both_sides_are_told_inside_their_own_clinic()
    {
        var id = await AskedAsync();
        await ApproveAsync(OwnerA, id);
        await using var ctx = _db.Create();
        Assert.Equal([("owner-a", TestDb.ClinicA), ("owner-b", TestDb.ClinicB)],
            ctx.Notifications.Select(n => new { n.UserId, n.ClinicId }).AsEnumerable().Select(n => (n.UserId, n.ClinicId)).OrderBy(n => n.UserId));
        Assert.DoesNotContain(ctx.Notifications, n => n.Message.Contains("Mona"));
        Assert.Equal(2, ctx.AuditLogs.Count(l => l.EntityName == "PatientFileRequest"));
    }
}
