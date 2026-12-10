namespace OrthoFlowAI.Web.Models;

public record FeatureItem(string Icon, string Title, string Description, string Color);

/// <param name="SignUpAs">The sign-up this plan belongs to: "solo" or "clinic".</param>
/// <param name="InPounds">Prices are the real ones, in Egyptian pounds.</param>
public record PricingPlan(string Name, string Description, decimal PriceMonthly, decimal PriceYearly, string[] Features, bool IsPopular, string SignUpAs, bool InPounds = false);
