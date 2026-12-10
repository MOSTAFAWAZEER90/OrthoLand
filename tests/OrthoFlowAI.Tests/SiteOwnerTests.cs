using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Identity;
using OrthoFlowAI.Infrastructure.Services;
using OrthoFlowAI.Infrastructure.Settings;

namespace OrthoFlowAI.Tests;

/// <summary>What the site owner follows and does: who paid, extra days, and no patient's name anywhere.</summary>
public class SiteOwnerTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private static SystemOverviewService Service(ApplicationDbContext db) =>
        new(db, Options.Create(new SubscriptionPriceSettings { Monthly = new() { ["Starter"] = 500m } }));

    private static void AddClinic(ApplicationDbContext db, string id, SubscriptionStatus status, DateTime? end, bool active = true)
    {
        db.Clinics.Add(new Clinic { Id = id, Name = id, SubscriptionPlan = "Starter", SubscriptionStatus = status.ToString(), IsActive = active });
        db.Subscriptions.Add(new Subscription { ClinicId = id, Plan = SubscriptionPlan.Starter, Status = status, EndDate = end, NextBillingDate = end });
    }

    [Fact]
    public async Task Says_who_paid_and_who_did_not()
    {
        await using var db = new TestDb().Create();
        AddClinic(db, "paid", SubscriptionStatus.Active, Now.AddDays(20));
        AddClinic(db, "soon", SubscriptionStatus.Active, Now.AddDays(3));
        AddClinic(db, "trial", SubscriptionStatus.Trial, Now.AddDays(10));
        AddClinic(db, "late", SubscriptionStatus.PastDue, Now.AddDays(8));
        AddClinic(db, "ended", SubscriptionStatus.Active, Now.AddDays(-10));
        AddClinic(db, "grace-over", SubscriptionStatus.PastDue, Now.AddDays(-1));
        AddClinic(db, "stopped", SubscriptionStatus.Active, Now.AddDays(20), active: false);
        await db.SaveChangesAsync();

        var overview = await Service(db).OverviewAsync();

        string State(string id) => overview.Clinics.Single(c => c.ClinicId == id).Billing.State;
        Assert.Equal(BillingStates.Paid, State("paid"));
        Assert.Equal(BillingStates.Paid, State("soon"));
        Assert.Equal(BillingStates.Trial, State("trial"));
        Assert.Equal(BillingStates.Grace, State("late"));
        Assert.Equal(BillingStates.Unpaid, State("ended"));
        Assert.Equal(BillingStates.Unpaid, State("grace-over"));
        Assert.Equal(BillingStates.Stopped, State("stopped"));
        Assert.Equal(["grace-over", "ended", "late", "soon"], overview.Alerts.Select(a => a.ClinicId));
        Assert.Equal(500m, overview.Clinics[0].Billing.MonthlyPrice);
    }

    [Fact]
    public async Task Extra_days_keep_a_late_clinic_open_and_the_payment_counts_from_the_day_it_was_due()
    {
        await using var db = new TestDb().Create();
        AddClinic(db, "late", SubscriptionStatus.Active, Now.AddDays(2), active: false);
        await db.SaveChangesAsync();
        var clinic = await db.Clinics.SingleAsync();

        var end = await SubscriptionRenewal.GiveDaysAsync(db, clinic, 15, Now, "test");
        await db.SaveChangesAsync();

        Assert.Equal(Now.AddDays(17), end);
        Assert.True(clinic.IsActive);
        Assert.False(SubscriptionRules.HasEnded(SubscriptionStatus.PastDue, end, Now.AddDays(16)));
        Assert.True(SubscriptionRules.HasEnded(SubscriptionStatus.PastDue, end, Now.AddDays(18)));

        // Ten more days, then it pays on the fifth day: its month is the one that was due.
        await SubscriptionRenewal.GiveDaysAsync(db, clinic, 10, Now.AddDays(1), "test");
        await db.SaveChangesAsync();
        var paidUntil = await SubscriptionRenewal.RenewAsync(db, clinic, 1, Now.AddDays(5), "test", 500m);

        Assert.Equal(Now.AddDays(2).AddMonths(1), paidUntil);
        Assert.Equal(nameof(SubscriptionStatus.Active), clinic.SubscriptionStatus);
    }

    [Fact]
    public async Task Activity_tells_what_happened_without_naming_a_patient()
    {
        await using var db = new TestDb().Create();
        AddClinic(db, TestDb.ClinicA, SubscriptionStatus.Active, Now.AddDays(20));
        AddClinic(db, TestDb.ClinicB, SubscriptionStatus.Active, Now.AddDays(20));
        db.Users.AddRange(
            new ApplicationIdentityUser { Id = "desk", ClinicId = TestDb.ClinicA, FirstName = "Mona", LastName = "Desk", Role = nameof(UserRole.Receptionist) },
            new ApplicationIdentityUser { Id = "pat", ClinicId = TestDb.ClinicB, FirstName = "SecretName", LastName = "SecretLast", Role = nameof(UserRole.Patient) });
        var patient = TestDb.Patient(TestDb.ClinicA, "SecretName");
        db.Patients.Add(patient);
        db.AuditLogs.AddRange(
            new AuditLog { ClinicId = TestDb.ClinicA, UserId = "desk", Action = "Updated", EntityName = "Patient", EntityId = patient.Id, PatientId = patient.Id, IpAddress = "10.9.8.7",
                OldValuesJson = """{"FirstName":"Old","Status":"New"}""", NewValuesJson = """{"FirstName":"SecretName","Status":"Active"}""", CreatedAt = Now.AddMinutes(-5) },
            new AuditLog { ClinicId = TestDb.ClinicB, UserId = "pat", Action = "Created", EntityName = "PainReport", NewValuesJson = """{"Description":"SecretPain"}""", CreatedAt = Now });
        await db.SaveChangesAsync();
        var service = Service(db);

        var all = await service.ActivityAsync(null, new ActivityLogFilter());
        Assert.Equal(["PainReport", "Patient"], all.Items.Select(i => i.EntityName));
        Assert.Equal("", all.Items[0].UserName);
        Assert.Equal(TestDb.ClinicB, all.Items[0].ClinicName);
        Assert.Equal("Mona Desk", all.Items[1].UserName);
        Assert.Equal(["Status"], all.Items[1].Changes.Select(c => c.Field));

        var everything = JsonSerializer.Serialize(new object?[]
        {
            all, await service.OverviewAsync(), await service.InsideAsync(TestDb.ClinicA), await service.InsideAsync(TestDb.ClinicB), await service.ChartsAsync(),
        });
        Assert.DoesNotContain("Secret", everything);
        Assert.DoesNotContain(patient.Id, everything);
        Assert.DoesNotContain("10.9.8.7", everything);

        Assert.Equal(["Patient"], (await service.ActivityAsync(TestDb.ClinicA, new ActivityLogFilter())).Items.Select(i => i.EntityName));
        Assert.Null(await service.InsideAsync("nobody"));
    }
}
