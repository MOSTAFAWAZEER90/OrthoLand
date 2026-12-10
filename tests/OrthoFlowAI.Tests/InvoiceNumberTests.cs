using Microsoft.AspNetCore.Http;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Infrastructure.Services;
using UnitOfWork = OrthoFlowAI.Infrastructure.Repositories.UnitOfWork;

namespace OrthoFlowAI.Tests;

/// <summary>Every clinic counts its own invoices from 1 and never reuses a number.</summary>
public class InvoiceNumberTests
{
    private static async Task<string> CreateAsync(TestDb test, string clinicId)
    {
        await using var db = test.Create(clinicId);
        var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
        http.HttpContext.Items["ClinicId"] = clinicId;
        var result = await new InvoiceService(new UnitOfWork(db, http)).CreateAsync(new Invoice { PatientId = "p", TotalAmount = 100 });
        Assert.True(result.Success);
        return result.Data!.InvoiceNumber;
    }

    [Fact]
    public async Task Two_clinics_have_their_own_numbers()
    {
        var test = new TestDb();
        Assert.Equal("INV-000001", await CreateAsync(test, TestDb.ClinicA));
        Assert.Equal("INV-000002", await CreateAsync(test, TestDb.ClinicA));
        Assert.Equal("INV-000001", await CreateAsync(test, TestDb.ClinicB));
    }

    [Fact]
    public async Task A_deleted_invoice_keeps_its_number_and_older_shapes_are_ignored()
    {
        var test = new TestDb();
        await using (var db = test.Create())
        {
            db.Invoices.AddRange(
                new Invoice { ClinicId = TestDb.ClinicA, PatientId = "p", InvoiceNumber = "INV-000007", IsDeleted = true },
                new Invoice { ClinicId = TestDb.ClinicA, PatientId = "p", InvoiceNumber = "INV-2026-950" });
            await db.SaveChangesAsync();
        }
        Assert.Equal("INV-000008", await CreateAsync(test, TestDb.ClinicA));
    }
}
