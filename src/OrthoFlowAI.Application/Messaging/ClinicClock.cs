namespace OrthoFlowAI.Application.Messaging;

/// <summary>
/// "Now" and "today" as people at the clinic see them (Cairo), whatever time zone the server runs in.
/// </summary>
public static class ClinicClock
{
    private static readonly TimeZoneInfo Zone = FindZone();

    public static DateTime Now => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Zone);
    public static DateTime Today => Now.Date;

    public static DateTime ToLocal(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

    /// <summary>The UTC moment a clinic-local day or time starts.</summary>
    public static DateTime ToUtc(DateTime local)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        // The night clocks go forward, midnight itself doesn't exist in Cairo: the day starts at 01:00.
        if (Zone.IsInvalidTime(local)) local = local.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(local, Zone);
    }

    private static TimeZoneInfo FindZone()
    {
        foreach (var id in new[] { PatientMessages.DefaultTimeZone, "Egypt Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
        }
        return TimeZoneInfo.Utc;
    }
}
