using OrthoFlowAI.Application.Messaging;
using OrthoFlowAI.Web.Services;

namespace OrthoFlowAI.Tests;

/// <summary>The appointments calendar puts every date under its real weekday, and "today" is the clinic's today.</summary>
public class CalendarTests
{
    [Fact]
    public void Month_grid_always_starts_on_a_Saturday_and_holds_the_whole_month()
    {
        for (var month = new DateTime(2025, 1, 1); month.Year < 2029; month = month.AddMonths(1))
        {
            var days = CalendarPeriod.MonthGrid(month);
            Assert.Equal(DayOfWeek.Saturday, days[0].DayOfWeek);
            Assert.Equal(42, days.Count);
            Assert.Contains(month, days.Take(7));
            Assert.Contains(month.AddMonths(1).AddDays(-1), days);
        }
    }

    [Fact]
    public void First_of_December_2026_is_the_fourth_day_of_its_week() =>
        Assert.Equal(3, CalendarPeriod.MonthGrid(new DateTime(2026, 12, 10)).IndexOf(new DateTime(2026, 12, 1)));

    [Fact]
    public void Week_and_day_show_only_their_own_days()
    {
        var thursday = new DateTime(2026, 12, 10, 15, 30, 0);
        Assert.Equal((new DateTime(2026, 12, 5), new DateTime(2026, 12, 12)), CalendarPeriod.Range("week", thursday));
        Assert.Equal((new DateTime(2026, 12, 10), new DateTime(2026, 12, 11)), CalendarPeriod.Range("day", thursday));
        Assert.Equal(new DateTime(2026, 12, 5), CalendarPeriod.WeekStart(new DateTime(2026, 12, 11))); // Friday ends the week
    }

    [Fact]
    public void Clinic_day_starts_at_Cairo_midnight()
    {
        Assert.Equal(new DateTime(2026, 12, 9, 22, 0, 0), ClinicClock.ToUtc(new DateTime(2026, 12, 10)));
        Assert.Equal(new DateTime(2026, 7, 9, 21, 0, 0), ClinicClock.ToUtc(new DateTime(2026, 7, 10))); // summer time
        Assert.Equal(new DateTime(2026, 12, 10), ClinicClock.ToLocal(new DateTime(2026, 12, 9, 22, 0, 0)));
        for (var d = new DateTime(2026, 1, 1); d.Year == 2026; d = d.AddDays(1)) ClinicClock.ToUtc(d); // never throws
    }
}
