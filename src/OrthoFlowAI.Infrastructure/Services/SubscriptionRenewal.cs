using Microsoft.EntityFrameworkCore;
using OrthoFlowAI.Domain.Entities;
using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Data;

namespace OrthoFlowAI.Infrastructure.Services;

/// <summary>Adds paid months to a clinic's subscription (super admin renewal and online payment). Saves nothing itself.</summary>
public static class SubscriptionRenewal
{
    /// <summary>The clinic's current plan name ("Starter" when nothing is set).</summary>
    public static async Task<string> PlanOfAsync(ApplicationDbContext db, Clinic clinic, CancellationToken ct = default)
    {
        var latest = await LatestAsync(db, clinic.Id, ct);
        return latest?.Plan.ToString()
               ?? (Enum.TryParse<SubscriptionPlan>(clinic.SubscriptionPlan, true, out var p) ? p.ToString() : nameof(SubscriptionPlan.Starter));
    }

    public static Task<Subscription?> LatestAsync(ApplicationDbContext db, string clinicId, CancellationToken ct = default) =>
        db.Subscriptions.IgnoreQueryFilters()
            .Where(x => x.ClinicId == clinicId && !x.IsDeleted)
            .OrderByDescending(x => x.EndDate)
            .FirstOrDefaultAsync(ct);

    /// <summary>Extends (or restarts) the subscription by <paramref name="months"/> and reopens the clinic. Returns the new end.</summary>
    public static async Task<DateTime> RenewAsync(ApplicationDbContext db, Clinic clinic, int months, DateTime now, string by,
        decimal? paidAmount = null, CancellationToken ct = default)
    {
        var sub = await LatestAsync(db, clinic.Id, ct);
        if (sub is null)
        {
            sub = new Subscription
            {
                ClinicId = clinic.Id,
                Plan = Enum.TryParse<SubscriptionPlan>(clinic.SubscriptionPlan, true, out var plan) ? plan : SubscriptionPlan.Starter,
                BillingPeriod = BillingPeriod.Monthly,
                StartDate = now,
                MaxPatients = 300,
                MaxStaff = 2,
                MaxBranches = 1,
                CreatedBy = by,
            };
            db.Subscriptions.Add(sub);
        }

        // An ended subscription restarts from today; one still running gets the months added on.
        // Extra days given to pay late are part of the month they were waiting for, not a present on top of it.
        var paidUntil = sub.Status == SubscriptionStatus.PastDue && sub.EndDate > now && sub.NextBillingDate is { } due
                        && due.AddMonths(months) > now ? due : sub.EndDate;
        if (sub.EndDate is null || sub.EndDate <= now) sub.StartDate = now;
        sub.EndDate = paidUntil < sub.EndDate ? paidUntil.Value.AddMonths(months) : SubscriptionRules.RenewedEnd(sub.EndDate, months, now);
        sub.NextBillingDate = sub.EndDate;
        sub.Status = SubscriptionStatus.Active;
        if (paidAmount is { } amount)
        {
            sub.Amount = amount;
            sub.BillingPeriod = months >= 12 ? BillingPeriod.Yearly : BillingPeriod.Monthly;
        }
        sub.UpdatedAt = now;
        sub.UpdatedBy = by;
        clinic.SubscriptionStatus = nameof(SubscriptionStatus.Active);
        clinic.UpdatedAt = now;
        clinic.UpdatedBy = by;
        return sub.EndDate.Value;
    }

    /// <summary>
    /// Lets a clinic that is late with its payment work for <paramref name="days"/> more days. The day the payment
    /// was due is kept in NextBillingDate, so the next payment counts from there. Null without a subscription.
    /// </summary>
    public static async Task<DateTime?> GiveDaysAsync(ApplicationDbContext db, Clinic clinic, int days, DateTime now, string by, CancellationToken ct = default)
    {
        var sub = await LatestAsync(db, clinic.Id, ct);
        if (sub is null) return null;

        var from = sub.EndDate is { } end && end > now ? end : now;
        if (sub.Status != SubscriptionStatus.PastDue || sub.NextBillingDate is null || sub.EndDate <= now) sub.NextBillingDate = from;
        sub.EndDate = from.AddDays(days);
        sub.Status = SubscriptionStatus.PastDue;
        sub.UpdatedAt = now;
        sub.UpdatedBy = by;
        clinic.SubscriptionStatus = nameof(SubscriptionStatus.PastDue);
        clinic.IsActive = true;
        clinic.UpdatedAt = now;
        clinic.UpdatedBy = by;
        return sub.EndDate;
    }
}
