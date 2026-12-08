using OrthoFlowAI.Domain.Enums;
using OrthoFlowAI.Infrastructure.Services;

namespace OrthoFlowAI.Tests;

public class SubscriptionRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Trial_ends_on_its_end_date() =>
        Assert.True(SubscriptionRules.HasEnded(SubscriptionStatus.Trial, Now.AddMinutes(-1), Now));

    [Fact]
    public void Paid_month_gets_grace_days() =>
        Assert.False(SubscriptionRules.HasEnded(SubscriptionStatus.Active, Now.AddDays(-2), Now));

    [Fact]
    public void Paid_month_ends_after_the_grace_days() =>
        Assert.True(SubscriptionRules.HasEnded(SubscriptionStatus.Active, Now.AddDays(-(SubscriptionRules.GraceDays + 1)), Now));

    [Theory]
    [InlineData(SubscriptionStatus.Suspended)]
    [InlineData(SubscriptionStatus.Expired)]
    [InlineData(SubscriptionStatus.Cancelled)]
    public void Stopped_statuses_are_ended_whatever_the_date(SubscriptionStatus status) =>
        Assert.True(SubscriptionRules.HasEnded(status, Now.AddYears(1), Now));

    [Fact]
    public void Running_subscription_is_not_ended() =>
        Assert.False(SubscriptionRules.HasEnded(SubscriptionStatus.Active, Now.AddDays(10), Now));

    [Fact]
    public void Renewing_early_adds_to_what_is_left() =>
        Assert.Equal(Now.AddDays(5).AddMonths(1), SubscriptionRules.RenewedEnd(Now.AddDays(5), 1, Now));

    [Fact]
    public void Renewing_after_the_end_starts_from_today() =>
        Assert.Equal(Now.AddMonths(3), SubscriptionRules.RenewedEnd(Now.AddDays(-20), 3, Now));

    [Fact]
    public void Days_left_rounds_up() =>
        Assert.Equal(2, SubscriptionRules.DaysLeft(Now.AddHours(30), Now));
}
