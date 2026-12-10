using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrthoFlowAI.Infrastructure.Services;
using OrthoFlowAI.Infrastructure.Settings;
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

    [Theory]
    [InlineData("owner1@demo.example", "Owner@123", true)]
    [InlineData("owner1@demo.example", "Admin@123", false)] // only their own one
    [InlineData("admin@orthoflow.ai", "Owner@123", false)]
    [InlineData("doctor@realclinic.com", "Owner@123", false)]
    [InlineData("owner1@demo.example.evil.com", "Owner@123", false)]
    [InlineData("owner1@notdemo.example", "Owner@123", false)]
    [InlineData(null, "Owner@123", false)]
    public async Task The_demo_password_opens_the_demo_clinics_and_nothing_else(string? email, string password, bool opens)
    {
        Assert.Equal(opens, KnownPasswords.OpensDemo(email, password));
        var result = await new NoPublicPasswordValidator(new Env("Production"))
            .ValidateAsync(null!, new ApplicationIdentityUser { Email = email }, password);
        Assert.Equal(opens, result.Succeeded);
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

    private static EmailService Email(string sendGridKey = "", string smtpHost = "") => new(
        Options.Create(new SendGridSettings { ApiKey = sendGridKey, FromEmail = "noreply@test.test", FromName = "Test" }),
        Options.Create(new SmtpSettings { Host = smtpHost }),
        NullLogger<EmailService>.Instance);

    [Fact]
    public async Task Email_without_settings_reports_not_sent()
    {
        var email = Email();
        Assert.False(email.IsConfigured);
        Assert.False(await email.SendEmailAsync("someone@test.test", "s", "b"));
    }

    [Fact]
    public void Email_with_a_mail_server_is_configured() =>
        Assert.True(Email(smtpHost: "smtp.test.test").IsConfigured);

    [Fact]
    public void Reset_messages_dont_tell_who_has_an_account() =>
        Assert.StartsWith("If this email has an account", AuthService.ResetLinkSentMessage);
}
