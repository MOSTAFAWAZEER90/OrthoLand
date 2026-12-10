using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Api.Controllers;
using OrthoFlowAI.Api.Security;
using OrthoFlowAI.Api.Storage;
using OrthoFlowAI.Domain.Common;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Concurrency;
using OrthoFlowAI.Infrastructure.Identity;
using OrthoFlowAI.Infrastructure.Repositories;
using OrthoFlowAI.Infrastructure.Services;

namespace OrthoFlowAI.Tests;

/// <summary>What the attack round of the site broke once, so it can't break again unnoticed.</summary>
public class AbuseTests
{
    // ── Sessions ──

    [Fact]
    public async Task A_token_from_before_the_password_change_stops_working()
    {
        var id = "u-" + Guid.NewGuid();
        await using var db = new TestDb().Create();
        var user = ClinicSecurityTests.Login(id, "c1", UserRole.Doctor);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var old = AccountStatus.StampOf(user.SecurityStamp);
        Assert.True(await AccountStatus.WorksAsync(db, id, "c1", old));

        user.SecurityStamp = "changed";
        await db.SaveChangesAsync();
        AccountStatus.Forget(id);

        Assert.False(await AccountStatus.WorksAsync(db, id, "c1", old));
        Assert.False(await AccountStatus.WorksAsync(db, id, "c1", null));
        Assert.True(await AccountStatus.WorksAsync(db, id, "c1", AccountStatus.StampOf("changed")));
    }

    [Fact]
    public void A_signed_out_token_is_refused()
    {
        var token = Guid.NewGuid().ToString("N");
        Assert.False(AccountStatus.IsSignedOut(token));
        AccountStatus.SignOut(token, DateTime.UtcNow.AddHours(1));
        Assert.True(AccountStatus.IsSignedOut(token));
        Assert.False(AccountStatus.IsSignedOut(null));
    }

    // ── The same moment ──

    [Fact]
    public async Task Only_one_at_a_time_for_the_same_key()
    {
        int inside = 0, most = 0, done = 0;
        await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => Task.Run(async () =>
        {
            using var turn = await KeyedLock.EnterAsync("test-same-key");
            most = Math.Max(most, Interlocked.Increment(ref inside));
            await Task.Delay(1);
            Interlocked.Decrement(ref inside);
            done++;
        })));
        Assert.Equal((1, 40), (most, done));
    }

    [Fact]
    public async Task Another_key_never_waits_and_a_long_wait_gives_up()
    {
        using var held = await KeyedLock.EnterAsync("test-held");
        using var other = await KeyedLock.TryEnterAsync("test-other", TimeSpan.FromMilliseconds(50));
        Assert.NotNull(other);
        Assert.Null(await KeyedLock.TryEnterAsync("test-held", TimeSpan.FromMilliseconds(50)));
    }

    private static ActionExecutingContext Call(string method, string controller, string action, object? body, string user = "u1", string clinic = "c1")
    {
        var controllerContext = ClinicSecurityTests.As(user, clinic, "ClinicOwner");
        controllerContext.HttpContext.Request.Method = method;
        controllerContext.HttpContext.Request.Path = "/api/" + controller;
        return new ActionExecutingContext(
            new ActionContext(controllerContext.HttpContext, new RouteData(), new ControllerActionDescriptor { ControllerName = controller, ActionName = action }),
            [], new Dictionary<string, object?> { ["request"] = body }, new object());
    }

    private static async Task<IActionResult?> SaveAsync(ActionExecutingContext call, Func<Task<IActionResult>> save)
    {
        IActionResult? answer = null;
        await new OneAtATimeFilter().OnActionExecutionAsync(call, async () =>
            new ActionExecutedContext(call, [], new object()) { Result = answer = await save() });
        return call.Result ?? answer;
    }

    [Fact]
    public async Task A_double_click_saves_once_and_gives_the_same_answer()
    {
        var saved = 0;
        var user = Guid.NewGuid().ToString();
        Task<IActionResult?> Click(string name) => SaveAsync(Call("POST", "Patients", "Create", new { name }, user),
            async () => { await Task.Delay(5); saved++; return new OkObjectResult(saved); });

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Click("Mona")));
        Assert.Equal(1, saved);
        Assert.All(answers, a => Assert.Equal(1, Assert.IsType<OkObjectResult>(a).Value));

        await Click("Salma"); // something else is not a double click
        Assert.Equal(2, saved);
    }

    [Fact]
    public async Task A_refused_save_can_be_tried_again_at_once()
    {
        var tries = 0;
        var user = Guid.NewGuid().ToString();
        for (var i = 0; i < 2; i++)
            await SaveAsync(Call("POST", "Patients", "Create", new { x = 1 }, user), () => { tries++; return Task.FromResult<IActionResult>(new BadRequestObjectResult("no")); });
        Assert.Equal(2, tries);
    }

    [Fact]
    public void The_database_itself_notices_money_and_stock_changed_meanwhile()
    {
        using var db = new TestDb().Create();
        Assert.True(db.Model.FindEntityType(typeof(Invoice))!.FindProperty(nameof(Invoice.PaidAmount))!.IsConcurrencyToken);
        Assert.True(db.Model.FindEntityType(typeof(Patient))!.FindProperty(nameof(Patient.AmountPaid))!.IsConcurrencyToken);
        Assert.True(db.Model.FindEntityType(typeof(InventoryItem))!.FindProperty(nameof(InventoryItem.Quantity))!.IsConcurrencyToken);
    }

    // ── What is typed ──

    private sealed class Form
    {
        public AppointmentStatus Status { get; set; }
        public DateTime? Born { get; set; }
        public DateTime Optional { get; set; }
        public string? Notes { get; set; }
        public int PageSize { get; set; } = 10;
        public List<Form> Inner { get; set; } = [];
    }

    [Fact]
    public void Ordinary_input_passes() =>
        Assert.Null(InputGuardFilter.Problem("request", new Form { Born = new(1950, 1, 1), Notes = "ملاحظة", Inner = [new()] }));

    [Fact]
    public void Nonsense_is_refused()
    {
        Assert.Equal(InputGuardFilter.BadValueMessage, InputGuardFilter.Problem("r", new Form { Status = (AppointmentStatus)999 }));
        Assert.Equal(InputGuardFilter.BadDateMessage, InputGuardFilter.Problem("r", new Form { Born = new(1, 1, 1) }));
        Assert.Equal(InputGuardFilter.TooLongMessage, InputGuardFilter.Problem("r", new Form { Notes = new string('x', 9_000) }));
        Assert.Equal(InputGuardFilter.BadValueMessage, InputGuardFilter.Problem("r", new Form { Inner = [new() { Status = (AppointmentStatus)(-5) }] }));
    }

    [Theory]
    [InlineData("pageNumber", -1, 1)]
    [InlineData("page", 0, 1)]
    [InlineData("pageSize", int.MaxValue, InputGuardFilter.MaxPageSize)]
    [InlineData("count", -1, 1)]
    [InlineData("quantity", -4, -4)] // not a page: the form's own rules answer
    public void Page_numbers_stay_possible(string name, int sent, int used) => Assert.Equal(used, InputGuardFilter.KeepInRange(name, sent));

    [Fact]
    public void Page_size_inside_a_filter_is_kept_possible_too()
    {
        var form = new Form { PageSize = int.MaxValue };
        Assert.Null(InputGuardFilter.Problem("filter", form));
        Assert.Equal(InputGuardFilter.MaxPageSize, form.PageSize);
    }

    // ── Files ──

    [Theory]
    [InlineData(".png", "<html><script>alert(1)</script>", false)]
    [InlineData(".jpg", "MZ a program", false)]
    [InlineData(".pdf", "%PDF-1.7 ...........", true)]
    [InlineData(".pdf", "", false)]
    [InlineData(".exe", "MZ", false)]
    public async Task A_file_is_what_its_content_says(string extension, string content, bool accepted)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
        Assert.Equal(accepted, await FileSignature.MatchesAsync(stream, extension));
        Assert.Equal(0, stream.Position);
    }

    [Fact]
    public async Task A_real_png_is_accepted()
    {
        using var stream = new MemoryStream([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13]);
        Assert.True(await FileSignature.MatchesAsync(stream, ".PNG"));
    }

    // ── A doctor writes only for their own patients ──

    [Fact]
    public async Task A_doctor_cannot_write_for_a_colleagues_patient()
    {
        var shared = new TestDb();
        await using (var seed = shared.Create())
        {
            seed.Doctors.Add(new Doctor { Id = "d1", UserId = "doc-user", ClinicId = TestDb.ClinicA });
            foreach (var (id, doctor) in new[] { ("mine", "d1"), ("theirs", "d2") })
                seed.Patients.Add(new Patient { Id = id, ClinicId = TestDb.ClinicA, FirstName = id, LastName = "x", AssignedDoctorId = doctor });
            await seed.SaveChangesAsync();
        }

        await using (var ok = shared.Create(TestDb.ClinicA))
        {
            await ok.ApplyDoctorScopeAsync("doc-user");
            ok.Invoices.Add(new Invoice { PatientId = "mine", InvoiceNumber = "1", ClinicId = TestDb.ClinicA });
            // A new patient and their first invoice in one go.
            ok.Patients.Add(new Patient { Id = "new", ClinicId = TestDb.ClinicA, FirstName = "n", LastName = "n", AssignedDoctorId = "d1" });
            ok.Invoices.Add(new Invoice { PatientId = "new", InvoiceNumber = "2", ClinicId = TestDb.ClinicA });
            await ok.SaveChangesAsync();
        }

        await using var db = shared.Create(TestDb.ClinicA);
        await db.ApplyDoctorScopeAsync("doc-user");
        db.Appointments.Add(new Appointment { PatientId = "theirs", DoctorId = "d1", ClinicId = TestDb.ClinicA });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => db.SaveChangesAsync());
    }

    // ── Deleted patients ──

    [Fact]
    public async Task Nothing_new_is_written_for_a_deleted_patient_until_it_is_restored()
    {
        await using var db = new TestDb().Create(TestDb.ClinicA);
        var patient = new Patient { Id = "gone", ClinicId = TestDb.ClinicA, FirstName = "g", LastName = "g", IsDeleted = true };
        db.Patients.Add(patient);
        await db.SaveChangesAsync();

        Invoice New() => new() { PatientId = "gone", ClinicId = TestDb.ClinicA, InvoiceNumber = Guid.NewGuid().ToString() };
        db.Invoices.Add(New());
        await Assert.ThrowsAsync<Infrastructure.Data.NoLongerThereException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        db.SetAuditActor(new Infrastructure.Data.AuditActor("owner", null, null));
        (await db.Patients.IgnoreQueryFilters().SingleAsync()).IsDeleted = false;
        await db.SaveChangesAsync();
        Assert.Equal("Restored", (await db.AuditLogs.SingleAsync()).Action);
        db.Invoices.Add(New());
        await db.SaveChangesAsync();
    }

    // ── Money ──

    private static async Task<(InvoiceService Service, Infrastructure.Data.ApplicationDbContext Db)> MoneyAsync(InvoiceStatus status = InvoiceStatus.Sent)
    {
        var db = new TestDb().Create(TestDb.ClinicA);
        db.Patients.Add(new Patient { Id = "p", ClinicId = TestDb.ClinicA, FirstName = "p", LastName = "p" });
        db.Invoices.Add(new Invoice { Id = "i", PatientId = "p", ClinicId = TestDb.ClinicA, InvoiceNumber = "INV-000001", TotalAmount = 1000, RemainingAmount = 1000, Status = status });
        await db.SaveChangesAsync();
        return (new InvoiceService(new UnitOfWork(db, new HttpContextAccessor { HttpContext = new DefaultHttpContext() })), db);
    }

    [Fact]
    public async Task A_discount_bigger_than_the_total_is_refused()
    {
        var (service, _) = await MoneyAsync();
        Assert.False((await service.CreateAsync(new Invoice { PatientId = "p", ClinicId = TestDb.ClinicA, TotalAmount = 100, Discount = 500 })).Success);
    }

    [Fact]
    public async Task A_payment_belongs_to_the_invoices_patient()
    {
        var (service, db) = await MoneyAsync();
        Assert.True((await service.AddPaymentAsync(new Payment { InvoiceId = "i", PatientId = "someone-else", Amount = 100 })).Success);
        Assert.Equal("p", (await db.Payments.SingleAsync()).PatientId);
    }

    [Fact]
    public async Task A_cancelled_invoice_takes_no_money()
    {
        var (service, _) = await MoneyAsync(InvoiceStatus.Cancelled);
        Assert.False((await service.AddPaymentAsync(new Payment { InvoiceId = "i", Amount = 100 })).Success);
    }

    // ── Settings ──

    [Theory]
    [InlineData("OrthoFlowAI.Web")]
    [InlineData("OrthoFlowAI.Api")]
    public void No_other_site_may_call_the_api_by_default(string project)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(dir!.FullName, "src", project))) dir = dir.Parent;
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName, "src", project, "appsettings.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        Assert.Empty(json.RootElement.GetProperty("Cors").GetProperty("AllowedOrigins").EnumerateArray());
    }

    // ── Who may delete, sign or manage ──

    [Fact]
    public void Every_delete_says_who_may_do_it()
    {
        // A new delete button without a rule would be open to every employee.
        string[] everyStaffMember = ["Appointments.Delete", "Notifications.Delete"];

        var open = typeof(AuthController).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttributes<HttpDeleteAttribute>().Any())
                .Where(m => !m.GetCustomAttributes<AuthorizeAttribute>().Concat(c.GetCustomAttributes<AuthorizeAttribute>()).Any(a => a.Roles != null))
                .Select(m => $"{c.Name.Replace("Controller", "")}.{m.Name}"))
            .Except(everyStaffMember).ToList();
        Assert.Empty(open);
    }

    [Theory]
    [InlineData("Subscriptions", "ClinicOwner")]
    public void Paying_for_the_clinic_is_the_owners(string controller, string role)
    {
        var type = typeof(AuthController).Assembly.GetTypes().Single(t => t.Name == controller + "Controller");
        foreach (var route in new[] { "status", "checkout", "portal" })
        {
            var method = type.GetMethods().Single(m => m.GetCustomAttributes<HttpMethodAttribute>().Any(h => h.Template == route));
            Assert.Equal(role, method.GetCustomAttribute<AuthorizeAttribute>()?.Roles);
        }
    }

    // ── Fair share ──

    [Fact]
    public void Each_account_has_its_own_share_and_the_site_itself_none()
    {
        var one = ClinicSecurityTests.As("u1", "c1", "Doctor").HttpContext;
        one.Request.Path = "/api/patients";
        Assert.Equal("user:u1", FairShare.Who(one));

        var page = new DefaultHttpContext();
        page.Request.Path = "/patients";
        Assert.Null(FairShare.Who(page));

        var stranger = new DefaultHttpContext();
        stranger.Request.Path = "/api/auth/login";
        stranger.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("203.0.113.9");
        Assert.Equal("ip:203.0.113.9", FairShare.Who(stranger));
        stranger.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
        Assert.Null(FairShare.Who(stranger));
    }

    [Fact]
    public async Task A_flood_from_one_account_is_slowed_and_the_others_are_not()
    {
        var limiter = FairShare.Create();
        HttpContext From(string user)
        {
            var http = ClinicSecurityTests.As(user, "c1", "Doctor").HttpContext;
            http.Request.Path = "/api/patients";
            return http;
        }

        var flood = From("flood");
        var refused = 0;
        for (var i = 0; i < FairShare.Burst * 2; i++)
        {
            using var lease = await limiter.AcquireAsync(flood);
            if (!lease.IsAcquired) refused++;
        }
        Assert.True(refused > FairShare.Burst / 2, $"refused {refused}");
        using var other = await limiter.AcquireAsync(From("calm"));
        Assert.True(other.IsAcquired);
    }
}
