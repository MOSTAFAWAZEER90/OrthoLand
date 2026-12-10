namespace OrthoFlowAI.Web.Services;

/// <summary>Which days the appointments page shows for a month, week or day. Weeks run Saturday to Friday, as in Egypt.</summary>
public static class CalendarPeriod
{
    public static DateTime WeekStart(DateTime day) => day.Date.AddDays(-(((int)day.DayOfWeek + 1) % 7));

    /// <summary>Six full weeks, starting on the Saturday on or before the 1st.</summary>
    public static List<DateTime> MonthGrid(DateTime day)
    {
        var start = WeekStart(new DateTime(day.Year, day.Month, 1));
        return Enumerable.Range(0, 42).Select(i => start.AddDays(i)).ToList();
    }

    /// <summary>First moment shown, and the first moment after it.</summary>
    public static (DateTime From, DateTime Until) Range(string view, DateTime day) => view switch
    {
        "day" => (day.Date, day.Date.AddDays(1)),
        "week" => (WeekStart(day), WeekStart(day).AddDays(7)),
        _ => (MonthGrid(day)[0], MonthGrid(day)[0].AddDays(42)),
    };
}
