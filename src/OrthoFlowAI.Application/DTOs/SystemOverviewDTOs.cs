namespace OrthoFlowAI.Application.DTOs;

/// <summary>What is happening across the clinics right now, for the site owner. Counts and money only, never a patient.</summary>
public class SystemOverview
{
    public int AppointmentsToday { get; set; }
    public int AppointmentsDoneToday { get; set; }
    public decimal MoneyToday { get; set; }
    public decimal MoneyThisMonth { get; set; }
    public int NewPatientsThisMonth { get; set; }
    /// <summary>Clinic staff who used the site today.</summary>
    public int StaffInToday { get; set; }
    public int NewClinicsThisMonth { get; set; }
    /// <summary>What the clinics paid for their own subscriptions this month, online or by hand: the site owner's income.</summary>
    public decimal SubscriptionIncomeThisMonth { get; set; }
    public List<ClinicPulse> Clinics { get; set; } = new();
    public List<ClinicAlert> Alerts { get; set; } = new();
}

public class ClinicPulse
{
    public string ClinicId { get; set; } = string.Empty;
    public int AppointmentsToday { get; set; }
    public decimal MoneyToday { get; set; }
    /// <summary>The last time anybody of the clinic did something or signed in.</summary>
    public DateTime? LastSeenAt { get; set; }
    public ClinicBilling Billing { get; set; } = new();
}

/// <summary>Where a clinic stands with its payments to the site owner.</summary>
public static class BillingStates
{
    public const string Paid = "Paid";
    public const string Trial = "Trial";
    /// <summary>Late, and given some more days to pay.</summary>
    public const string Grace = "Grace";
    /// <summary>The end date passed without a payment: the clinic's people can't sign in.</summary>
    public const string Unpaid = "Unpaid";
    /// <summary>Switched off by the site owner.</summary>
    public const string Stopped = "Stopped";

    public static readonly string[] All = [Paid, Trial, Grace, Unpaid, Stopped];
}

public class ClinicBilling
{
    public string State { get; set; } = BillingStates.Paid;
    public string Plan { get; set; } = string.Empty;
    public DateTime? EndsAt { get; set; }
    /// <summary>Until the end date; negative once it passed.</summary>
    public int? DaysLeft { get; set; }
    /// <summary>The usual price of a month, when one is set; null = ask.</summary>
    public decimal? MonthlyPrice { get; set; }
    public DateTime? LastPaidAt { get; set; }
    public decimal? LastPaidAmount { get; set; }
}

public static class ClinicAlertKinds
{
    public const string Ended = "Ended";
    public const string Grace = "Grace";
    public const string EndingSoon = "EndingSoon";
    public const string Quiet = "Quiet";
}

public class ClinicAlert
{
    public string ClinicId { get; set; } = string.Empty;
    public string ClinicName { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    /// <summary>Until the subscription ends, or since the clinic was last used.</summary>
    public int Days { get; set; }
}

public class MonthValue
{
    /// <summary>First day of the month.</summary>
    public DateOnly Month { get; set; }
    public decimal Value { get; set; }
}

public class SystemCharts
{
    public List<MonthValue> Money { get; set; } = new();
    public List<MonthValue> Appointments { get; set; } = new();
}

/// <summary>One clinic from the inside, as far as the site owner may look: no patient is named.</summary>
public class ClinicInside
{
    public List<StatusCount> Today { get; set; } = new();
    public int AppointmentsThisMonth { get; set; }
    public decimal MoneyToday { get; set; }
    public decimal MoneyThisMonth { get; set; }
    public int NewPatientsThisMonth { get; set; }
    public int PatientAccounts { get; set; }
    public DateTime? LastSeenAt { get; set; }
    public string? Kind { get; set; }
    public ClinicBilling Billing { get; set; } = new();
    public List<SubscriptionPaymentInfo> Payments { get; set; } = new();
    public List<ClinicPerson> Team { get; set; } = new();
    /// <summary>Only for the made-up clinics: their public password, to sign in and look around.</summary>
    public string? DemoPassword { get; set; }
    public List<ClinicPerson> DemoLogins { get; set; } = new();
}

public class StatusCount
{
    public string Status { get; set; } = string.Empty;
    public int Count { get; set; }
}

public class ClinicPerson
{
    public string Name { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public DateTime? LastSeenAt { get; set; }
}
