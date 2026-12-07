using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using OrthoFlowAI.Infrastructure.Identity;

namespace OrthoFlowAI.Tests;

public class AccountSecurityTests
{
    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    [Theory]
    [InlineData("Admin@123")]
    [InlineData("Owner@123")]
    [InlineData("Patient@123")]
    public void Demo_passwords_are_known_to_be_public(string password) =>
        Assert.True(KnownPasswords.IsPublic(password));

    [Fact]
    public void Other_passwords_are_not_public() =>
        Assert.False(KnownPasswords.IsPublic("Strong#Pass9"));

    [Fact]
    public async Task Public_password_refused_outside_development()
    {
        var result = await new NoPublicPasswordValidator(new Env("Production")).ValidateAsync(null!, new ApplicationIdentityUser(), "Admin@123");
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Public_password_allowed_for_the_dev_seed()
    {
        var result = await new NoPublicPasswordValidator(new Env("Development")).ValidateAsync(null!, new ApplicationIdentityUser(), "Admin@123");
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task Strong_password_accepted_in_production()
    {
        var result = await new NoPublicPasswordValidator(new Env("Production")).ValidateAsync(null!, new ApplicationIdentityUser(), "Strong#Pass9");
        Assert.True(result.Succeeded);
    }
}
