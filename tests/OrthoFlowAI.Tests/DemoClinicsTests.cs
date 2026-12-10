using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OrthoFlowAI.Application.Messaging;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Identity;

namespace OrthoFlowAI.Tests;

/// <summary>The super admin's demo clinics: usable, quiet, and removed without touching real clinics.</summary>
public class DemoClinicsTests
{
    private static ServiceProvider Services()
    {
        var name = "demo-" + Guid.NewGuid();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(name));
        services.AddIdentityCore<ApplicationIdentityUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        services.AddScoped<ApplicationRoleManager>();
        services.AddScoped<DemoClinics>();
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Adds_working_accounts_then_removes_everything_but_real_clinics()
    {
        await using var provider = Services();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<ApplicationRoleManager>().SeedRolesAsync();
        var db = sp.GetRequiredService<ApplicationDbContext>();
        db.Clinics.Add(new() { Id = TestDb.ClinicA, Name = "Real", CreatedBy = "self-signup" });
        db.Patients.Add(TestDb.Patient(TestDb.ClinicA, "Real"));
        await db.SaveChangesAsync();

        var demo = sp.GetRequiredService<DemoClinics>();
        var added = await demo.AddAsync();
        Assert.NotNull(added);
        Assert.Null(await demo.AddAsync()); // not twice

        var users = sp.GetRequiredService<UserManager<ApplicationIdentityUser>>();
        var owner = await users.FindByEmailAsync("owner1@demo.example");
        Assert.True(await users.CheckPasswordAsync(owner!, added.Password));
        Assert.True(await users.IsInRoleAsync(owner!, nameof(UserRole.ClinicOwner)));

        // One patient of every clinic can open the patient's side.
        for (var n = 1; n <= added.Clinics; n++)
        {
            var login = await users.FindByEmailAsync($"patient{n}@demo.example");
            Assert.True(await users.IsInRoleAsync(login!, nameof(UserRole.Patient)));
            Assert.Equal(login!.ClinicId, (await db.Patients.SingleAsync(p => p.UserId == login.Id)).ClinicId);
        }

        // Nobody is messaged, no doctor is double-booked, and the money adds up.
        Assert.DoesNotContain(await db.ClinicMessagingSettings.ToListAsync(), s => s.WhatsAppEnabled || s.AppointmentReminder1Day || s.InstallmentReminders);
        var appointments = await db.Appointments.ToListAsync();
        Assert.Equal(appointments.Count, appointments.Select(a => (a.DoctorId, a.AppointmentDate)).Distinct().Count());
        Assert.DoesNotContain(appointments, a => ClinicClock.ToLocal(a.AppointmentDate).DayOfWeek == DayOfWeek.Friday);
        Assert.DoesNotContain(appointments, a => a.Status == AppointmentStatus.Completed && a.AppointmentDate > DateTime.UtcNow);
        foreach (var invoice in await db.Invoices.ToListAsync())
        {
            Assert.Equal(invoice.TotalAmount, invoice.PaidAmount + invoice.RemainingAmount);
            Assert.Equal(invoice.PaidAmount, await db.Payments.Where(p => p.InvoiceId == invoice.Id).SumAsync(p => p.Amount));
            Assert.Equal(invoice.RemainingAmount, await db.Installments.Where(p => p.InvoiceId == invoice.Id).SumAsync(p => p.Amount - p.PaidAmount));
        }

        // Their last two weeks are in the activity log, by their own people, and never ahead of the clock.
        var staff = await db.Users.Where(u => u.Role != nameof(UserRole.Patient)).Select(u => u.Id).ToListAsync();
        var trail = await db.AuditLogs.Where(a => a.ClinicId != null && a.UserId != null).ToListAsync();
        Assert.Equal(added.Clinics, trail.Select(a => a.ClinicId).Distinct().Count());
        Assert.All(trail, a => Assert.True(staff.Contains(a.UserId!) && a.CreatedAt <= DateTime.UtcNow));

        Assert.Equal(added.Clinics, await demo.RemoveAsync());
        Assert.Equal("Real", (await db.Clinics.IgnoreQueryFilters().SingleAsync()).Name);
        Assert.Equal("Real", (await db.Patients.IgnoreQueryFilters().SingleAsync()).FirstName);
        Assert.Empty(await db.Users.ToListAsync());
        Assert.Empty(await db.ApplicationUsers.IgnoreQueryFilters().ToListAsync());
        Assert.Empty(await db.Payments.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task At_startup_they_come_once_keep_their_edits_and_stay_away_when_removed()
    {
        await using var provider = Services();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<ApplicationRoleManager>().SeedRolesAsync();
        var db = sp.GetRequiredService<ApplicationDbContext>();
        var demo = sp.GetRequiredService<DemoClinics>();

        Assert.NotNull(await demo.AddOnceAsync());
        (await db.Patients.IgnoreQueryFilters().FirstAsync()).FirstName = "Edited";
        await db.SaveChangesAsync();

        // Clinics added by the version before this one get their activity once, at the next start.
        db.AuditLogs.RemoveRange(await db.AuditLogs.Where(a => a.Action == "DemoActivityAdded" || a.ClinicId != null).ToListAsync());
        await db.SaveChangesAsync();
        Assert.Null(await demo.AddOnceAsync());
        var trail = await db.AuditLogs.CountAsync();
        Assert.True(trail > 20);

        Assert.Null(await demo.AddOnceAsync()); // the site restarted
        Assert.Equal(trail, await db.AuditLogs.CountAsync());
        Assert.Equal(1, await db.Patients.IgnoreQueryFilters().CountAsync(p => p.FirstName == "Edited"));

        await demo.RemoveAsync();
        Assert.Null(await demo.AddOnceAsync()); // and again after they were removed
        Assert.Empty(await db.Clinics.IgnoreQueryFilters().ToListAsync());

        Assert.NotNull(await demo.AddAsync()); // the super admin's button still brings them back
    }
}
