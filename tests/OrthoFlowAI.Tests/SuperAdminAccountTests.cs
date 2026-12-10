using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Identity;

namespace OrthoFlowAI.Tests;

/// <summary>The site owner's login follows the settings, and a public password opens it only when they ask for that.</summary>
public class SuperAdminAccountTests
{
    private sealed class Live : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static SeedOptions Settings(string password, bool allow) => new()
    {
        SuperAdminEmail = "owner@demo.com", SuperAdminPassword = password, AllowPublicSuperAdminPassword = allow,
    };

    private static async Task<ApplicationUserManager> SiteAsync(SeedOptions seed, params (string Email, UserRole Role, string Password)[] people)
    {
        var name = "admin-" + Guid.NewGuid();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHostEnvironment>(new Live());
        services.AddSingleton(Options.Create(seed));
        services.AddDataProtection();
        services.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(name));
        services.AddIdentityCore<ApplicationIdentityUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>()
            .AddPasswordValidator<NoPublicPasswordValidator>().AddDefaultTokenProviders().AddUserManager<ApplicationUserManager>();
        var users = services.BuildServiceProvider().CreateScope().ServiceProvider.GetRequiredService<ApplicationUserManager>();
        foreach (var (email, role, password) in people)
        {
            var user = new ApplicationIdentityUser { Email = email, UserName = email, FirstName = "A", LastName = "B", Role = role.ToString(), IsActive = true };
            user.PasswordHash = users.PasswordHasher.HashPassword(user, password); // as an old version left it, public or not
            Assert.True((await users.CreateAsync(user)).Succeeded);
        }
        return users;
    }

    private static async Task StartAsync(ApplicationUserManager users, SeedOptions seed)
    {
        await SuperAdminAccount.UseConfiguredEmailAsync(users, seed, NullLogger.Instance);
        await SuperAdminAccount.ReplacePublicPasswordAsync(users, seed, NullLogger.Instance);
    }

    private static async Task<bool> OpensAsync(ApplicationUserManager users, string email, string password) =>
        (await users.ValidateAndSignInAsync(email, password, lockoutOnFailure: false)).Succeeded;

    [Fact]
    public async Task Trial_site_the_owner_signs_in_with_the_chosen_login_and_nobody_else_gets_the_exception()
    {
        var seed = Settings("Owner@123", allow: true);
        var users = await SiteAsync(seed,
            ("admin@orthoflow.ai", UserRole.SuperAdmin, "Admin@123"),
            ("owner@demo.com", UserRole.ClinicOwner, "Owner@123"), // old demo data holds the address
            ("owner2@demo.com", UserRole.ClinicOwner, "Owner@123"));
        await StartAsync(users, seed);
        await StartAsync(users, seed); // a restart changes nothing more

        Assert.True(await OpensAsync(users, "owner@demo.com", "Owner@123"));
        Assert.Equal(nameof(UserRole.SuperAdmin), (await users.FindByEmailAsync("owner@demo.com"))!.Role);
        Assert.False(await OpensAsync(users, "owner@demo.com", "Admin@123"));
        Assert.False(await OpensAsync(users, "admin@orthoflow.ai", "Admin@123"));
        Assert.False(await OpensAsync(users, "owner2@demo.com", "Owner@123"));
        Assert.Equal(1, await users.Users.CountAsync(u => u.Role == nameof(UserRole.SuperAdmin)));
    }

    [Fact]
    public async Task Without_the_setting_the_public_password_stays_shut()
    {
        var seed = Settings("Owner@123", allow: false);
        var users = await SiteAsync(seed, ("owner@demo.com", UserRole.SuperAdmin, "Owner@123"));
        await StartAsync(users, seed);
        Assert.False(await OpensAsync(users, "owner@demo.com", "Owner@123"));
    }

    [Fact]
    public async Task A_password_chosen_on_the_site_is_never_put_back()
    {
        var seed = Settings("Owner@123", allow: true);
        var users = await SiteAsync(seed, ("owner@demo.com", UserRole.SuperAdmin, "Owner@123"));
        await StartAsync(users, seed);
        var me = (await users.FindByEmailAsync("owner@demo.com"))!;
        Assert.True((await users.ChangePasswordAsync(me, "Owner@123", "Strong#Pass9")).Succeeded);
        await StartAsync(users, seed);

        Assert.True(await OpensAsync(users, "owner@demo.com", "Strong#Pass9"));
        Assert.False(await OpensAsync(users, "owner@demo.com", "Owner@123"));
    }

    [Fact]
    public async Task A_strong_password_in_the_settings_takes_over_from_the_public_one()
    {
        var seed = Settings("Strong#Pass9", allow: true);
        var users = await SiteAsync(seed, ("owner@demo.com", UserRole.SuperAdmin, "Owner@123"));
        await StartAsync(users, seed);
        Assert.True(await OpensAsync(users, "owner@demo.com", "Strong#Pass9"));
        Assert.False(await OpensAsync(users, "owner@demo.com", "Owner@123"));
    }

    [Fact]
    public async Task A_real_persons_account_never_gives_up_its_email()
    {
        var seed = Settings("Owner@123", allow: true);
        var users = await SiteAsync(seed,
            ("admin@orthoflow.ai", UserRole.SuperAdmin, "Admin@123"),
            ("owner@demo.com", UserRole.ClinicOwner, "Their#Own1"));
        await StartAsync(users, seed);
        Assert.True(await OpensAsync(users, "owner@demo.com", "Their#Own1"));
        Assert.Equal(nameof(UserRole.ClinicOwner), (await users.FindByEmailAsync("owner@demo.com"))!.Role);
        Assert.False(await OpensAsync(users, "owner@demo.com", "Owner@123"));
    }
}
