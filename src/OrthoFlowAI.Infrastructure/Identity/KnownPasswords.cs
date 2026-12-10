using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Data;

namespace OrthoFlowAI.Infrastructure.Identity;

/// <summary>
/// Passwords that are written in this repository (demo seed data) or were shown on the
/// login page. Anyone can read them, so no real account may use them.
/// </summary>
public static class KnownPasswords
{
    private static readonly HashSet<string> Public = new(StringComparer.Ordinal)
    {
        "Admin@123", "Owner@123", "Doctor@123", "Patient@123", "Staff@123",
        "Password@123", "P@ssw0rd", "Aa@12345",
    };

    public static IReadOnlyCollection<string> All => Public;

    public static bool IsPublic(string? password) => password is not null && Public.Contains(password);

    /// <summary>First exception: the made-up clinics, where there is nothing to protect.</summary>
    public static bool OpensDemo(string? email, string? password) =>
        password == DemoClinics.Password && email?.EndsWith("@" + DemoClinics.EmailDomain, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// Second exception, off unless its owner asks for it: on a trial site without real clinics the super admin
    /// may keep the easy password of the settings for a while (<see cref="SeedOptions.AllowPublicSuperAdminPassword"/>).
    /// </summary>
    public static bool OpensTrialAdmin(SeedOptions? seed, ApplicationIdentityUser user, string? password) =>
        seed is { AllowPublicSuperAdminPassword: true } && !string.IsNullOrEmpty(password) && password == seed.SuperAdminPassword
        && user.Role == nameof(UserRole.SuperAdmin) && string.Equals(user.Email, seed.SuperAdminEmail, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Refuses a publicly known password when a password is set or changed, except in
/// Development, where the demo seed data uses them, and for the demo clinics. Those keep
/// theirs: many people share them, and one changing it would shut out all the others.
/// </summary>
public class NoPublicPasswordValidator(Microsoft.Extensions.Hosting.IHostEnvironment env, IOptions<SeedOptions>? seed = null) : IPasswordValidator<ApplicationIdentityUser>
{
    public Task<IdentityResult> ValidateAsync(UserManager<ApplicationIdentityUser> manager, ApplicationIdentityUser user, string? password) =>
        Task.FromResult(
            KnownPasswords.OpensDemo(user.Email, password) ? IdentityResult.Success
            : KnownPasswords.OpensDemo(user.Email, DemoClinics.Password) && user.PasswordHash is { } now
              && manager.PasswordHasher.VerifyHashedPassword(user, now, DemoClinics.Password) != PasswordVerificationResult.Failed
                ? IdentityResult.Failed(new IdentityError { Code = "DemoPassword", Description = "The password of a demo account can't be changed: everyone trying the site uses it." })
            : KnownPasswords.IsPublic(password) && env.EnvironmentName != "Development" && !KnownPasswords.OpensTrialAdmin(seed?.Value, user, password)
                ? IdentityResult.Failed(new IdentityError { Code = "PublicPassword", Description = "This password is publicly known. Choose another one." })
            : IdentityResult.Success);
}
