using OrthoFlowAI.Domain.Common;

namespace OrthoFlowAI.Domain.Entities;

public enum SubscriptionPaymentStatus
{
    Pending,
    Paid,
    Failed,
}

/// <summary>A clinic paying for its subscription: online, or by hand and written down by the site owner (Provider "Manual").</summary>
public class SubscriptionPayment : TenantEntity
{
    public string Plan { get; set; } = string.Empty;
    public int Months { get; set; }
    /// <summary>In piasters (EGP × 100), as the payment provider counts.</summary>
    public long AmountCents { get; set; }
    public string Currency { get; set; } = "EGP";
    public SubscriptionPaymentStatus Status { get; set; } = SubscriptionPaymentStatus.Pending;
    public string Provider { get; set; } = "Paymob";
    /// <summary>The provider's order / intention ids, to match its callbacks.</summary>
    public string? ProviderOrderId { get; set; }
    public string? ProviderIntentionId { get; set; }
    public string? ProviderTransactionId { get; set; }
    /// <summary>"card", "wallet", … as the provider reports it.</summary>
    public string? PaidWith { get; set; }
    public DateTime? PaidAt { get; set; }
    public string? FailureReason { get; set; }
    public string? RequestedByUserId { get; set; }
    /// <summary>The subscription end date this payment gave the clinic.</summary>
    public DateTime? NewEndDate { get; set; }
}
