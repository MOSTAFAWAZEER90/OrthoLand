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
        if (sub.EndDate is null || sub.EndDate <= now) sub.StartDate = now;
        sub.EndDate = SubscriptionRules.RenewedEnd(sub.EndDate, months, now);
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
}
