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
}

