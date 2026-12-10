using OrthoFlowAI.Application.DTOs;
using OrthoFlowAI.Web.Localization;

namespace OrthoFlowAI.Web.Components.Shared;

/// <summary>How the clinic's subscription looks to its owner: running, ending soon, in grace, or ended.</summary>
public enum SubscriptionState { Running, EndingSoon, Grace, Ended }

public static class SubscriptionView
{
    private static readonly string[] EndedStatuses = ["Expired", "Cancelled", "Suspended"];

    public static SubscriptionState StateOf(MySubscriptionInfo s)
    {
        if (EndedStatuses.Contains(s.Status)) return SubscriptionState.Ended;
        // Late, with extra days from the site owner: remind them every day until they pay.
        if (IsLate(s)) return s.DaysLeft < 0 ? SubscriptionState.Ended : SubscriptionState.EndingSoon;
        if (s.DaysLeft is not { } days) return SubscriptionState.Running;
        if (days < 0) return s.Status == "Active" && days >= -s.GraceDays ? SubscriptionState.Grace : SubscriptionState.Ended;
        return days <= s.WarnDays ? SubscriptionState.EndingSoon : SubscriptionState.Running;
    }

    public static bool IsTrial(MySubscriptionInfo s) => s.Status == "Trial";

    public static bool IsLate(MySubscriptionInfo s) => s.Status == "PastDue";

    /// <summary>A paid period: "1 month", "3 months", "1 year".</summary>
    public static string MonthsText(Lang l, int months) => months switch
    {
        1 => l["1 month"],
        12 => l["1 year"],
        _ => l.Format("{0} months", months),
    };

    /// <summary>wa.me link with a ready message, or null when no WhatsApp number is set.</summary>
    public static string? WhatsAppLink(MySubscriptionInfo s, string message)
    {
        var digits = new string((s.SupportWhatsApp ?? "").Where(char.IsDigit).ToArray());
        return digits.Length < 8 ? null : $"https://wa.me/{digits}?text={Uri.EscapeDataString(message)}";
    }
}
