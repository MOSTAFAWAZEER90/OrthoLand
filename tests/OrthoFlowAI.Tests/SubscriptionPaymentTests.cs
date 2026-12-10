using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Services;
using OrthoFlowAI.Infrastructure.Settings;

namespace OrthoFlowAI.Tests;

/// <summary>Online subscription renewal: prices, Paymob's signature, and the months being added exactly once.</summary>
public class SubscriptionPaymentTests
{
    private const string Hmac = "test-hmac-secret";

    private static PaymobSettings Paymob() => new()
    {
        BaseUrl = "https://paymob.test",
        SecretKey = "sk_test",
        PublicKey = "pk_test",
        HmacSecret = Hmac,
        IntegrationIds = [111],
    };

    private static SubscriptionPriceSettings Prices() => new()
    {
        Monthly = new() { ["Starter"] = 500m },
        Yearly = new() { ["Starter"] = 5000m },
    };

    /// <summary>Answers Paymob's intention call like the real API.</summary>
    private sealed class FakePaymob : HttpMessageHandler
    {
        public string? LastBody;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StringContent("""{"id":"pi_1","client_secret":"cs_1","intention_order_id":9001}""", Encoding.UTF8, "application/json"),
            };
        }
    }

    private static PaymobClient Client(HttpMessageHandler? handler = null) =>
        new(new HttpClient(handler ?? new FakePaymob()), Options.Create(Paymob()), NullLogger<PaymobClient>.Instance);

    private static SubscriptionPaymentService Service(ApplicationDbContext db, HttpMessageHandler? handler = null) =>
        new(db, Client(handler), Options.Create(Prices()), Options.Create(Paymob()), NullLogger<SubscriptionPaymentService>.Instance);

    private static async Task<TestDb> SeedAsync(DateTime? endDate = null)
    {
        var db = new TestDb();
        await using var ctx = db.Create();
        ctx.Clinics.Add(new Clinic { Id = TestDb.ClinicA, Name = "Smile", SubscriptionPlan = "Starter", SubscriptionStatus = "Active" });
        ctx.Subscriptions.Add(new Subscription
        {
            ClinicId = TestDb.ClinicA, Plan = SubscriptionPlan.Starter, Status = SubscriptionStatus.Active,
            StartDate = DateTime.UtcNow.AddMonths(-1), EndDate = endDate ?? DateTime.UtcNow.AddDays(10),
        });
        await ctx.SaveChangesAsync();
        return db;
    }

    private static PaymobResult Result(string paymentId, bool success = true, long cents = 50000, bool pending = false) =>
        new("tx-1", "9001", paymentId, success, pending, cents, "EGP", "card");

    private static async Task<string> StartAsync(TestDb db, int months = 1)
    {
        await using var ctx = db.Create(TestDb.ClinicA);
        var (started, error) = await Service(ctx).StartAsync(TestDb.ClinicA, "owner", months, "https://site.test");
        Assert.Null(error);
        return started!.PaymentId;
    }

    // ---------- prices ----------

    [Fact]
    public void Prices_are_per_plan_and_the_year_uses_its_own_price()
    {
        var prices = Prices();
        Assert.Equal(500m, prices.PriceFor("starter", 1));
        Assert.Equal(1500m, prices.PriceFor("Starter", 3));
        Assert.Equal(5000m, prices.PriceFor("Starter", 12));
        Assert.Null(prices.PriceFor("Starter", 2));       // not an allowed period
        Assert.Null(prices.PriceFor("Professional", 1));  // no price set
    }

    [Fact]
    public async Task Options_show_savings_and_are_off_without_keys()
    {
        var db = await SeedAsync();
        await using var ctx = db.Create(TestDb.ClinicA);
        var options = await Service(ctx).GetOptionsAsync(TestDb.ClinicA);
        Assert.True(options.Enabled);
        Assert.Equal([1, 3, 6, 12], options.Options.Select(o => o.Months));
        Assert.Equal(1000m, options.Options.Single(o => o.Months == 12).Saving);

        var off = new SubscriptionPaymentService(ctx,
            new PaymobClient(new HttpClient(), Options.Create(new PaymobSettings()), NullLogger<PaymobClient>.Instance),
            Options.Create(Prices()), Options.Create(new PaymobSettings()), NullLogger<SubscriptionPaymentService>.Instance);
        Assert.False((await off.GetOptionsAsync(TestDb.ClinicA)).Enabled);
    }

    // ---------- signature ----------

    private static Dictionary<string, string?> SignedReturn(string paymentId, bool success = true)
    {
        var q = new Dictionary<string, string?>
        {
            ["amount_cents"] = "50000", ["created_at"] = "2026-12-08T20:00:00", ["currency"] = "EGP", ["error_occured"] = "false",
            ["has_parent_transaction"] = "false", ["id"] = "tx-1", ["integration_id"] = "111", ["is_3d_secure"] = "true",
            ["is_auth"] = "false", ["is_capture"] = "false", ["is_refunded"] = "false", ["is_standalone_payment"] = "true",
            ["is_voided"] = "false", ["order"] = "9001", ["owner"] = "1", ["pending"] = "false", ["source_data.pan"] = "2346",
            ["source_data.sub_type"] = "MasterCard", ["source_data.type"] = "card", ["success"] = success ? "true" : "false",
            ["merchant_order_id"] = paymentId,
        };
        q["hmac"] = PaymobClient.ComputeHmac(f => q.GetValueOrDefault(f == "order.id" ? "order" : f), Hmac);
        return q;
    }

    [Fact]
    public void Signed_return_is_read_and_a_changed_one_is_rejected()
    {
        var q = SignedReturn("pay-1");
        var result = Client().ReadReturn(q);
        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Equal("pay-1", result.MerchantReference);
        Assert.Equal(50000, result.AmountCents);

        q["success"] = "false"; // tampered after signing
        Assert.Null(Client().ReadReturn(q));
        q.Remove("hmac");
        Assert.Null(Client().ReadReturn(q));
    }

    [Fact]
    public void Signed_callback_is_read_and_a_wrong_signature_is_rejected()
    {
        var obj = new Dictionary<string, object?>
        {
            ["amount_cents"] = 50000, ["created_at"] = "2026-12-08T20:00:00", ["currency"] = "EGP", ["error_occured"] = false,
            ["has_parent_transaction"] = false, ["id"] = 77, ["integration_id"] = 111, ["is_3d_secure"] = true, ["is_auth"] = false,
            ["is_capture"] = false, ["is_refunded"] = false, ["is_standalone_payment"] = true, ["is_voided"] = false,
            ["order"] = new { id = 9001, merchant_order_id = "pay-2" }, ["owner"] = 1, ["pending"] = false,
            ["source_data"] = new { pan = "2346", sub_type = "MasterCard", type = "card" }, ["success"] = true,
        };
        var body = JsonSerializer.Serialize(new { type = "TRANSACTION", obj });
        var flat = new Dictionary<string, string>
        {
            ["amount_cents"] = "50000", ["created_at"] = "2026-12-08T20:00:00", ["currency"] = "EGP", ["error_occured"] = "false",
            ["has_parent_transaction"] = "false", ["id"] = "77", ["integration_id"] = "111", ["is_3d_secure"] = "true", ["is_auth"] = "false",
            ["is_capture"] = "false", ["is_refunded"] = "false", ["is_standalone_payment"] = "true", ["is_voided"] = "false",
            ["order.id"] = "9001", ["owner"] = "1", ["pending"] = "false", ["source_data.pan"] = "2346",
            ["source_data.sub_type"] = "MasterCard", ["source_data.type"] = "card", ["success"] = "true",
        };
        var hmac = PaymobClient.ComputeHmac(f => flat.GetValueOrDefault(f), Hmac);

        var result = Client().ReadCallback(body, hmac);
        Assert.NotNull(result);
        Assert.Equal("pay-2", result!.MerchantReference);
        Assert.Equal("9001", result.OrderId);
        Assert.True(result.Success);

        Assert.Null(Client().ReadCallback(body, new string('0', 128)));
        Assert.Null(Client().ReadCallback("not json", hmac));
    }

    // ---------- applying the result ----------

    [Fact]
    public async Task Starting_creates_a_pending_payment_with_the_right_amount()
    {
        var db = await SeedAsync();
        var fake = new FakePaymob();
        await using (var ctx = db.Create(TestDb.ClinicA))
        {
            var (started, _) = await Service(ctx, fake).StartAsync(TestDb.ClinicA, "owner", 3, "https://site.test/");
            Assert.Contains("clientSecret=cs_1", started!.CheckoutUrl);
        }
        Assert.Contains("\"amount\":150000", fake.LastBody);
        Assert.Contains("https://site.test/api/payments/paymob/callback", fake.LastBody);

        await using var read = db.Create();
        var payment = await read.SubscriptionPayments.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(SubscriptionPaymentStatus.Pending, payment.Status);
        Assert.Equal(150000, payment.AmountCents);
        Assert.Equal("9001", payment.ProviderOrderId);
    }

    [Fact]
    public async Task Paid_adds_the_months_once_even_if_told_twice()
    {
        var end = DateTime.UtcNow.AddDays(10);
        var db = await SeedAsync(end);
        var id = await StartAsync(db);

        await using (var ctx = db.Create())
            Assert.Equal(SubscriptionPaymentStatus.Paid, (await Service(ctx).ApplyAsync(Result(id)))!.Status);
        await using (var ctx = db.Create())
            Assert.Equal(SubscriptionPaymentStatus.Paid, (await Service(ctx).ApplyAsync(Result(id)))!.Status); // callback + return

        await using var read = db.Create();
        var sub = await read.Subscriptions.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(SubscriptionRules.RenewedEnd(end, 1, DateTime.UtcNow).Date, sub.EndDate!.Value.Date);
        Assert.Equal(500m, sub.Amount);
        Assert.Equal(sub.EndDate, (await read.SubscriptionPayments.IgnoreQueryFilters().SingleAsync()).NewEndDate);
    }

    [Fact]
    public async Task Ended_subscription_restarts_from_today()
    {
        var db = await SeedAsync(DateTime.UtcNow.AddDays(-40));
        var id = await StartAsync(db);
        await using (var ctx = db.Create())
            await Service(ctx).ApplyAsync(Result(id));

        await using var read = db.Create();
        var sub = await read.Subscriptions.IgnoreQueryFilters().SingleAsync();
        Assert.True(sub.EndDate > DateTime.UtcNow.AddDays(27));
        Assert.Equal("Active", (await read.Clinics.IgnoreQueryFilters().SingleAsync()).SubscriptionStatus);
    }

    [Theory]
    [InlineData(false, 50000L)] // declined
    [InlineData(true, 100L)]    // paid a different amount
    public async Task Declined_or_wrong_amount_fails_and_adds_nothing(bool success, long cents)
    {
        var end = DateTime.UtcNow.AddDays(10);
        var db = await SeedAsync(end);
        var id = await StartAsync(db);
        await using (var ctx = db.Create())
            Assert.Equal(SubscriptionPaymentStatus.Failed, (await Service(ctx).ApplyAsync(Result(id, success, cents)))!.Status);

        await using var read = db.Create();
        Assert.Equal(end, (await read.Subscriptions.IgnoreQueryFilters().SingleAsync()).EndDate);
    }

    [Fact]
    public async Task Card_declined_then_accepted_on_the_same_page_renews_once()
    {
        var end = DateTime.UtcNow.AddDays(10);
        var db = await SeedAsync(end);
        var id = await StartAsync(db);
        foreach (var success in new[] { false, true, false, true })
        {
            await using var ctx = db.Create();
            await Service(ctx).ApplyAsync(Result(id, success));
        }

        await using var read = db.Create();
        var payment = await read.SubscriptionPayments.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(SubscriptionPaymentStatus.Paid, payment.Status);
        Assert.Null(payment.FailureReason);
        Assert.Equal(end.AddMonths(1), (await read.Subscriptions.IgnoreQueryFilters().SingleAsync()).EndDate);
    }

    [Fact]
    public async Task Refund_is_never_taken_as_a_payment()
    {
        var end = DateTime.UtcNow.AddDays(10);
        var db = await SeedAsync(end);
        var id = await StartAsync(db);
        await using (var ctx = db.Create())
            await Service(ctx).ApplyAsync(Result(id, success: false));
        await using (var ctx = db.Create())
            await Service(ctx).ApplyAsync(Result(id) with { IsReversal = true });

        await using var read = db.Create();
        Assert.Equal(end, (await read.Subscriptions.IgnoreQueryFilters().SingleAsync()).EndDate);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("5")]
    [InlineData("{\"obj\":[1]}")]
    [InlineData("{\"obj\":{\"order\":5}}")]
    public void Odd_callback_bodies_are_rejected_quietly(string body) => Assert.Null(Client().ReadCallback(body, "00"));

    [Fact]
    public async Task Still_pending_waits_and_unknown_payment_is_ignored()
    {
        var db = await SeedAsync();
        var id = await StartAsync(db);
        await using var ctx = db.Create();
        var service = Service(ctx);
        Assert.Equal(SubscriptionPaymentStatus.Pending, (await service.ApplyAsync(Result(id, success: false, pending: true)))!.Status);
        Assert.Null(await service.ApplyAsync(new PaymobResult("tx", "555", "nope", true, false, 50000, "EGP", "card")));
    }

    [Fact]
    public async Task Each_clinic_sees_only_its_own_payments()
    {
        var db = await SeedAsync();
        await StartAsync(db);
        await using var ctx = db.Create(TestDb.ClinicB);
        Assert.Empty(await Service(ctx).HistoryAsync(TestDb.ClinicB));
        Assert.Single(await Service(ctx).HistoryAsync(null)); // super admin sees all
    }

    [Fact]
    public async Task Abandoned_checkout_shows_as_not_completed()
    {
        var db = await SeedAsync();
        await using (var ctx = db.Create())
        {
            ctx.SubscriptionPayments.Add(new SubscriptionPayment { ClinicId = TestDb.ClinicA, Plan = "Starter", Months = 1, AmountCents = 50000, CreatedAt = DateTime.UtcNow.AddHours(-3) });
            await ctx.SaveChangesAsync();
        }
        await using var read = db.Create(TestDb.ClinicA);
        Assert.Equal("NotCompleted", (await Service(read).HistoryAsync(TestDb.ClinicA)).Single().Status);
        Assert.True(OrthoFlowAI.Web.Localization.Arabic.Texts.ContainsKey(OrthoFlowAI.Web.Localization.Arabic.CodeText("NotCompleted")));
    }
}
