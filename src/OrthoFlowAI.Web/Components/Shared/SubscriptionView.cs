using OrthoFlowAI.Application.DTOs;

namespace OrthoFlowAI.Web.Components.Shared;

/// <summary>How the clinic's subscription looks to its owner: running, ending soon, in grace, or ended.</summary>
public enum SubscriptionState { Running, EndingSoon, Grace, Ended }

public static class SubscriptionView
{
    private static readonly string[] EndedStatuses = ["Expired", "Cancelled", "Suspended"];

    public static SubscriptionState StateOf(MySubscriptionInfo s)
    {
        if (EndedStatuses.Contains(s.Status)) return SubscriptionState.Ended;
        if (s.DaysLeft is not { } days) return SubscriptionState.Running;
        if (days < 0) return s.Status == "Active" && days >= -s.GraceDays ? SubscriptionState.Grace : SubscriptionState.Ended;
        return days <= s.WarnDays ? SubscriptionState.EndingSoon : SubscriptionState.Running;
    }

    public static bool IsTrial(MySubscriptionInfo s) => s.Status == "Trial";

    /// <summary>wa.me link with a ready message, or null when no WhatsApp number is set.</summary>
    public static string? WhatsAppLink(MySubscriptionInfo s, string message)
    {
        var digits = new string((s.SupportWhatsApp ?? "").Where(char.IsDigit).ToArray());
        return digits.Length < 8 ? null : $"https://wa.me/{digits}?text={Uri.EscapeDataString(message)}";
    }
}
