using OrthoFlowAI.Domain.Enums;

namespace OrthoFlowAI.Infrastructure.Services;

/// <summary>When a clinic's subscription counts as ended (its staff can no longer log in).</summary>
public static class SubscriptionRules
{
    /// <summary>A paid month gets a few extra days, so the owner can still pay after the end date.</summary>
    public const int GraceDays = 3;

    /// <summary>The owner is warned this many days before the end.</summary>
    public const int WarnDays = 7;

    public static bool HasEnded(SubscriptionStatus status, DateTime? endDate, DateTime now) => status switch
    {
        SubscriptionStatus.Expired or SubscriptionStatus.Cancelled or SubscriptionStatus.Suspended => true,
        SubscriptionStatus.Trial or SubscriptionStatus.PastDue => endDate is { } end && end < now,
        SubscriptionStatus.Active => endDate is { } end && end.AddDays(GraceDays) < now,
        _ => false,
    };

    /// <summary>What each plan allows; -1 = unlimited.</summary>
    public static (int Patients, int Staff, int Branches) LimitsOf(SubscriptionPlan plan) => plan switch
    {
        SubscriptionPlan.Professional => (1000, 10, 5),
        SubscriptionPlan.Enterprise => (-1, -1, -1),
        _ => (300, 2, 1),
    };

    /// <summary>Whole days until the end date (negative once it has passed); null without an end date.</summary>
    public static int? DaysLeft(DateTime? endDate, DateTime now) =>
        endDate is { } end ? (int)Math.Ceiling((end - now).TotalDays) : null;

    /// <summary>The new end date after paying for some months: added to what is left, or from today once ended.</summary>
    public static DateTime RenewedEnd(DateTime? endDate, int months, DateTime now) =>
        (endDate is { } end && end > now ? end : now).AddMonths(months);
}
