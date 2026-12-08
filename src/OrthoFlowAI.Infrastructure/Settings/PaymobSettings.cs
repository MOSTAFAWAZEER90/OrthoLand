namespace OrthoFlowAI.Infrastructure.Settings;

/// <summary>Paymob (Egypt) online payments. Filled in appsettings.Production.json; empty = online payment off.</summary>
public sealed class PaymobSettings
{
    public const string SectionName = "Paymob";

    public string BaseUrl { get; set; } = "https://accept.paymob.com";
    /// <summary>Secret key (Settings → Account info in the Paymob dashboard).</summary>
    public string SecretKey { get; set; } = string.Empty;
    /// <summary>Public key (same page).</summary>
    public string PublicKey { get; set; } = string.Empty;
    /// <summary>HMAC secret, used to check that a payment result really came from Paymob.</summary>
    public string HmacSecret { get; set; } = string.Empty;
    /// <summary>Integration ids of the payment methods to offer (card, mobile wallet, …).</summary>
    public List<int> IntegrationIds { get; set; } = new();
    public string Currency { get; set; } = "EGP";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(SecretKey) && !string.IsNullOrWhiteSpace(PublicKey)
        && !string.IsNullOrWhiteSpace(HmacSecret) && IntegrationIds.Count > 0;
}

/// <summary>Subscription prices in EGP, per plan. Set them in appsettings ("SubscriptionPrices").</summary>
public sealed class SubscriptionPriceSettings
{
    public const string SectionName = "SubscriptionPrices";

    /// <summary>Plan name → price of one month in EGP.</summary>
    public Dictionary<string, decimal> Monthly { get; set; } = new();
    /// <summary>Plan name → price of 12 months in EGP (a discount on 12 × monthly). Empty = 12 × monthly.</summary>
    public Dictionary<string, decimal> Yearly { get; set; } = new();

    public static readonly int[] AllowedMonths = [1, 3, 6, 12];

    /// <summary>Price in EGP for <paramref name="months"/> of <paramref name="plan"/>; null if the plan has no price.</summary>
    public decimal? PriceFor(string plan, int months)
    {
        if (!AllowedMonths.Contains(months)) return null;
        var key = Monthly.Keys.FirstOrDefault(k => string.Equals(k, plan, StringComparison.OrdinalIgnoreCase));
        if (key is null || Monthly[key] <= 0) return null;
        if (months == 12)
        {
            var yearKey = Yearly.Keys.FirstOrDefault(k => string.Equals(k, plan, StringComparison.OrdinalIgnoreCase));
            if (yearKey is not null && Yearly[yearKey] > 0) return Yearly[yearKey];
        }
        return Monthly[key] * months;
    }
}
