using System.Text;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Application.Messaging;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Imports;

namespace OrthoFlowAI.Tests;

public class PatientImportTests
{
    private static async Task<PatientImportPreview> PreviewAsync(byte[] file, TestDb? db = null)
    {
        await using var ctx = (db ?? new TestDb()).Create(TestDb.ClinicA);
        return await new PatientImport(ctx).PreviewAsync(file, TestDb.ClinicA);
    }

    private static byte[] Csv(string text) => Encoding.UTF8.GetBytes(text);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Our_template_is_read_back_without_its_example_line(bool arabic)
    {
        var rows = Spreadsheet.Read(PatientImport.Template(arabic));
        Assert.Equal(2, rows.Count);
        var filled = Spreadsheet.Write([rows[0], rows[1], ["Mona Ahmed Ali", "01012345678", "25/12/2005", "أنثى", "Cairo", "", "", "معدني", "", "15,000", "٥٠٠٠", "", ""]], arabic);

        var preview = await PreviewAsync(filled);
        var row = Assert.Single(preview.Rows);
        Assert.Empty(row.Problems);
        Assert.Empty(row.Warnings);
        Assert.Empty(preview.IgnoredColumns);
        Assert.Equal(("Mona", "Ahmed Ali", "01012345678"), (row.FirstName, row.LastName, row.Phone));
        Assert.Equal(new DateTime(2005, 12, 25), ClinicClock.ToLocal(row.DateOfBirth!.Value));
        Assert.Equal((Gender.Female, TreatmentType.Traditional, 15000m, 5000m), (row.Gender, row.TreatmentType, row.TotalTreatmentCost, row.AmountPaid));
    }

    [Fact]
    public async Task Csv_saved_by_arabic_excel_is_readable()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var file = Encoding.GetEncoding(1256).GetBytes("الاسم;رقم الموبايل;فصيلة الدم\r\nأحمد علي;1012345678;O+\r\n");
        var preview = await PreviewAsync(file);
        var row = Assert.Single(preview.Rows);
        Assert.Equal(("أحمد", "علي", "01012345678"), (row.FirstName, row.LastName, row.Phone)); // Excel ate the zero
        Assert.Equal(["فصيلة الدم"], preview.IgnoredColumns);
    }

    [Fact]
    public async Task Bad_rows_are_explained_and_unknown_values_are_not_guessed()
    {
        var preview = await PreviewAsync(Csv("""
            Clinic list 2026
            Name,Phone,Date of birth,Gender,Total,Paid,Email
            ,01012345678,,,,,
            Good One,01112345678,next week,???,100,200,bad@
            "Comma, Name",01212345678,2001-02-03,m,,,a@b.co
            """));
        Assert.Equal(3, preview.Rows.Count);
        Assert.Contains("The name is missing.", preview.Rows[0].Problems);
        Assert.Contains("The paid amount is more than the total cost.", preview.Rows[1].Problems);
        Assert.Contains("The email is not valid.", preview.Rows[1].Problems);
        Assert.Null(preview.Rows[1].DateOfBirth);
        Assert.Equal(2, preview.Rows[1].Warnings.Count);
        Assert.Empty(preview.Rows[2].Problems);
        Assert.Equal(Gender.Male, preview.Rows[2].Gender);
    }

    [Fact]
    public async Task Repeated_numbers_are_marked_in_the_file_and_in_this_clinic_only()
    {
        var db = new TestDb();
        await using (var ctx = db.Create())
        {
            ctx.Patients.Add(new Patient { ClinicId = TestDb.ClinicA, FirstName = "Old", LastName = "One", Phone = "+20 101 234 5678" });
            ctx.Patients.Add(new Patient { ClinicId = TestDb.ClinicB, FirstName = "Elsewhere", LastName = "", Phone = "01212345678" });
            await ctx.SaveChangesAsync();
        }
        var preview = await PreviewAsync(Csv("name,phone\nA,01012345678\nB,01112345678\nC,01112345678\nD,01212345678"), db);
        Assert.Equal([true, false, true, false], preview.Rows.Select(r => r.Duplicate));
    }

    [Fact]
    public async Task Saves_into_the_signed_in_clinic_and_all_or_nothing()
    {
        var db = new TestDb();
        await using (var ctx = db.Create(TestDb.ClinicA))
        {
            var import = new PatientImport(ctx);
            var bad = await import.SaveAsync(new PatientImportRequest { Rows = [new() { FirstName = "Ok", Phone = "01012345678" }, new() { FirstName = "" }] }, TestDb.ClinicA, "u");
            Assert.Equal((0, 1), (bad.Saved, bad.Refused.Count));
            Assert.Empty(db.Create().Patients);

            var good = await import.SaveAsync(new PatientImportRequest { Rows = [new() { FirstName = "Ok", Phone = "01012345678", TotalTreatmentCost = 100, AmountPaid = 30 }] }, TestDb.ClinicA, "u");
            Assert.Equal(1, good.Saved);
        }
        var saved = Assert.Single(db.Create().Patients);
        Assert.Equal((TestDb.ClinicA, 70m), (saved.ClinicId, saved.AmountRemaining));
    }

    [Fact]
    public async Task A_doctor_of_another_clinic_cant_be_chosen()
    {
        var db = new TestDb();
        await using (var seed = db.Create())
        {
            seed.Doctors.Add(new Doctor { Id = "d-b", ClinicId = TestDb.ClinicB, UserId = "x" });
            await seed.SaveChangesAsync();
        }
        await using var ctx = db.Create(TestDb.ClinicA);
        await Assert.ThrowsAsync<SpreadsheetException>(() => new PatientImport(ctx).SaveAsync(
            new PatientImportRequest { Rows = [new() { FirstName = "A" }], AssignedDoctorId = "d-b" }, TestDb.ClinicA, "u"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("just some text\nwithout columns")]
    [InlineData("PK not really a zip")]
    public async Task Files_that_arent_patient_lists_get_a_clear_answer(string text) =>
        await Assert.ThrowsAsync<SpreadsheetException>(() => PreviewAsync(Csv(text)));

    [Theory]
    [InlineData("38711", 2005, 12, 25)] // Excel's own way of storing a date
    [InlineData("٢٥/١٢/٢٠٠٥", 2005, 12, 25)]
    [InlineData("2005-12-25 00:00:00", 2005, 12, 25)]
    public void Dates_people_write(string text, int y, int m, int d) =>
        Assert.Equal(new DateTime(y, m, d), ClinicClock.ToLocal(PatientImport.ReadDate(text)!.Value));
}
