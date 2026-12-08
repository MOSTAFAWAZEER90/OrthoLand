using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Services;

namespace OrthoFlowAI.Tests;

public class PatientCaseSummaryTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

    private static Patient Patient() => new()
    {
        Id = "p1",
        ClinicId = "c1",
        FirstName = "Mona",
        LastName = "Haddad",
        Email = "mona.private@mail.test",
        Phone = "01012345678",
        Address = "12 Secret Street",
        InsuranceNumber = "INS-998877",
        DateOfBirth = new DateTime(2010, 3, 1),
        Gender = Gender.Female,
        Diagnosis = "Class II div 1, crowding",
        TreatmentType = TreatmentType.Ceramic,
        TreatmentStartDate = new DateTime(2026, 1, 10),
        EstimatedEndDate = new DateTime(2027, 6, 1),
        Notes = "Mona is anxious; call her mother on 01198765432 or mom@mail.test",
        AmountRemaining = 5000,
    };

    private static string Build(Patient p) => PatientCaseSummary.Build(p,
        [
            new TreatmentVisit { PatientId = "p1", VisitDate = new DateTime(2026, 11, 1), WireChanged = true, PainLevel = PainLevel.Moderate, DoctorNotes = "Haddad girl doing well" },
            new TreatmentVisit { PatientId = "p1", VisitDate = new DateTime(2026, 10, 1), BracketReplaced = true, PainLevel = PainLevel.Mild },
        ],
        [new PainReport { PatientId = "p1", ReportDate = new DateTime(2026, 11, 20), PainLevel = PainLevel.Severe, HasBrokenWire = true }],
        [
            new Appointment { PatientId = "p1", AppointmentDate = new DateTime(2026, 11, 1), Status = AppointmentStatus.Completed },
            new Appointment { PatientId = "p1", AppointmentDate = new DateTime(2026, 11, 15), Status = AppointmentStatus.NoShow },
            new Appointment { PatientId = "p1", AppointmentDate = new DateTime(2026, 12, 20), Status = AppointmentStatus.Scheduled, Type = AppointmentType.Adjustment },
        ],
        Now);

    [Theory]
    [InlineData("Mona")]
    [InlineData("Haddad")]
    [InlineData("01012345678")]
    [InlineData("01198765432")]
    [InlineData("mail.test")]
    [InlineData("Secret Street")]
    [InlineData("INS-998877")]
    [InlineData("5000")]
    [InlineData("p1")]
    public void Nothing_that_identifies_the_patient_is_sent(string secret) =>
        Assert.DoesNotContain(secret, Build(Patient()), StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Clinical_facts_are_included()
    {
        var text = Build(Patient());
        Assert.Contains("Age: 16 years", text);
        Assert.Contains("Class II div 1", text);
        Assert.Contains("Ceramic", text);
        Assert.Contains("wire changed", text);
        Assert.Contains("broken wire", text);
        Assert.Contains("missed 1", text);
        Assert.Contains("Next: 2026-12-20", text);
        Assert.Contains("[patient]", text);
    }

    [Fact]
    public void Empty_file_still_builds() =>
        Assert.Contains("VISITS: none recorded", PatientCaseSummary.Build(new Patient { FirstName = "A", LastName = "B" }, [], [], [], Now));
}
