using Microsoft.AspNetCore.Identity;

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

    public static bool IsPublic(string? password) => password is not null && Public.Contains(password);
}

/// <summary>
/// Refuses a publicly known password when a password is set or changed, except in
/// Development, where the demo seed data uses them.
/// </summary>
public class NoPublicPasswordValidator(Microsoft.Extensions.Hosting.IHostEnvironment env) : IPasswordValidator<ApplicationIdentityUser>
{
    public Task<IdentityResult> ValidateAsync(UserManager<ApplicationIdentityUser> manager, ApplicationIdentityUser user, string? password) =>
        Task.FromResult(KnownPasswords.IsPublic(password) && env.EnvironmentName != "Development"
            ? IdentityResult.Failed(new IdentityError { Code = "PublicPassword", Description = "This password is publicly known. Choose another one." })
            : IdentityResult.Success);
}
