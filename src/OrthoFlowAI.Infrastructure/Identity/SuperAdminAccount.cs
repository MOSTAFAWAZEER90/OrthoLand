using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Data;

namespace OrthoFlowAI.Infrastructure.Identity;

/// <summary>
/// Seeding creates the super admin once and never touches an existing account. These keep its
/// login in step with the Seed settings afterwards, at every start of a site outside Development.
/// </summary>
public static class SuperAdminAccount
{
    /// <summary>Run before seeding: the one super admin there is gets the email in Seed:SuperAdminEmail.</summary>
    public static async Task UseConfiguredEmailAsync(UserManager<ApplicationIdentityUser> users, SeedOptions options, ILogger log)
    {
        var holder = await users.FindByEmailAsync(options.SuperAdminEmail);
        if (holder?.Role == nameof(UserRole.SuperAdmin)) return;

        if (holder is not null)
        {
            // Old demo data may hold the address. Its password is public, so nobody can sign in with it and it
            // can give the address up. Anyone else's account is left alone.
            if (!await HasPublicPasswordAsync(users, holder))
            {
                log.LogError("Seed:SuperAdminEmail belongs to another user of the site. Choose a different address.");
                return;
            }
            holder.Email = holder.UserName = $"old-{holder.Id}@deleted.invalid";
            if (!Done(await users.UpdateAsync(holder), "free the super admin's email", log)) return;
        }

        var admins = await users.Users.Where(u => u.Role == nameof(UserRole.SuperAdmin)).Take(2).ToListAsync();
        if (admins.Count != 1) return; // none yet: seeding creates it
        admins[0].Email = admins[0].UserName = options.SuperAdminEmail;
        if (Done(await users.UpdateAsync(admins[0]), "change the super admin's email", log))
            log.LogWarning("The super admin's email is now Seed:SuperAdminEmail.");
    }

    /// <summary>
    /// When the super admin still has one of the public passwords, switch to Seed:SuperAdminPassword.
    /// A password chosen on the site itself is never replaced.
    /// </summary>
    public static async Task ReplacePublicPasswordAsync(UserManager<ApplicationIdentityUser> users, SeedOptions options, ILogger log)
    {
        var admin = await users.FindByEmailAsync(options.SuperAdminEmail);
        if (admin is not { Role: nameof(UserRole.SuperAdmin) } || !await HasPublicPasswordAsync(users, admin)) return;

        var trial = KnownPasswords.OpensTrialAdmin(options, admin, options.SuperAdminPassword);
        if (string.IsNullOrWhiteSpace(options.SuperAdminPassword) || (KnownPasswords.IsPublic(options.SuperAdminPassword) && !trial))
        {
            log.LogError("The super admin still has a publicly known password and can't log in. Put a new strong password in Seed:SuperAdminPassword and restart.");
            return;
        }
        if (trial)
            log.LogWarning("Anyone can sign in as the super admin: its password is publicly known (Seed:AllowPublicSuperAdminPassword). Change it before real clinics join.");
        if (await users.CheckPasswordAsync(admin, options.SuperAdminPassword)) return;

        var token = await users.GeneratePasswordResetTokenAsync(admin);
        if (Done(await users.ResetPasswordAsync(admin, token, options.SuperAdminPassword), "replace the super admin's public password", log))
            log.LogWarning("The super admin's public password was replaced with Seed:SuperAdminPassword.");
    }

    private static async Task<bool> HasPublicPasswordAsync(UserManager<ApplicationIdentityUser> users, ApplicationIdentityUser user)
    {
        foreach (var known in KnownPasswords.All)
            if (await users.CheckPasswordAsync(user, known)) return true;
        return false;
    }

    private static bool Done(IdentityResult result, string what, ILogger log)
    {
        if (!result.Succeeded)
            log.LogError("Could not {What}: {Errors}", what, string.Join("; ", result.Errors.Select(e => e.Description)));
        return result.Succeeded;
    }
}
