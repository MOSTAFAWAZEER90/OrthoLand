using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Infrastructure.Data;
using OrthoFlowAI.Infrastructure.Settings;

namespace OrthoFlowAI.Infrastructure.Services;

/// <summary>
/// The clinic owner renews online: we create a pending payment and send them to Paymob's page; when Paymob
/// confirms (signed callback or signed return), the payment is marked paid and the months are added, once.
/// </summary>
public class SubscriptionPaymentService
{
    private readonly ApplicationDbContext _db;
    private readonly PaymobClient _paymob;
    private readonly SubscriptionPriceSettings _prices;
    private readonly PaymobSettings _paymobSettings;
    private readonly ILogger<SubscriptionPaymentService> _logger;

    public SubscriptionPaymentService(ApplicationDbContext db, PaymobClient paymob, IOptions<SubscriptionPriceSettings> prices,
        IOptions<PaymobSettings> paymobSettings, ILogger<SubscriptionPaymentService> logger)
    {
        _db = db;
        _paymob = paymob;
        _prices = prices.Value;
        _paymobSettings = paymobSettings.Value;
        _logger = logger;
    }

    public async Task<SubscriptionPaymentOptions> GetOptionsAsync(string clinicId, CancellationToken ct = default)
    {
        var clinic = await _db.Clinics.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Id == clinicId, ct);
        if (clinic is null) return new SubscriptionPaymentOptions();

        var plan = await SubscriptionRenewal.PlanOfAsync(_db, clinic, ct);
        var monthly = _prices.PriceFor(plan, 1);
        var options = SubscriptionPriceSettings.AllowedMonths
            .Select(m => (Months: m, Price: _prices.PriceFor(plan, m)))
            .Where(o => o.Price is not null)
            .Select(o => new SubscriptionPaymentOption
            {
                Months = o.Months,
                Price = o.Price!.Value,
                Saving = monthly is { } pm ? Math.Max(0, pm * o.Months - o.Price!.Value) : 0,
            })
            .ToList();

        return new SubscriptionPaymentOptions
        {
            Enabled = _paymob.IsConfigured && options.Count > 0,
            Plan = plan,
            Currency = _paymobSettings.Currency,
            Options = options,
        };
    }

    /// <summary>Creates a pending payment and Paymob's checkout. Returns an error message (English key) on failure.</summary>
    public async Task<(StartSubscriptionPaymentResponse? Started, string? Error)> StartAsync(
        string clinicId, string userId, int months, string apiBaseUrl, CancellationToken ct = default)
    {
        if (!_paymob.IsConfigured) return (null, "Online payment isn't available yet. Contact us to renew.");

        var clinic = await _db.Clinics.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Id == clinicId && !c.IsDeleted, ct);
        if (clinic is null) return (null, "Clinic not found");
        if (!clinic.IsActive) return (null, "This clinic's account is stopped. Contact the administrator.");

        var plan = await SubscriptionRenewal.PlanOfAsync(_db, clinic, ct);
        if (_prices.PriceFor(plan, months) is not { } price) return (null, "This period can't be paid online.");

        var owner = await _db.ApplicationUsers.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        var identity = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);

        var payment = new SubscriptionPayment
        {
            ClinicId = clinicId,
            Plan = plan,
            Months = months,
            AmountCents = (long)Math.Round(price * 100m, MidpointRounding.AwayFromZero),
            Currency = _paymobSettings.Currency,
            RequestedByUserId = userId,
            CreatedBy = userId,
        };
        _db.SubscriptionPayments.Add(payment);
        await _db.SaveChangesAsync(ct);

        var baseUrl = apiBaseUrl.TrimEnd('/');
        var checkout = await _paymob.CreateCheckoutAsync(
            payment.AmountCents,
            payment.Id,
            $"OrthoFlowAI {plan} - {months} month(s)",
            new PaymobCustomer(owner?.FirstName ?? clinic.Name, owner?.LastName ?? "", identity?.Email ?? clinic.Email ?? "",
                owner?.Phone ?? identity?.PhoneNumber ?? clinic.Phone ?? ""),
            $"{baseUrl}/api/payments/paymob/callback",
            $"{baseUrl}/api/payments/paymob/return",
            ct);

        if (checkout is null)
        {
            payment.Status = SubscriptionPaymentStatus.Failed;
            payment.FailureReason = "Could not start the payment with Paymob.";
            await _db.SaveChangesAsync(ct);
            return (null, "The payment page couldn't be opened. Try again in a few minutes.");
        }

        payment.ProviderIntentionId = checkout.IntentionId;
        payment.ProviderOrderId = checkout.OrderId;
        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Online payment {PaymentId} started for clinic {ClinicId}: {Months} month(s), {Amount} {Currency}",
            payment.Id, clinicId, months, price, payment.Currency);
        return (new StartSubscriptionPaymentResponse { PaymentId = payment.Id, CheckoutUrl = checkout.CheckoutUrl }, null);
    }

    /// <summary>
    /// Applies a verified Paymob result. Safe to call twice (callback and return both arrive): the months are
    /// added only when the payment becomes Paid. A declined card can be retried on the same Paymob page, so a
    /// success still counts after a failure. Returns the payment, or null if it isn't ours.
    /// </summary>
    public async Task<SubscriptionPayment?> ApplyAsync(PaymobResult result, CancellationToken ct = default)
    {
        var payment = await FindAsync(result, ct);
        if (payment is null)
        {
            _logger.LogWarning("Paymob result for an unknown payment (order {OrderId}, ref {Ref})", result.OrderId, result.MerchantReference);
            return null;
        }
        if (result.IsReversal)
        {
            _logger.LogWarning("Paymob refunded or voided payment {PaymentId}; the subscription was not changed", payment.Id);
            return payment;
        }
        if (payment.Status == SubscriptionPaymentStatus.Paid) return payment;                        // already handled
        if (payment.Status == SubscriptionPaymentStatus.Failed && !result.Success) return payment;   // declined again
        if (result.Pending && !result.Success) return payment;                   // still waiting (e.g. a kiosk payment)

        payment.ProviderTransactionId = result.TransactionId;
        payment.ProviderOrderId ??= result.OrderId;
        payment.PaidWith = result.PaidWith;

        var now = DateTime.UtcNow;
        if (!result.Success)
        {
            payment.Status = SubscriptionPaymentStatus.Failed;
            payment.FailureReason = "The payment was declined or cancelled.";
        }
        else if (result.AmountCents != payment.AmountCents
                 || !string.Equals(result.Currency ?? payment.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Paymob amount mismatch for payment {PaymentId}: got {Got} {Currency}, expected {Expected}",
                payment.Id, result.AmountCents, result.Currency, payment.AmountCents);
            payment.Status = SubscriptionPaymentStatus.Failed;
            payment.FailureReason = "The paid amount doesn't match. Contact support.";
        }
        else
        {
            var clinic = await _db.Clinics.IgnoreQueryFilters().FirstAsync(c => c.Id == payment.ClinicId, ct);
            payment.NewEndDate = await SubscriptionRenewal.RenewAsync(_db, clinic, payment.Months, now, "online-payment",
                payment.AmountCents / 100m, ct);
            payment.Status = SubscriptionPaymentStatus.Paid;
            payment.PaidAt = now;
            payment.FailureReason = null;
        }

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The other notification (callback or return) handled it at the same moment; don't add the months twice.
            _db.ChangeTracker.Clear();
            return await _db.SubscriptionPayments.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(p => p.Id == payment.Id, ct);
        }

        _logger.LogInformation("Online payment {PaymentId} for clinic {ClinicId}: {Status}", payment.Id, payment.ClinicId, payment.Status);
        return payment;
    }

    private async Task<SubscriptionPayment?> FindAsync(PaymobResult result, CancellationToken ct)
    {
        var all = _db.SubscriptionPayments.IgnoreQueryFilters().Where(p => !p.IsDeleted);
        if (!string.IsNullOrEmpty(result.MerchantReference)
            && await all.FirstOrDefaultAsync(p => p.Id == result.MerchantReference, ct) is { } byRef)
            return byRef;
        return string.IsNullOrEmpty(result.OrderId) ? null : await all.FirstOrDefaultAsync(p => p.ProviderOrderId == result.OrderId, ct);
    }

    /// <summary>Payments of one clinic, or of all clinics (super admin) when <paramref name="clinicId"/> is null.</summary>
    public async Task<List<SubscriptionPaymentInfo>> HistoryAsync(string? clinicId, int take = 50, CancellationToken ct = default)
    {
        var q = _db.SubscriptionPayments.IgnoreQueryFilters().AsNoTracking().Where(p => !p.IsDeleted);
        if (clinicId is not null) q = q.Where(p => p.ClinicId == clinicId);

        var rows = await q.OrderByDescending(p => p.CreatedAt).Take(Math.Clamp(take, 1, 200)).ToListAsync(ct);
        var clinicIds = rows.Select(r => r.ClinicId).Distinct().ToList();
        var names = await _db.Clinics.IgnoreQueryFilters().AsNoTracking()
            .Where(c => clinicIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);

        // A checkout left open for hours was abandoned; Paymob would have answered by now.
        var abandonedBefore = DateTime.UtcNow.AddHours(-2);
        return rows.Select(p => new SubscriptionPaymentInfo
        {
            Id = p.Id,
            ClinicId = p.ClinicId,
            ClinicName = names.GetValueOrDefault(p.ClinicId),
            Plan = p.Plan,
            Months = p.Months,
            Amount = p.AmountCents / 100m,
            Currency = p.Currency,
            Status = p.Status == SubscriptionPaymentStatus.Pending && p.CreatedAt < abandonedBefore ? "NotCompleted" : p.Status.ToString(),
            PaidWith = p.PaidWith,
            CreatedAt = DateTime.SpecifyKind(p.CreatedAt, DateTimeKind.Utc),
            PaidAt = p.PaidAt is { } paid ? DateTime.SpecifyKind(paid, DateTimeKind.Utc) : null,
            NewEndDate = p.NewEndDate is { } end ? DateTime.SpecifyKind(end, DateTimeKind.Utc) : null,
            FailureReason = p.FailureReason,
        }).ToList();
    }
}
