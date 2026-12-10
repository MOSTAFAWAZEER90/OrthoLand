using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OrthoFlowAI.Api.Controllers;
using OrthoFlowAI.Api.Hubs;
using OrthoFlowAI.Api.Middleware;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Identity;
using OrthoFlowAI.Infrastructure.Services;

namespace OrthoFlowAI.Tests;

/// <summary>Nobody gets into an account, a clinic or a patient that isn't theirs.</summary>
public class ClinicSecurityTests
{
    internal static ControllerContext As(string userId, string clinicId, string role)
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new(ClaimTypes.NameIdentifier, userId), new("ClinicId", clinicId), new(ClaimTypes.Role, role),
                 new(AccountStatus.StampClaim, AccountStatus.StampOf("stamp-" + userId))], "Test")),
        };
        http.Items["ClinicId"] = clinicId;
        return new ControllerContext { HttpContext = http };
    }

    internal static ApplicationIdentityUser Login(string id, string clinicId, UserRole role, bool active = true) => new()
    {
        Id = id, UserName = id, Email = id + "@t.test", FirstName = id, LastName = "T", ClinicId = clinicId, Role = role.ToString(), IsActive = active, SecurityStamp = "stamp-" + id,
    };

    // ── Every door is locked unless it is on this list ──

    [Fact]
    public void Only_these_endpoints_answer_without_a_login()
    {
        string[] expected =
        [
            "Auth.ForgotPassword", "Auth.Login", "Auth.Refresh", "Auth.Register", "Auth.ResetPassword",
            "Payments.PaymobCallback", "Payments.PaymobReturn", "Photos.GetFile", "Subscriptions.GetPlans", "Subscriptions.Webhook",
        ];

        var open = typeof(AuthController).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any())
                .Where(m => m.GetCustomAttribute<AllowAnonymousAttribute>() != null
                            || c.GetCustomAttribute<AllowAnonymousAttribute>() != null
                            || (c.GetCustomAttribute<AuthorizeAttribute>() == null && m.GetCustomAttribute<AuthorizeAttribute>() == null))
                .Select(m => $"{c.Name.Replace("Controller", "")}.{m.Name}"))
            .OrderBy(x => x, StringComparer.Ordinal).ToList();

        Assert.Equal(expected.OrderBy(x => x, StringComparer.Ordinal), open);
    }

    [Fact]
    public void Live_connections_can_only_listen()
    {
        // Joining groups or sending from the browser let one clinic listen to (or write to) another.
        var callable = typeof(NotificationHub).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(m => m.Name).Except(["OnConnectedAsync", "OnDisconnectedAsync"]);
        Assert.Equal(["Ping"], callable);
    }

    // ── A stopped login stops now ──

    [Theory]
    [InlineData(true, "c1", 200)]
    [InlineData(false, "c1", 401)]  // stopped
    [InlineData(true, "c2", 401)]   // moved to another clinic since the token was made
    public async Task Stopped_logins_are_refused_at_once(bool active, string accountClinic, int expected)
    {
        var userId = Guid.NewGuid().ToString();
        var db = new TestDb();
        await using var ctx = db.Create();
        ctx.Users.Add(Login(userId, accountClinic, UserRole.Receptionist, active));
        await ctx.SaveChangesAsync();

        var http = As(userId, "c1", "Receptionist").HttpContext;
        http.RequestServices = new ServiceCollection().AddSingleton(ctx).AddLogging().BuildServiceProvider();
        http.Response.Body = new MemoryStream();
        await new TenantMiddleware(_ => Task.CompletedTask, NullLogger<TenantMiddleware>.Instance).InvokeAsync(http);

        Assert.Equal(expected, http.Response.StatusCode);
    }

    [Fact]
    public async Task Deleted_login_is_refused()
    {
        await using var ctx = new TestDb().Create();
        Assert.False(await AccountStatus.WorksAsync(ctx, "nobody-" + Guid.NewGuid(), "c1", "x"));
    }

    // ── The same person in two clinics is two separate files ──

    private static async Task<TestDb> SamePatientInTwoClinicsAsync()
    {
        var db = new TestDb();
        await using var ctx = db.Create();
        foreach (var (clinic, n) in new[] { (TestDb.ClinicA, "a"), (TestDb.ClinicB, "b") })
        {
            ctx.Clinics.Add(new Clinic { Id = clinic, Name = "Clinic " + n });
            ctx.Users.Add(Login("owner-" + n, clinic, UserRole.ClinicOwner));
            ctx.Users.Add(Login("desk-" + n, clinic, UserRole.Receptionist));
            ctx.Users.Add(Login("patient-" + n, clinic, UserRole.Patient));
            ctx.ApplicationUsers.Add(new ApplicationUser { Id = "owner-" + n, FirstName = "Owner", LastName = n, ClinicId = clinic, Role = UserRole.ClinicOwner, IsActive = true });
            ctx.Patients.Add(new Patient
            {
                Id = "mona-" + n, ClinicId = clinic, FirstName = "Mona", LastName = "Ali", Phone = "01012345678",
                UserId = "patient-" + n, Diagnosis = "diagnosis " + n,
            });
            ctx.ChatMessages.Add(new ChatMessage { ClinicId = clinic, PatientId = "mona-" + n, SenderId = "patient-" + n, ReceiverId = "owner-" + n, Message = "secret " + n });
            ctx.EmergencyRequests.Add(new EmergencyRequest { Id = "em-" + n, ClinicId = clinic, PatientId = "mona-" + n, Description = "help " + n, Status = "Submitted" });
        }
        await ctx.SaveChangesAsync();
        return db;
    }

    [Fact]
    public async Task Each_clinic_sees_only_its_own_file_of_the_same_person()
    {
        var db = await SamePatientInTwoClinicsAsync();
        await using var a = db.Create(TestDb.ClinicA);
        var mine = Assert.Single(a.Patients.Where(p => p.Phone == "01012345678"));
        Assert.Equal("diagnosis a", mine.Diagnosis);
    }

    [Fact]
    public async Task Patient_messages_of_another_clinic_are_not_found()
    {
        var db = await SamePatientInTwoClinicsAsync();
        await using var ctx = db.Create(TestDb.ClinicA);
        var api = new PatientContactController(ctx) { ControllerContext = As("owner-a", TestDb.ClinicA, "ClinicOwner") };

        Assert.IsType<NotFoundObjectResult>(await api.Get("mona-b"));
        Assert.IsType<NotFoundObjectResult>(await api.Reply("mona-b", new StaffMessageRequest { Message = "hi" }));
        Assert.IsType<NotFoundObjectResult>(await api.Resolve("mona-b", "em-b"));
        Assert.IsType<NotFoundObjectResult>(await api.Resolve("mona-a", "em-b"));

        var ok = Assert.IsType<OkObjectResult>(await api.Get("mona-a"));
        var data = Assert.IsType<ApiResponse<PatientContactResponse>>(ok.Value).Data!;
        Assert.Equal("secret a", Assert.Single(data.Messages).Message);
    }

    [Fact]
    public async Task Staff_reply_reaches_only_that_patient()
    {
        var db = await SamePatientInTwoClinicsAsync();
        await using (var ctx = db.Create(TestDb.ClinicA))
        {
            var api = new PatientContactController(ctx) { ControllerContext = As("owner-a", TestDb.ClinicA, "ClinicOwner") };
            Assert.IsType<OkObjectResult>(await api.Reply("mona-a", new StaffMessageRequest { Message = "come tomorrow" }));
        }
        await using var all = db.Create();
        var sent = Assert.Single(all.ChatMessages.Where(m => m.Message == "come tomorrow"));
        Assert.Equal(("patient-a", TestDb.ClinicA), (sent.ReceiverId, sent.ClinicId));
        Assert.All(all.Notifications, n => Assert.Equal("patient-a", n.UserId));
    }

    [Fact]
    public async Task An_emergency_reaches_the_owner_and_reception_of_that_clinic_only()
    {
        var db = await SamePatientInTwoClinicsAsync();
        await using var ctx = db.Create(TestDb.ClinicA);
        var told = await new ClinicAlerts(ctx).AboutPatientAsync(ctx.Patients.Single(), "t", "m", NotificationType.Emergency);
        Assert.Equal(["desk-a", "owner-a"], told.OrderBy(x => x));
    }

    [Fact]
    public void Anonymous_ratings_dont_name_the_patient()
    {
        var map = typeof(FeedbackService).GetMethod("MapToResponse", BindingFlags.NonPublic | BindingFlags.Static)!;
        var shown = (FeedbackResponse)map.Invoke(null,
            [new Feedback { IsAnonymous = true, PatientId = "p1", Patient = new Patient { FirstName = "Mona", LastName = "Ali" }, Rating = 2 }])!;
        Assert.Equal("", shown.PatientId);
        Assert.DoesNotContain("Mona", shown.PatientName ?? "");
    }
}
