namespace OrthoFlowAI.Application.DTOs;

public class SubscriptionCheckoutResponse
{
    public string SessionId { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
}

public class SubscriptionPortalResponse
{
    public string Url { get; set; } = string.Empty;
}

public class ClinicSubscriptionStatusResponse
{
    public string ClinicId { get; set; } = string.Empty;
    public string PlanName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTime? CurrentPeriodEnd { get; set; }
    public bool CancelAtPeriodEnd { get; set; }
    public string? StripeCustomerId { get; set; }
    public string? StripeSubscriptionId { get; set; }
    public int MaxPatients { get; set; }
    public int MaxStaff { get; set; }
    public int MaxBranches { get; set; }
    public List<string> Features { get; set; } = new();
    public decimal CurrentUsagePatients { get; set; }
    public decimal CurrentUsageStaff { get; set; }
    public decimal CurrentUsageBranches { get; set; }
}

public class SubscriptionPlanResponse
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public decimal PriceMonthly { get; set; }
    public decimal PriceYearly { get; set; }
    public int MaxPatients { get; set; }
    public int MaxStaff { get; set; }
    public int MaxBranches { get; set; }
    public List<string> Features { get; set; } = new();
    public bool IsPopular { get; set; }
    public string StripePriceIdMonthly { get; set; } = string.Empty;
    public string StripePriceIdYearly { get; set; } = string.Empty;
}

/// <summary>What the clinic owner sees on the "My subscription" page.</summary>
public class MySubscriptionInfo
{
    public string ClinicName { get; set; } = string.Empty;
    public string Plan { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    /// <summary>Days until the end date; negative while in the grace days after it.</summary>
    public int? DaysLeft { get; set; }
    public int GraceDays { get; set; }
    public int WarnDays { get; set; }
    public decimal Amount { get; set; }
    public string BillingPeriod { get; set; } = string.Empty;
    /// <summary>-1 = unlimited.</summary>
    public int MaxPatients { get; set; }
    public int MaxStaff { get; set; }
    public int MaxBranches { get; set; }
    public int Patients { get; set; }
    public int Staff { get; set; }
    public int Branches { get; set; }
    /// <summary>Where to pay / renew (Support:WhatsApp and Support:Email in the settings).</summary>
    public string? SupportWhatsApp { get; set; }
    public string? SupportEmail { get; set; }
}

public class RenewSubscriptionRequest
{
    public int Months { get; set; } = 1;
    /// <summary>What the clinic paid, in pounds. Left out, the months are added without a payment.</summary>
    public decimal? Amount { get; set; }
    /// <summary>One of <see cref="PaidWithWays"/>.</summary>
    public string? PaidWith { get; set; }
}

/// <summary>How a clinic paid the site owner by hand.</summary>
public static class PaidWithWays
{
    public static readonly string[] All = ["Cash", "InstaPay", "Wallet", "BankTransfer"];
}

public class GraceRequest
{
    public int Days { get; set; } = 10;
}


/// <summary>What the owner can pay for online now.</summary>
public class SubscriptionPaymentOptions
{
    /// <summary>False when online payment isn't set up (then contact support to renew).</summary>
    public bool Enabled { get; set; }
    public string Plan { get; set; } = string.Empty;
    public string Currency { get; set; } = "EGP";
    public List<SubscriptionPaymentOption> Options { get; set; } = new();
}

public class SubscriptionPaymentOption
{
    public int Months { get; set; }
    public decimal Price { get; set; }
    /// <summary>How much cheaper than paying month by month (0 when no discount).</summary>
    public decimal Saving { get; set; }
}

public class StartSubscriptionPaymentRequest
{
    public int Months { get; set; } = 1;
}

public class StartSubscriptionPaymentResponse
{
    public string PaymentId { get; set; } = string.Empty;
    /// <summary>Paymob's payment page; the browser goes there and comes back to /subscription.</summary>
    public string CheckoutUrl { get; set; } = string.Empty;
}

public class SubscriptionPaymentInfo
{
    public string Id { get; set; } = string.Empty;
    public string? ClinicId { get; set; }
    public string? ClinicName { get; set; }
    public string Plan { get; set; } = string.Empty;
    public int Months { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "EGP";
    public string Status { get; set; } = string.Empty;
    public string? PaidWith { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? PaidAt { get; set; }
    public DateTime? NewEndDate { get; set; }
    public string? FailureReason { get; set; }
}
